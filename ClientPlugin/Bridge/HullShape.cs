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
/// sea) and the <see cref="Others"/> that make waves, and reads their blocks into a <see cref="HullField"/> (D9). Only the list of blocks is taken on the game thread; the
/// volume is worked out on another one. Runs only while something wants it. Fails alone: an error switches it off for the
/// session.
/// </summary>
public static class HullShape
{
    private const double MaxDistance = 200;         // m from the camera (D7)
    private const float LeastLength = 6;            // m: smaller hulls need finer cells than there is time for (D8)
    private const int KeepTicks = 180, LookEvery = 30;
    private const float SwitchScore = 1.25f;        // another ship must be this much more worth it

    private static volatile HullState current;
    public static HullState Current => current;

    private static bool failed;
    private static int tick, chosenAt;
    private static HullState first;     // what Current becomes at the end of this tick
    private static FollowedShip its;
    private static MyCubeGrid grid;     // its
    private static long planetId;
    private static Plunge plunge;
    private static Fall fall;
    private static bool fell;           // the box that is there now came for a fall
    private const int LookForFalls = 10;
    private const double FallsSoon = 2.5;           // s until it touches: enough to read its blocks
    private static int plunges;
    private static float lastSwell = float.NaN;      // a tick ago; NaN: not known, for a ship just found

    private static readonly List<MyEntity> found = new List<MyEntity>();
    private static Func<MyCubeTopology, MyBlockOrientation, ListReader<Vector3>> corners;
    private static readonly Dictionary<(MyCubeTopology, Base6Directions.Direction, Base6Directions.Direction, int), byte[]> coverages =
        new Dictionary<(MyCubeTopology, Base6Directions.Direction, Base6Directions.Direction, int), byte[]>();

    public static void Clear()
    {
        DropAll();
        failed = othersFailed = false;
        tick = 0;
    }

    private static void Drop()
    {
        first = null;
        its = null;
        grid = null;
        plunge = default;
        fall = default;
        fell = false;
        lastSwell = float.NaN;
    }

    private static void DropAll()
    {
        Drop();
        DropOthers();
        current = null;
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
                if (grid != null || current != null || others.Count > 0 || othersNow.Length > 0) DropAll();
                return;
            }
            UpdateInternal();
        }
        catch (Exception e)
        {
            DropAll();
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
            DropAll();
            return;
        }
        Vector3D eye = camera.Position;
        FollowFirst(eye, waters);
        FollowOthers(eye, waters);
        // Last: a ship that is no longer the one is among the others by now, wherever between the two the render side looks
        current = first;
    }

    private static void FollowFirst(Vector3D eye, IReadOnlyList<WaterSnapshot> waters)
    {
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
        its.Motion(world, out Vector3 velocity, out Vector3 spin);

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
        its.Update(world, seaUp, velocity, tick, true);
        if (its.Field != null)
            FollowPlunge(water, world, seaUp, velocity, spin);
        first = its.Field == null ? null : new HullState(grid.EntityId, planetId, its.Field, its.RenderId, world, velocity, spin, its.Ahead, its.Up,
            Math.Max(plunge.Strength, fall.Strength), plunges, fell, !touches && !Busy);
    }

    // ---- when it falls into the sea (D28), and when it goes under (D26)

    private static void FollowPlunge(WaterSnapshot water, MatrixD world, Vector3D seaUp, Vector3 velocity, Vector3 spin)
    {
        var field = its.Field;
        Vector3I up = its.Up;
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
        // The one before it goes on as one of the others, and this one may have been one of them
        var before = its;
        Drop();
        its = Handed(best) ?? new FollowedShip(best);
        grid = best;
        if (before != null && Allowed > 0 && !before.Grid.Closed)
            others.Add(new Other { Ship = before, Until = tick + StayTicks });
        chosenAt = tick;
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

    // ---- the other ships (docs/milestones/contact.md, C10): their waves and foam need no simulation

    private const int StayTicks = 300;              // after it stopped or left: its waves run out by then
    private const float Sails = 2.5f;               // m/s, as LightShip
    private sealed class Other
    {
        public FollowedShip Ship;
        public int Until;
    }
    private static readonly List<Other> others = new List<Other>();
    private static readonly List<MyCubeGrid> near = new List<MyCubeGrid>();
    // Where the static ones were at the last look: some mods, and the tests, move those without the physics
    private static Dictionary<long, Vector3D> seen = new Dictionary<long, Vector3D>(), seenBefore = new Dictionary<long, Vector3D>();
    private static readonly HullState[] Nobody = new HullState[0];
    private static volatile HullState[] othersNow = Nobody;
    private static bool othersFailed;
    /// <summary>The other ships that make waves near the camera, those that matter most first when they were chosen. Never <see cref="Current"/>.</summary>
    public static HullState[] Others => othersNow;

    private static int Allowed => othersFailed ? 0 : (int)Config.Current.OtherShips;

    private static void DropOthers()
    {
        others.Clear();
        seen.Clear();
        seenBefore.Clear();
        othersNow = Nobody;
    }

    private static FollowedShip Handed(MyCubeGrid g)
    {
        for (int i = 0; i < others.Count; i++)
        {
            if (others[i].Ship.Grid != g)
                continue;
            var ship = others[i].Ship;
            others.RemoveAt(i);
            return ship;
        }
        return null;
    }

    private static void FollowOthers(Vector3D eye, IReadOnlyList<WaterSnapshot> waters)
    {
        int allowed = Allowed;
        if (allowed == 0)
        {
            if (others.Count > 0 || othersNow.Length > 0) { others.Clear(); othersNow = Nobody; }
            return;
        }
        try
        {
            if (tick % LookEvery == LookEvery / 2)
                ChooseOthers(eye, waters, allowed);
            if (others.Count == 0 && othersNow.Length == 0)
                return;
            bool mayRead = its == null || its.Field != null;    // one shape at a time, and first that of the first ship
            int there = 0;
            var states = new HullState[others.Count];
            for (int i = 0; i < others.Count; i++)
            {
                var other = others[i];
                var g = other.Ship.Grid;
                if (g.Closed || g.MarkedForClose || tick > other.Until || !Touches(g, waters, out var water))
                {
                    others.RemoveAt(i--);
                    continue;
                }
                MatrixD world = g.WorldMatrix;
                other.Ship.Motion(world, out Vector3 velocity, out Vector3 spin);
                if (velocity.LengthSquared() > Sails * Sails)
                    other.Until = Math.Max(other.Until, tick + StayTicks);
                other.Ship.Update(world, Vector3D.Normalize(world.Translation - water.Center), velocity, tick, mayRead);
                mayRead &= !other.Ship.Reading;
                if (other.Ship.Field != null)
                    states[there++] = new HullState(g.EntityId, water.PlanetId, other.Ship.Field, other.Ship.RenderId, world, velocity, spin, other.Ship.Ahead, other.Ship.Up);
            }
            if (there < states.Length)
                Array.Resize(ref states, there);
            othersNow = states;
        }
        catch (Exception e)
        {
            others.Clear();
            othersNow = Nobody;
            othersFailed = true;
            Log.Error(e, "Following the other ships failed; only one ship makes waves for this session");
        }
    }

    /// <summary>The best that sail: one that is there already stays unless another is this much more worth it.</summary>
    private static void ChooseOthers(Vector3D eye, IReadOnlyList<WaterSnapshot> waters, int allowed)
    {
        found.Clear();
        near.Clear();
        (seen, seenBefore) = (seenBefore, seen);
        seen.Clear();
        var sphere = new BoundingSphereD(eye, MaxDistance);
        MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, found);
        foreach (var e in found)
        {
            if (!(e is MyCubeGrid g) || g == grid || g.Closed || g.MarkedForClose || g.IsPreview || g.BlocksCount == 0)
                continue;
            if (Score(g, eye) > 0 && Speed(g) > Sails && Touches(g, waters, out _))
                near.Add(g);
        }
        found.Clear();
        near.Sort((a, b) => Worth(b, eye).CompareTo(Worth(a, eye)));
        int taken = 0;
        for (int i = 0; i < near.Count && taken < allowed; i++)
        {
            var g = near[i];
            // What is built onto a ship with a rotor, a hinge or a connector is no ship of its own
            bool part = grid != null && Carries(grid, g);
            for (int j = 0; j < i && !part; j++)
                part = Carries(near[j], g);
            for (int j = i + 1; j < near.Count && !part; j++)
                part = Carries(near[j], g);
            if (part)
                continue;
            taken++;
            var known = others.Find(o => o.Ship.Grid == g);
            if (known == null)
            {
                known = new Other { Ship = new FollowedShip(g) };
                others.Add(known);
                Log.Info($"Hull water: another ship '{g.DisplayName}', {g.BlocksCount} blocks");
            }
            known.Until = tick + StayTicks;
        }
        near.Clear();
        // Those that have to go: the ones that ran out first
        while (others.Count > allowed)
        {
            int first = 0;
            for (int i = 1; i < others.Count; i++)
                if (others[i].Until < others[first].Until) first = i;
            others.RemoveAt(first);
        }
    }

    private static double Speed(MyCubeGrid g)
    {
        if (g.Physics != null && !g.IsStatic)
            return g.Physics.LinearVelocity.Length();
        Vector3D at = g.PositionComp.GetPosition();
        seen[g.EntityId] = at;
        return seenBefore.TryGetValue(g.EntityId, out var before) ? Vector3D.Distance(at, before) * MyEngineConstants.UPDATE_STEPS_PER_SECOND / LookEvery : 0;
    }

    private static double Worth(MyCubeGrid g, Vector3D eye) => Score(g, eye) * (others.Exists(o => o.Ship.Grid == g) ? SwitchScore : 1);

    /// <summary>The smaller one's middle lies inside the larger one.</summary>
    private static bool Carries(MyCubeGrid large, MyCubeGrid small)
    {
        BoundingBox box = large.PositionComp.LocalAABB;
        if (small.PositionComp.LocalAABB.Volume() >= box.Volume())
            return false;
        Vector3 at = (Vector3)Vector3D.Transform(small.PositionComp.WorldAABB.Center, large.PositionComp.WorldMatrixNormalizedInv);
        return new BoundingBox(box.Min - 1, box.Max + 1).Contains(at) != ContainmentType.Disjoint;
    }

    /// <summary>
    /// The armour shapes as the game's collisions use them. The game's class for them is internal to an assembly this
    /// plugin does not open up, so its method is taken by name, once.
    /// </summary>
    internal static byte[] Coverage(MyCubeTopology topology, MyBlockOrientation orientation, int sub)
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
