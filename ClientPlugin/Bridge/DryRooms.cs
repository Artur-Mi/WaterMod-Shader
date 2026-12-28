using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using ClientPlugin.Render;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRageMath;
using DoorStatus = Sandbox.ModAPI.Ingame.DoorStatus;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 4, game thread: finds the rooms and open holds near the camera that keep the sea out (D14).
///
/// The game's own rooms (IsRoomAtPositionAirtight) are not enough: it works them out only for grids with an air vent, and
/// not at all on a client of somebody else's server. So the plugin floods each grid from outside itself, with the game's
/// rule for what lets air through (MyGridGasSystem.IsAirtightBlock: walls, windows, shut doors, half-built blocks) and with
/// the blocks' real shapes: the rails of an open boat are half panels and slopes, which are never airtight to the game. The
/// flooding runs on another thread, one grid at a time, as the game does its own.
///
/// Read again all the time, because a door changes nothing that could be counted. Fails alone: an error switches it off
/// for the session.
///
/// Step 7b: a room that is open to the sea since the reading before fills through its holes, and one that is tight again drains
/// (<see cref="Flood"/>). Not in the first seconds of a grid: what is read then may not be all there yet.
/// </summary>
public static class DryRooms
{
    private const double MaxDistance = 150;         // m from the camera
    private const int MaxLooked = 16, MaxShown = 4; // grids; DryRow and DrySize in DryRooms.hlsli
    private const int LookEvery = 30, ReadEvery = 30, LeastBlocks = 6;

    private static readonly DryGrid[] none = new DryGrid[0];
    private static volatile DryGrid[] current = none;
    /// <summary>The nearest grids with dry rooms or holds, as of this tick. Never changed after it is published.</summary>
    public static DryGrid[] Current => current;

    private sealed class Entry
    {
        public MyCubeGrid Grid;
        public double Distance;
        public int ReadAt = int.MinValue / 2;
        public DryVolume Volume;
        public uint RenderId = uint.MaxValue;
        public bool Kept;
        // What the volume was worked out from
        public DryShape Shape;
        public bool Afloat;
        public Vector3 Up;
        public float Level;
        public double Above = double.NaN;       // m, the grid's middle over the sea, evened out
        public int SettledAt = int.MaxValue;    // tick from which on a change is a flood
    }

    private sealed class Job
    {
        public Entry For;
        public Vector3I Min, Max;
        public DryShape Shape;
        public DryVolume Volume;
        public Vector3 Up;
        public float Level;
        public bool Flooding;
        public double[] Waters;                 // of the flooding rooms when it began
        public Exception Error;
        public double Milliseconds;
        public volatile bool Done;
    }

    private static readonly List<Entry> entries = new List<Entry>();
    private static readonly List<MyEntity> found = new List<MyEntity>();
    private static Job job;
    private static bool failed, flooding;
    private static int tick, restUntil, errors;

    public static bool Failed => failed;

    public static void Clear()
    {
        Drop();
        failed = false;
        tick = restUntil = errors = 0;
    }

    private static void Drop()
    {
        entries.Clear();
        job = null;
        current = none;
    }

    /// <summary>Every tick, after the bridge.</summary>
    public static void Update(bool wanted, bool rising)
    {
        flooding = rising;
        if (failed)
            return;
        try
        {
            tick++;
            var camera = MyAPIGateway.Session?.Camera;
            if (!wanted || camera == null || WaterModBridge.Current.Waters.Count == 0)
            {
                if (entries.Count > 0 || current.Length > 0) Drop();
                return;
            }
            if (tick % LookEvery == 1)
                LookAround(camera.Position);
            Read();
            foreach (var x in entries)
                if (x.Volume?.Flood != null && !x.Grid.Closed) Rise(x);
            Publish();
        }
        catch (Exception e)
        {
            Drop();
            failed = true;
            Log.Error(e, "Looking for dry rooms and holds failed; the sea shows inside them for this session");
        }
    }

    private static void LookAround(Vector3D eye)
    {
        found.Clear();
        var sphere = new BoundingSphereD(eye, MaxDistance);
        MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, found);
        foreach (var entry in entries)
            entry.Kept = false;
        foreach (var e in found)
        {
            if (!(e is MyCubeGrid g) || g.Closed || g.MarkedForClose || g.IsPreview || g.Physics == null || g.BlocksCount < LeastBlocks || !ReachesTheSea(g))
                continue;
            Entry entry = null;
            foreach (var x in entries)
                if (x.Grid == g) entry = x;
            if (entry == null)
                entries.Add(entry = new Entry { Grid = g });
            entry.Kept = true;
            entry.Distance = g.PositionComp.WorldAABB.DistanceSquared(eye);
            entry.RenderId = HullShape.RenderRoot(g);
        }
        found.Clear();
        entries.RemoveAll(x => !x.Kept);
        entries.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        if (entries.Count > MaxLooked)
            entries.RemoveRange(MaxLooked, entries.Count - MaxLooked);
    }

    private static bool ReachesTheSea(MyCubeGrid g)
    {
        Vector3D centre = g.PositionComp.WorldAABB.Center;
        double reach = g.PositionComp.LocalAABB.HalfExtents.Length();
        foreach (var w in WaterModBridge.Current.Waters)
        {
            double swell = w.HasWaveTimer ? Math.Abs(w.WaveHeight * w.WaveHeightMultiplier) : 0;
            if ((centre - w.Center).Length() - reach < w.Radius + Math.Abs(w.TideHeight) + swell)
                return true;
        }
        return false;
    }

    private static void Read()
    {
        if (job != null)
        {
            if (!job.Done)
                return;
            var done = job;
            job = null;
            // A grid being changed while it is read may trip the reader up: only errors that keep coming count.
            if (done.Error != null)
            {
                if (++errors >= 5)
                    throw new InvalidOperationException("a grid could not be read", done.Error);
            }
            else
            {
                errors = 0;
                done.For.Shape = done.Shape;
                if ((done.Volume == null) != (done.For.Volume == null))
                    Log.Info(done.Volume == null ? $"Dry rooms: '{done.For.Grid.DisplayName}' has none any more"
                        : $"Dry rooms: '{done.For.Grid.DisplayName}', {done.Volume.Size.X} x {done.Volume.Size.Y} x {done.Volume.Size.Z} cells of {done.Volume.Cell} m, read in {done.Milliseconds:F1} ms");
                // The levels rose on while it was read
                Flood was = done.For.Volume?.Flood, now = done.Volume?.Flood;
                if (was != null && now != null && done.Waters != null)
                    now.Take(was, done.Waters);
                if ((was == null) != (now == null))
                    Log.Info(now == null ? $"Flooding: '{done.For.Grid.DisplayName}': over"
                        : $"Flooding: '{done.For.Grid.DisplayName}': {now.Describe()}");
                // The same rooms stay the same object
                if (done.Volume == null || !done.Volume.Same(done.For.Volume))
                    done.For.Volume = done.Volume;
                if (done.For.SettledAt == int.MaxValue)
                    done.For.SettledAt = tick + Settling;
            }
            restUntil = tick + (int)Math.Min(done.Milliseconds * 0.06 * 5, 600);     // a sixth of one thread at most
        }
        if (tick < restUntil)
            return;
        Entry next = null;
        foreach (var x in entries)
            if (tick - x.ReadAt >= ReadEvery && !x.Grid.Closed && (next == null || x.ReadAt < next.ReadAt))
                next = x;
        if (next == null)
            return;
        next.ReadAt = tick;
        bool moved = Afloat(next);
        var known = next.Volume;
        var mine = job = new Job { For = next, Min = next.Grid.Min, Max = next.Grid.Max, Up = next.Up, Level = next.Level,
            Flooding = flooding && tick >= next.SettledAt, Waters = known?.Flood?.Waters() };
        var shape = next.Shape;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                lock (stamps)           // a job may still run when the session it was for has ended
                    mine.Shape = ReadShape(mine.For.Grid, mine.Min, mine.Max);
                bool same = !moved && known?.Flood == null && mine.Shape != null && mine.Shape.Same(shape);
                mine.Volume = same ? known : DryVolume.Build(mine.Shape, mine.Up, mine.Level, mine.Flooding, known, mine.Waters);
            }
            catch (Exception e) { mine.Error = e; }
            mine.Milliseconds = watch.Elapsed.TotalMilliseconds;
            mine.Done = true;
        });
    }

    // ---- how the grid lies in the sea

    private const float Margin = 0.3f;          // m: a rail must be this far under before the hold floods, not at every wave
    private const double Evened = 0.35;         // share of a new height per reading: a boat bobs

    /// <summary>The sea's up and height in the grid's frame, kept while they change little. True: they are new.</summary>
    private static bool Afloat(Entry entry)
    {
        double above = OverTheSea(entry.Grid, out Vector3 localUp, out Vector3 localCentre);
        // Put somewhere else at once: no evening out, and what is dry there is no flood
        bool jumped = double.IsNaN(entry.Above) || Math.Abs(above - entry.Above) > 3;
        if (jumped && entry.SettledAt != int.MaxValue) entry.SettledAt = tick + Settling;
        entry.Above = jumped ? above : entry.Above + (above - entry.Above) * Evened;
        bool turned = !entry.Afloat || Vector3.Dot(localUp, entry.Up) < 0.9994f;       // 2 degrees
        if (turned) entry.Up = localUp;
        float level = Vector3.Dot(entry.Up, localCentre) - (float)entry.Above - Margin;
        bool risen = turned || Math.Abs(level - entry.Level) > 0.08f;
        if (risen) entry.Level = level;
        entry.Afloat = true;
        return risen;
    }

    /// <summary>How high the grid's middle is over the sea with its waves (m), and in the grid's frame the sea's up and that middle.</summary>
    private static double OverTheSea(MyCubeGrid grid, out Vector3 localUp, out Vector3 localCentre)
    {
        Vector3D centre = grid.PositionComp.WorldAABB.Center;
        double best = double.MaxValue, above = 0;
        Vector3D up = Vector3D.Up;
        foreach (var w in WaterModBridge.Current.Waters)
        {
            Vector3D dir = centre - w.Center;
            double height = dir.Normalize() - w.Radius - Vector3D.Dot(dir, w.TideDirection) * w.TideHeight;
            if (w.HasWaveTimer && w.WaveHeight != 0)
            {
                WaveNoiseMirror.Split(dir, w.Radius, w.WaveTimer, w.WaveScale, out var cell, out var offset);
                height -= WaveNoiseMirror.NoiseGrad(cell, offset).W * w.WaveHeight * w.WaveHeightMultiplier;
            }
            if (Math.Abs(height) >= best) continue;
            best = Math.Abs(height);
            above = height;
            up = dir;
        }
        MatrixD back = MatrixD.Transpose(grid.WorldMatrix);
        localUp = (Vector3)Vector3D.TransformNormal(up, back);
        localCentre = (Vector3)Vector3D.TransformNormal(centre - grid.WorldMatrix.Translation, back);
        return above;
    }

    // ---- the rooms that fill and drain (step 7b)

    private const int Settling = 600;           // ticks

    private static void Rise(Entry entry)
    {
        var flood = entry.Volume.Flood;
        double above = OverTheSea(entry.Grid, out _, out Vector3 localCentre);
        flood.Run(1f / 60, Vector3.Dot(flood.Up, localCentre) - (float)above);
        if (flood.Changed)
            entry.ReadAt = Math.Min(entry.ReadAt, tick - ReadEvery);     // a room is the sea now, or dry: ask at once
    }

    private static void Publish()
    {
        int n = 0;
        foreach (var x in entries)
            if (n < MaxShown && x.Volume != null && !x.Grid.Closed) n++;
        if (n == 0)
        {
            current = none;
            return;
        }
        var list = new DryGrid[n];
        n = 0;
        foreach (var x in entries)
            if (n < list.Length && x.Volume != null && !x.Grid.Closed)
            {
                list[n] = new DryGrid { GridId = x.Grid.EntityId, RenderId = x.RenderId, World = x.Grid.WorldMatrix, Volume = x.Volume };
                if (x.Volume.Flood != null)
                {
                    OverTheSea(x.Grid, out Vector3 up, out _);
                    list[n].Surfaces = x.Volume.Flood.Show(up, out list[n].Levels);
                }
                n++;
            }
        current = list;
    }

    // ---- what lets water through: the game's rules (MyCubeGridGasContext, MyGridGasSystem). Any thread.

    private static DryShape ReadShape(MyCubeGrid grid, Vector3I min, Vector3I max)
    {
        var numbers = new Dictionary<MySlimBlock, int>();
        return DryShape.Read(min, max, grid.GridSize, p => Closed(grid.GetCubeBlock(p)), (p, q) => Tight(grid, p, q), p => Walls(grid.GetCubeBlock(p), p), p =>
        {
            var block = grid.GetCubeBlock(p);
            if (block == null) return 0;
            if (!numbers.TryGetValue(block, out int number)) numbers[block] = number = numbers.Count + 1;
            return number;
        });
    }

    // Of the reading thread, under its own lock
    private static readonly Dictionary<(object, Base6Directions.Direction, Base6Directions.Direction), ulong[]> stamps =
        new Dictionary<(object, Base6Directions.Direction, Base6Directions.Direction), ulong[]>();

    /// <summary>
    /// The solid cells of a block at one of its positions: armour by the corners of its shape, all else by its model's
    /// triangles. Only models the game has loaded: loading one on this thread would leave it without its collision shapes.
    /// </summary>
    private static ulong Walls(MySlimBlock block, Vector3I p)
    {
        // A door by the airtight rule alone: in cells of a quarter of a large block its frame would close the open doorway
        if (block == null || !block.BlockDefinition.HasPhysics || block.FatBlock is IMyDoor)
            return 0;
        Vector3I size = block.Max - block.Min + 1, at = p - block.Min;
        var topology = block.BlockDefinition.CubeDefinition?.CubeTopology;
        var model = topology == null || size != Vector3I.One ? block.FatBlock?.Model : null;
        object shape = model != null ? model.AssetName : topology != null && size == Vector3I.One ? (object)topology.Value : null;
        if (shape == null)
            return 0;
        var key = (shape, block.Orientation.Forward, block.Orientation.Up);
        if (!stamps.TryGetValue(key, out var stamp))
        {
            if (model == null)
                stamp = new[] { DryShape.CellsOf(HullField.CoverageOf(HullShape.Corners(topology.Value, block.Orientation), DryShape.Sub)) };
            else
            {
                var triangles = model.Triangles;
                if (!model.LoadedData || triangles == null)
                    return 0;                   // not yet: ask again at the next reading
                stamp = new ulong[size.X * size.Y * size.Z];
                float cells = DryShape.Sub / block.CubeGrid.GridSize;
                Matrix place = block.FatBlock.PositionComp.LocalMatrixRef;
                place.Translation -= (new Vector3(block.Min) - 0.5f) * block.CubeGrid.GridSize;
                foreach (var t in triangles)
                    DryShape.Stamp(stamp, size, Vector3.Transform(model.GetVertex(t.I0), place) * cells, Vector3.Transform(model.GetVertex(t.I1), place) * cells,
                        Vector3.Transform(model.GetVertex(t.I2), place) * cells);
            }
            stamps[key] = stamp;
        }
        int i = at.X + size.X * (at.Y + size.Y * at.Z);
        return i >= 0 && i < stamp.Length ? stamp[i] : 0;
    }

    private static bool Tight(MyCubeGrid grid, Vector3I p, Vector3I q)
    {
        MySlimBlock a = grid.GetCubeBlock(p), b = grid.GetCubeBlock(q);
        if (a == b)
            return a != null && Solid(a);
        return a != null && MyGridGasSystem.IsAirtightBlock(a, p, new Vector3(q - p)) || b != null && MyGridGasSystem.IsAirtightBlock(b, q, new Vector3(p - q));
    }

    private static bool Solid(MySlimBlock block)
    {
        var stages = block.BlockDefinition.BuildProgressModels;
        if (stages != null && stages.Length != 0 && block.BuildLevelRatio < stages[stages.Length - 1].BuildRatioUpperBound)
            return false;
        return block.BlockDefinition.IsAirTight == true;
    }

    /// <summary>Not a room itself: solid, or a shut door in the middle of its cell.</summary>
    private static bool Closed(MySlimBlock block)
    {
        if (block == null)
            return false;
        return Solid(block) || block.FatBlock is IMyDoor door && (door.Status == DoorStatus.Closed || door.Status == DoorStatus.Closing) && !(door is IMyAirtightSlideDoor);
    }
}
