using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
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
/// M8 step 4, game thread: finds the watertight rooms near the camera that reach below the sea (D14).
///
/// The game's own rooms (IsRoomAtPositionAirtight) are not enough: it works them out only for grids with an air vent, and
/// not at all on a client of somebody else's server. So the plugin floods each grid from outside itself, with the game's
/// rule for what lets air through (MyGridGasSystem.IsAirtightBlock: walls, windows, shut doors, half-built blocks). The
/// flooding runs on another thread, one grid at a time, as the game does its own.
///
/// Read again all the time, because a door changes nothing that could be counted. Fails alone: an error switches it off
/// for the session.
/// </summary>
public static class DryRooms
{
    private const double MaxDistance = 150;         // m from the camera
    private const int MaxLooked = 16, MaxShown = 4; // grids; DryRow and DrySize in DryRooms.hlsli
    private const int LookEvery = 30, ReadEvery = 30, LeastBlocks = 6;

    private static readonly DryGrid[] none = new DryGrid[0];
    private static volatile DryGrid[] current = none;
    /// <summary>The nearest grids with dry rooms, as of this tick. Never changed after it is published.</summary>
    public static DryGrid[] Current => current;

    private sealed class Entry
    {
        public MyCubeGrid Grid;
        public double Distance;
        public int ReadAt = int.MinValue / 2;
        public DryVolume Volume;
        public uint RenderId = uint.MaxValue;
        public bool Kept;
    }

    private sealed class Job
    {
        public Entry For;
        public Vector3I Min, Max;
        public DryVolume Volume;
        public Exception Error;
        public double Milliseconds;
        public volatile bool Done;
    }

    private static readonly List<Entry> entries = new List<Entry>();
    private static readonly List<MyEntity> found = new List<MyEntity>();
    private static Job job;
    private static bool failed;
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
    public static void Update(bool wanted)
    {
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
            Publish();
        }
        catch (Exception e)
        {
            Drop();
            failed = true;
            Log.Error(e, "Looking for watertight rooms failed; the sea shows inside them for this session");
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
                if ((done.Volume == null) != (done.For.Volume == null))
                    Log.Info(done.Volume == null ? $"Dry rooms: '{done.For.Grid.DisplayName}' has none any more"
                        : $"Dry rooms: '{done.For.Grid.DisplayName}', {done.Volume.Size.X} x {done.Volume.Size.Y} x {done.Volume.Size.Z} cells of {done.Volume.Cell} m, read in {done.Milliseconds:F1} ms");
                // The same rooms stay the same object: nothing to send to the GPU again
                if (done.Volume == null || !done.Volume.Same(done.For.Volume))
                    done.For.Volume = done.Volume;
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
        var mine = job = new Job { For = next, Min = next.Grid.Min, Max = next.Grid.Max };
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var watch = Stopwatch.StartNew();
            try { mine.Volume = Flood(mine.For.Grid, mine.Min, mine.Max); }
            catch (Exception e) { mine.Error = e; }
            mine.Milliseconds = watch.Elapsed.TotalMilliseconds;
            mine.Done = true;
        });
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
                list[n++] = new DryGrid { GridId = x.Grid.EntityId, RenderId = x.RenderId, World = x.Grid.WorldMatrix, Volume = x.Volume };
        current = list;
    }

    // ---- what lets water through: the game's rules (MyCubeGridGasContext, MyGridGasSystem). Any thread.

    private static DryVolume Flood(MyCubeGrid grid, Vector3I min, Vector3I max)
    {
        return DryVolume.Build(min, max, grid.GridSize, p => Closed(grid.GetCubeBlock(p)), (p, q) => Tight(grid, p, q));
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
