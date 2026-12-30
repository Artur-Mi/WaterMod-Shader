using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ClientPlugin.Render;
using Sandbox.Game.Components;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.ModAPI;
using VRage.Collections;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 3, game thread: picks the ship whose water is simulated (D7: the fastest, widest, nearest one that touches the
/// sea) and reads its blocks into a <see cref="HullField"/> (D9). Only the list of blocks is taken on the game thread; the
/// volume is worked out on another one. Runs only while something wants it. Fails alone: an error switches it off for the
/// session.
/// </summary>
public static class HullShape
{
    private const double MaxDistance = 200;         // m from the camera (D7)
    private const float LeastLength = 6;            // m: smaller hulls need finer cells than there is time for (D8)
    private const int KeepTicks = 180, LookEvery = 30, RebuildEvery = 60;
    private const float SwitchScore = 1.25f;        // another ship must be this much more worth it

    private static volatile HullState current;
    public static HullState Current => current;

    private static bool failed;
    private static int tick, chosenAt, builtAt;
    private static MyCubeGrid grid;
    private static long planetId;
    private static Vector3I up, ahead;
    private static MatrixD lastWorld;
    private static bool haveLast;
    private static uint renderId;
    private static Plunge plunge;
    private static Fall fall;
    private static bool fell;           // the box that is there now came for a fall
    private const int LookForFalls = 10;
    private const double FallsSoon = 2.5;           // s until it touches: enough to read its blocks
    private static int plunges;
    private static float lastSwell = float.NaN;      // a tick ago; NaN: not known, for a ship just found

    // The volume being built. Everything a build needs goes in with it, so a late one of another ship is recognised.
    private sealed class Build
    {
        public MyCubeGrid Grid;
        public int Blocks, UpAxis;
        public HullField Field;
        public Exception Error;
        public volatile bool Done;
    }
    private static Build building, built;

    private static readonly List<MyEntity> found = new List<MyEntity>();
    private static Func<MyCubeTopology, MyBlockOrientation, ListReader<Vector3>> corners;
    private static readonly Dictionary<(MyCubeTopology, Base6Directions.Direction, Base6Directions.Direction, int), byte[]> coverages =
        new Dictionary<(MyCubeTopology, Base6Directions.Direction, Base6Directions.Direction, int), byte[]>();

    public static void Clear()
    {
        Drop();
        failed = false;
        tick = 0;
    }

    private static void Drop()
    {
        current = null;
        grid = null;
        building = built = null;
        haveLast = false;
        renderId = uint.MaxValue;
        plunge = default;
        fall = default;
        fell = false;
        lastSwell = float.NaN;
    }

    /// <summary>The water around all of it is simulated: it falls into the sea, or that closes over it. It stays the one until then.</summary>
    private static bool Busy => plunge.Running || fall.Running;

    /// <summary>The sea closes over a ship there now, and the water around all of it is simulated (<see cref="HullState.SinksBy"/>).</summary>
    public static bool SinksBy(Vector3D place, double reach) => current?.SinksBy(place, reach) ?? false;

    /// <summary>It closes over some ship now.</summary>
    public static bool AnySinks => (current?.Sinks ?? 0) > 0;

    /// <summary>Every tick, after the bridge.</summary>
    public static void Update(bool wanted)
    {
        if (failed)
            return;
        try
        {
            tick++;
            if (!wanted)
            {
                if (grid != null || current != null) Drop();
                return;
            }
            UpdateInternal();
        }
        catch (Exception e)
        {
            Drop();
            failed = true;
            Log.Error(e, "Reading the ship's hull failed; hull water has no ship for this session");
        }
    }

    private static void UpdateInternal()
    {
        var camera = MyAPIGateway.Session?.Camera;
        var waters = WaterModBridge.Current.Waters;
        if (camera == null || waters.Count == 0)
        {
            Drop();
            return;
        }
        Vector3D eye = camera.Position;
        // One that goes under stays the one until the sea has closed over it, however deep it is by then
        if (grid != null && (grid.Closed || grid.MarkedForClose || !Busy && !Touches(grid, waters, out _) && !Falls(grid, waters, out _) || Score(grid, eye) <= 0))
            Drop();
        if (tick % LookEvery == 0 && !Busy && (grid == null || tick - chosenAt >= KeepTicks))
            Choose(eye, waters, false);
        else if (tick % LookForFalls == 0 && !Busy)
            Choose(eye, waters, true);      // that one does not wait
        if (grid == null)
            return;

        MatrixD world = grid.WorldMatrix;
        Motion(world, out Vector3 velocity, out Vector3 spin);
        lastWorld = world;
        haveLast = true;

        bool touches = Touches(grid, waters, out var water);
        if (!touches && !Falls(grid, waters, out water))
            foreach (var w in waters)
                if (w.PlanetId == planetId) water = w;
        if (water == null)
        {
            Drop();
            return;
        }
        planetId = water.PlanetId;
        Vector3D seaUp = Vector3D.Normalize(world.Translation - water.Center);
        TurnAxes(world, seaUp, velocity);
        UpdateField();
        if (renderId == uint.MaxValue || tick % LookEvery == 0)
            renderId = RenderRoot(grid);
        if (built != null)
            FollowPlunge(water, world, seaUp, velocity, spin);
        current = built == null ? null : new HullState(grid.EntityId, planetId, built.Field, renderId, world, velocity, spin, ahead, up,
            Math.Max(plunge.Strength, fall.Strength), plunges, fell, !touches && !Busy);
    }

    // ---- when it falls into the sea (D28), and when it goes under (D26)

    private static void FollowPlunge(WaterSnapshot water, MatrixD world, Vector3D seaUp, Vector3 velocity, Vector3 spin)
    {
        var field = built.Field;
        if (!HullBox.MaySink(field.Max - field.Min))
            return;
        float swell = 0;
        if (water.HasWaveTimer && water.WaveHeight != 0)
        {
            WaveNoiseMirror.Split(seaUp, water.Radius, water.WaveTimer, water.WaveScale, out var cell, out var frac);
            swell = (float)(WaveNoiseMirror.NoiseGrad(cell, frac).W * water.WaveHeight * water.WaveHeightMultiplier);
        }
        double height = Vector3D.Distance(world.Translation, water.Center) - water.Radius - Vector3D.Dot(seaUp, water.TideDirection) * water.TideHeight - swell;
        float rise = Vector3.Dot(velocity, (Vector3)seaUp), rate = float.IsNaN(lastSwell) ? 0 : (swell - lastSwell) * MyEngineConstants.UPDATE_STEPS_PER_SECOND;
        lastSwell = swell;
        MatrixD back = MatrixD.Transpose(world);
        Vector3 localUp = (Vector3)Vector3D.TransformNormal(seaUp, back), localSpin = (Vector3)Vector3D.TransformNormal(spin, back);
        bool before = plunge.Running, busy = Busy;
        // Along the sea goes its middle: the grid's origin, at one end of it, swings round as that end stands up
        Vector3 along = velocity + (Vector3)Vector3D.Cross(spin, Vector3D.TransformNormal((field.Min + field.Max) / 2, world));
        float sideways = (along - (Vector3)seaUp * Vector3.Dot(along, (Vector3)seaUp)).Length();
        float low = float.MaxValue, high = float.MinValue;
        Reach(field.Upper, localUp, ref low, ref high);
        Reach(field.Lower, localUp, ref low, ref high);
        // How fast its middle falls: one end of a ship that turns over is faster
        float middle = rise - rate + Vector3.Dot(Plunge.Turning(localSpin, localUp), (field.Min + field.Max) / 2);
        bool falls = fall.Running;
        fall.Next(low + (float)height, high + (float)height, middle, sideways, 1f / MyEngineConstants.UPDATE_STEPS_PER_SECOND);
        if (fall.Running && !falls)
            Log.Info($"Hull water: '{grid.DisplayName}' falls into the sea at {-middle:F0} m/s, {low + height:F1} m over it");
        plunge.Next(up.X + up.Y + up.Z > 0 ? field.Upper : field.Lower, localUp, (float)height, rise - rate, Plunge.Turning(localSpin, localUp),
            sideways, 1f / MyEngineConstants.UPDATE_STEPS_PER_SECOND, Plunge.Boils(field.Max - field.Min));
        // The water of a fall stays the same when the sea then closes over the ship
        if (Busy && !busy)
        {
            plunges++;
            fell = fall.Running;
        }
        if (plunge.Running == before)
            return;
        Log.Info($"Hull water: the sea {(plunge.Running ? "closes" : "has closed")} over '{grid.DisplayName}'");
    }

    private static void Reach(Vector3[] points, Vector3 up, ref float low, ref float high)
    {
        foreach (var p in points)
        {
            float h = Vector3.Dot(up, p);
            low = Math.Min(low, h);
            high = Math.Max(high, h);
        }
    }

    // ---- which ship (D7)

    /// <param name="falling">only one that is about to fall into the sea</param>
    private static void Choose(Vector3D eye, IReadOnlyList<WaterSnapshot> waters, bool falling)
    {
        found.Clear();
        var sphere = new BoundingSphereD(eye, MaxDistance);
        MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, found);
        MyCubeGrid best = null;
        double most = grid == null ? 0 : Score(grid, eye) * SwitchScore;
        foreach (var e in found)
        {
            if (!(e is MyCubeGrid g) || g == grid || g.Closed || g.MarkedForClose || g.IsPreview || g.BlocksCount == 0)
                continue;
            double score = Score(g, eye);
            if (score <= most || (falling || !Touches(g, waters, out _)) && !Falls(g, waters, out _))
                continue;
            most = score;
            best = g;
        }
        found.Clear();
        if (best == null)
            return;
        Drop();
        grid = best;
        chosenAt = tick;
        up = ahead = Vector3I.Zero;
        Log.Info($"Hull water: ship '{grid.DisplayName}', {grid.BlocksCount} blocks");
    }

    /// <summary>Speed x width / distance. A ship at rest counts as a very slow one. 0: too small or too far.</summary>
    private static double Score(MyCubeGrid g, Vector3D eye)
    {
        double distance = Math.Sqrt(g.PositionComp.WorldAABB.DistanceSquared(eye));
        Vector3 size = g.PositionComp.LocalAABB.Size;
        if (distance > MaxDistance || size.Max() < LeastLength)
            return 0;
        double width = size.X + size.Y + size.Z - size.Max() - size.Min();
        double speed = g.Physics == null || g.IsStatic ? 0 : g.Physics.LinearVelocity.Length();
        return Math.Max(speed, 0.5) * width / Math.Max(distance, 5);
    }

    /// <summary>It comes down on the sea so soon that its shape is wanted now (D28).</summary>
    private static bool Falls(MyCubeGrid g, IReadOnlyList<WaterSnapshot> waters, out WaterSnapshot water)
    {
        water = null;
        if (g.Physics == null || g.IsStatic)
            return false;
        Vector3 velocity = g.Physics.LinearVelocity;
        foreach (var w in waters)
        {
            double over = OverSea(g, w, out double reach, out Vector3D dir) - reach;
            if (Fall.Until(over, Vector3D.Dot(velocity, dir), g.Physics.Gravity.Length()) > FallsSoon || over <= 0)
                continue;
            water = w;
            return true;
        }
        return false;
    }

    /// <summary>How high its middle is over the calm sea, and how far it reaches from there up and down (m).</summary>
    private static double OverSea(MyCubeGrid g, WaterSnapshot w, out double reach, out Vector3D dir)
    {
        MatrixD m = g.WorldMatrix;
        Vector3 half = g.PositionComp.LocalAABB.HalfExtents;
        dir = g.PositionComp.WorldAABB.Center - w.Center;
        double r = dir.Normalize();
        reach = Math.Abs(Vector3D.Dot(m.Right, dir)) * half.X + Math.Abs(Vector3D.Dot(m.Up, dir)) * half.Y + Math.Abs(Vector3D.Dot(m.Backward, dir)) * half.Z;
        return r - w.Radius - Vector3D.Dot(dir, w.TideDirection) * w.TideHeight;
    }

    private static bool Touches(MyCubeGrid g, IReadOnlyList<WaterSnapshot> waters, out WaterSnapshot water)
    {
        foreach (var w in waters)
        {
            double height = OverSea(g, w, out double reach, out _);
            double swell = w.HasWaveTimer ? w.WaveHeight * w.WaveHeightMultiplier : 0;
            if (Math.Abs(height) < reach + Math.Abs(swell) + 0.5)
            {
                water = w;
                return true;
            }
        }
        water = null;
        return false;
    }

    // ---- how it moves and which way it points

    private static void Motion(MatrixD world, out Vector3 velocity, out Vector3 spin)
    {
        if (grid.Physics != null && !grid.IsStatic)
        {
            velocity = grid.Physics.GetVelocityAtPoint(world.Translation);
            spin = grid.Physics.AngularVelocity;
            return;
        }
        // Moved by something else than the physics: what it did in this tick
        velocity = spin = Vector3.Zero;
        if (!haveLast)
            return;
        double rate = MyEngineConstants.UPDATE_STEPS_PER_SECOND;
        velocity = (Vector3)((world.Translation - lastWorld.Translation) * rate);
        spin = (Vector3)((Vector3D.Cross(lastWorld.Right, world.Right) + Vector3D.Cross(lastWorld.Up, world.Up) +
                          Vector3D.Cross(lastWorld.Backward, world.Backward)) * (0.5 * rate));
        if (velocity.LengthSquared() > 300 * 300)
            velocity = spin = Vector3.Zero;         // put somewhere else
    }

    /// <summary>The upper side, and the bow: along the way it moves, else the long way. Kept until clearly wrong.</summary>
    private static void TurnAxes(MatrixD world, Vector3D seaUp, Vector3 velocity)
    {
        Vector3 localUp = (Vector3)Vector3D.TransformNormal(seaUp, MatrixD.Transpose(world));
        if (up == Vector3I.Zero || Vector3.Dot(localUp, new Vector3(up)) < 0.6f)
        {
            up = Vector3I.Round(Vector3.DominantAxisProjection(localUp) / localUp.AbsMax());
            ahead = Vector3I.Zero;
        }
        Vector3 v = (Vector3)Vector3D.TransformNormal(velocity, MatrixD.Transpose(world));
        v -= new Vector3(up) * Vector3.Dot(v, new Vector3(up));
        float speed = v.Length();
        if (ahead != Vector3I.Zero && (speed < 3 || Vector3.Dot(v, new Vector3(ahead)) > 0.5f * speed))
            return;
        if (speed > 2)
            ahead = Vector3I.Round(Vector3.DominantAxisProjection(v) / v.AbsMax());
        else if (ahead == Vector3I.Zero)
        {
            Vector3 size = grid.PositionComp.LocalAABB.Size * (Vector3.One - Vector3.Abs(new Vector3(up)));
            ahead = size.X >= size.Y && size.X >= size.Z ? new Vector3I(1, 0, 0) : size.Y >= size.Z ? new Vector3I(0, 1, 0) : new Vector3I(0, 0, -1);
        }
    }

    // ---- its shape (D9)

    private static void UpdateField()
    {
        int upAxis = up.X != 0 ? 0 : up.Y != 0 ? 1 : 2;
        if (building != null && building.Done)
        {
            var b = building;
            building = null;
            if (b.Error != null)
                throw new InvalidOperationException("the hull's volume could not be built", b.Error);
            if (b.Grid == grid)
            {
                built = b;
                Log.Info($"Hull water: volume {b.Field.Size.X} x {b.Field.Size.Y} x {b.Field.Size.Z} cells of {b.Field.Cell} m from {b.Blocks} blocks");
            }
        }
        if (building != null || built != null && (built.Blocks == grid.BlocksCount && built.UpAxis == upAxis || tick - builtAt < RebuildEvery))
            return;
        builtAt = tick;
        float size = grid.GridSize;
        int sub = grid.GridSizeEnum == MyCubeSize.Large ? 4 : 1;    // large blocks in quarters, small ones whole
        var blocks = Blocks(sub);
        if (blocks.Count == 0)
            return;
        var job = building = new Build { Grid = grid, Blocks = grid.BlocksCount, UpAxis = upAxis };
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { job.Field = new HullField(blocks, size, sub, upAxis); }
            catch (Exception e) { job.Error = e; }
            job.Done = true;
        });
    }

    private static List<HullField.Block> Blocks(int sub)
    {
        var list = new List<HullField.Block>(grid.BlocksCount);
        foreach (MySlimBlock block in grid.CubeBlocks)
        {
            if (!block.BlockDefinition.HasPhysics)
                continue;
            var b = new HullField.Block { Min = block.Min, Max = block.Max };
            var topology = block.BlockDefinition.CubeDefinition?.CubeTopology;
            if (topology != null && block.Min == block.Max)
                b.Coverage = Coverage(topology.Value, block.Orientation, sub);
            else
            {
                // Anything else as the box around its model, inside its own cells: a lamp is a small box
                float cell = grid.GridSize;
                Vector3 lo = new Vector3(block.Min) * cell - cell / 2, hi = new Vector3(block.Max) * cell + cell / 2;
                var model = block.FatBlock?.Model;
                if (model != null)
                {
                    var box = model.BoundingBox.Transform(block.FatBlock.PositionComp.LocalMatrixRef);
                    lo = Vector3.Max(lo, box.Min);
                    hi = Vector3.Min(hi, box.Max);
                }
                b.Lo = lo;
                b.Hi = Vector3.Max(lo, hi);
            }
            list.Add(b);
        }
        return list;
    }

    /// <summary>
    /// The armour shapes as the game's collisions use them. The game's class for them is internal to an assembly this
    /// plugin does not open up, so its method is taken by name, once.
    /// </summary>
    private static byte[] Coverage(MyCubeTopology topology, MyBlockOrientation orientation, int sub)
    {
        var key = (topology, orientation.Forward, orientation.Up, sub);
        if (coverages.TryGetValue(key, out var table))
            return table;
        table = HullField.CoverageOf(Corners(topology, orientation), sub);
        coverages[key] = table;
        return table;
    }

    /// <summary>The corners of an armour shape, block units, -1 to 1. Any thread.</summary>
    internal static Vector3[] Corners(MyCubeTopology topology, MyBlockOrientation orientation)
    {
        var read = corners;
        if (read == null)
        {
            var method = typeof(MyCubeGrid).Assembly.GetType("Sandbox.Game.Entities.Cube.MyBlockVerticesCache", true).GetMethod("GetBlockVertices");
            corners = read = (Func<MyCubeTopology, MyBlockOrientation, ListReader<Vector3>>)Delegate.CreateDelegate(
                typeof(Func<MyCubeTopology, MyBlockOrientation, ListReader<Vector3>>), method);
        }
        return read(topology, orientation).ToArray();
    }

    /// <summary>The renderer's root object of the grid: the parent of all its armour, placed as the grid is.</summary>
    internal static uint RenderRoot(MyCubeGrid g)
    {
        if (g.Render is MyRenderComponentCubeGrid render)
            foreach (var cell in render.RenderData.Cells)
                if (cell.Value.ParentCullObject != uint.MaxValue)
                    return cell.Value.ParentCullObject;
        return uint.MaxValue;
    }
}
