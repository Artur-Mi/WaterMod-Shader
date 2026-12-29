using System;
using System.Collections.Concurrent;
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
    private const int LookEvery = 30, ReadEvery = 30, LeastBlocks = 6, LeastPart = 20;

    private static readonly DryGrid[] none = new DryGrid[0];
    private static volatile DryGrid[] current = none;
    /// <summary>The nearest grids with dry rooms or holds, as of this tick. Never changed after it is published.</summary>
    public static DryGrid[] Current => current;

    private static volatile bool afloat;
    /// <summary>Some grid near the camera reaches into the sea, with dry rooms or without.</summary>
    public static bool InTheSea => afloat;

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
        public Vector3 Middle;                  // that middle (grid frame, m), and the tick of both
        public int AboveAt;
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
    private static bool failed, flooding, bursts;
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
        foreach (var x in entries) x.Grid.OnGridSplit -= Broke;
        entries.Clear();
        while (parts.TryDequeue(out _)) { }
        job = null;
        current = none;
        afloat = false;
        EndBurst();
    }

    /// <summary>Every tick, after the bridge.</summary>
    /// <param name="rising">rooms fill slowly (step 7b)</param>
    /// <param name="bursting">and the simulation is there to do it for one of them</param>
    public static void Update(bool wanted, bool rising, bool bursting)
    {
        flooding = rising;
        bursts = rising && bursting;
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
            TakeParts();
            if (tick % LookEvery == 1)
                LookAround(camera.Position);
            Read();
            foreach (var x in entries)
                if (x.Volume?.Flood != null && !x.Grid.Closed) Rise(x);
            FollowBurst(camera.Position);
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
            {
                entries.Add(entry = new Entry { Grid = g });
                g.OnGridSplit += Broke;
            }
            entry.Kept = true;
            entry.Distance = g.PositionComp.WorldAABB.DistanceSquared(eye);
            entry.RenderId = HullShape.RenderRoot(g);
        }
        found.Clear();
        entries.Sort((a, b) => a.Kept != b.Kept ? b.Kept.CompareTo(a.Kept) : a.Distance.CompareTo(b.Distance));
        while (entries.Count > 0 && (entries.Count > MaxLooked || !entries[entries.Count - 1].Kept))
        {
            entries[entries.Count - 1].Grid.OnGridSplit -= Broke;
            entries.RemoveAt(entries.Count - 1);
        }
    }

    // ---- a grid that breaks in two (an explosion)

    private static readonly ConcurrentQueue<(MyCubeGrid From, MyCubeGrid Part)> parts = new ConcurrentQueue<(MyCubeGrid, MyCubeGrid)>();
    private static void Broke(MyCubeGrid from, MyCubeGrid part) => parts.Enqueue((from, part));

    /// <summary>
    /// The game makes a new grid of the part that broke off, with its blocks where they were in the old one. Its rooms were dry until now, as the old one
    /// knows: so they fill. As a grid that is only just met they would be the sea at once.
    /// </summary>
    private static void TakeParts()
    {
        while (parts.TryDequeue(out var p))
        {
            Entry from = null;
            bool known = false;
            foreach (var x in entries)
            {
                if (x.Grid == p.From) from = x;
                known |= x.Grid == p.Part;
            }
            if (known || from?.Volume == null || p.Part.Closed || p.Part.BlocksCount < LeastPart || entries.Count >= MaxLooked)
                continue;
            var entry = new Entry { Grid = p.Part, Volume = from.Volume.Copy(), SettledAt = from.SettledAt, Distance = from.Distance, RenderId = HullShape.RenderRoot(p.Part) };
            entry.Above = OverTheSea(p.Part, out _, out entry.Middle);
            entry.AboveAt = tick;
            entries.Add(entry);
            p.Part.OnGridSplit += Broke;
            Log.Info($"Flooding: '{p.Part.DisplayName}', {p.Part.BlocksCount} blocks, broke off '{p.From.DisplayName}'");
        }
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
                if (was != null && now != null && now != was && done.Waters != null)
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
                bool same = !moved && (known?.Flood == null || known.Flood.Still) && mine.Shape != null && mine.Shape.Same(shape);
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
    private const double Bobs = 0.7;            // m/s: at more it goes up or down for good

    /// <summary>The sea's up and height in the grid's frame, kept while they change little. True: they are new.</summary>
    private static bool Afloat(Entry entry)
    {
        double above = OverTheSea(entry.Grid, out Vector3 localUp, out Vector3 localCentre);
        double since = (tick - entry.AboveAt) / 60.0;
        if (!double.IsNaN(entry.Above))
        {
            // Blocks that are gone move its middle, not the ship; and a ship that sinks is no boat that bobs
            entry.Above += Vector3.Dot(localUp, localCentre - entry.Middle);
            double rising = entry.Grid.Physics == null || entry.Grid.IsStatic ? 0 : Vector3.Dot(localUp, (Vector3)Vector3D.TransformNormal(entry.Grid.Physics.LinearVelocity, MatrixD.Transpose(entry.Grid.WorldMatrix)));
            entry.Above += Math.Sign(rising) * Math.Max(Math.Abs(rising) - Bobs, 0) * since;
        }
        entry.Middle = localCentre;
        entry.AboveAt = tick;
        // Put somewhere else at once: no evening out, and what is dry there is no flood
        bool jumped = double.IsNaN(entry.Above) || Math.Abs(above - entry.Above) > 3 + Bobs / Evened * since;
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
    private static double OverTheSea(MyCubeGrid grid, out Vector3 localUp, out Vector3 localCentre) => OverTheSea(grid, out localUp, out localCentre, out _);

    private static double OverTheSea(MyCubeGrid grid, out Vector3 localUp, out Vector3 localCentre, out long planet)
    {
        Vector3D centre = grid.PositionComp.WorldAABB.Center;
        double above = OverTheSea(centre, out Vector3D up, out planet);
        MatrixD back = MatrixD.Transpose(grid.WorldMatrix);
        localUp = (Vector3)Vector3D.TransformNormal(up, back);
        localCentre = (Vector3)Vector3D.TransformNormal(centre - grid.WorldMatrix.Translation, back);
        return above;
    }

    /// <summary>How high a point is over the nearest sea with its waves (m).</summary>
    private static double OverTheSea(Vector3D centre, out Vector3D up, out long planet)
    {
        planet = 0;
        double best = double.MaxValue, above = 0;
        up = Vector3D.Up;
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
            planet = w.PlanetId;
        }
        return above;
    }

    // ---- the rooms that fill and drain (step 7b)

    private const int Settling = 600;           // ticks
    private const double SeenInto = 40;         // m from the eye: from further off a wreck's full rooms may be the sea

    private static void Rise(Entry entry)
    {
        var flood = entry.Volume.Flood;
        // The sea at each room's own holes: over a long station a wave is up at one end and down at the other
        MatrixD world = entry.Grid.WorldMatrix;
        foreach (var r in flood.Rooms)
            r.Sea = Vector3.Dot(flood.Up, r.Door) - (float)OverTheSea(Vector3D.Transform((Vector3D)r.Door, world), out _, out _);
        flood.Near = entry.Distance < SeenInto * SeenInto;
        flood.Run(1f / 60);
        if (flood.Changed)
            entry.ReadAt = Math.Min(entry.ReadAt, tick - ReadEvery);     // a room is the sea now, or dry: ask at once
    }

    // ---- the room the simulation floods (D22)

    private static volatile BurstState burst;
    /// <summary>For the render side, null: none. As of this tick, never changed after it is published.</summary>
    public static BurstState Burst => burst;
    private static BurstTime burstTime;
    private static Entry burstIn;
    private static BurstRoom burstRoom;
    private static int burstNumber;             // of that room, in the grid's newest reading; 0: it is gone
    private static bool wrecked;
    private static volatile BurstRoom wreck;    // what is left of it then, once that is worked out

    private static void EndBurst()
    {
        burstTime = default;
        burstIn = null;
        burstRoom = null;
        burst = null;
        wrecked = false;
        wreck = null;
    }

    /// <summary>
    /// A ship blown open so wide that its hold is no room any more, or one that is full: the water is the sea's now. It does not stop at once,
    /// but runs in over the walls that are left, and calms down.
    /// </summary>
    private static void FollowWreck(Vector3D eye)
    {
        burstNumber = 0;
        // She goes under: the box around all of her takes this water over as it is (HullFluid.PrepareSinking), long before it has run out
        if (GivesWay(burstIn, eye))
        {
            burstTime.Running = false;
            Log.Info($"Flooding: '{burstIn.Grid.DisplayName}': the room is the sea's now, and she goes under");
            return;
        }
        if (!wrecked)
        {
            wrecked = true;
            Log.Info($"Flooding: '{burstIn.Grid.DisplayName}': the room is the sea's now, the simulation runs out");
            DryShape shape = burstIn.Shape;
            DryVolume rooms = burstIn.Volume;
            BurstRoom before = burstRoom;
            if (shape != null)
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    // Without it the walls stay as they were for these few seconds
                    try { wreck = BurstRoom.Wreck(shape, rooms, before); }
                    catch (Exception e) { Log.Error(e, "What is left around a flooded room could not be worked out"); }
                });
        }
        var left = wreck;
        if (left != null && left.GoesOnFrom(burstRoom)) burstRoom = left;
        burstTime.Wreck(Speed(burstIn.Grid), Distance(burstIn.Grid, burstRoom, eye), 1f / 60);
    }

    private static void FollowBurst(Vector3D eye)
    {
        if (burstTime.Running)
        {
            // (Once a wreck is under all the way it is none of the entries any more)
            var flood = burstIn.Grid.Closed || !entries.Contains(burstIn) ? null : burstIn.Volume?.Flood;
            // Its walls may have changed since: more holes, a door. With another box the water could not stay. While little is in there it starts anew in that;
            // later it calms down to the level in the walls it had
            bool on = flood?.Burst != null && flood.Burst.GoesOnFrom(burstRoom);
            FloodRoom room = null;
            if (on) room = flood.Rooms[flood.BurstNumber - Flood.FirstNumber];
            else if (flood != null)
                foreach (var r in flood.Rooms)
                    if (r.Hold && room == null) room = r;
            // Another box, for the same room or, with that one gone, for the next
            FloodRoom other = on || flood?.Burst == null ? null : flood.Rooms[flood.BurstNumber - Flood.FirstNumber];
            if (!bursts || burstIn.Grid.Closed
                || other != null && (room == null || room == other) && BurstTime.Starts(other, other.Sea, Speed(burstIn.Grid), Distance(burstIn.Grid, flood.Burst, eye)))
                burstTime.Running = false;
            else if (room == null)
                FollowWreck(eye);
            else
            {
                if (on) burstRoom = flood.Burst;
                burstNumber = room.Number;
                burstTime.Next(room, room.Sea, Speed(burstIn.Grid), Distance(burstIn.Grid, burstRoom, eye), 1f / 60, on, GivesWay(burstIn, eye));
            }
            if (!burstTime.Running) EndBurst();
        }
        if (!burstTime.Running && bursts)
            foreach (var x in entries)
            {
                var flood = x.Volume?.Flood;
                if (flood?.Burst == null || x.Grid.Closed || HullShape.AnySinks && !InRoom(x, eye) || !BurstTime.Starts(flood.Rooms[flood.BurstNumber - Flood.FirstNumber], flood.Rooms[flood.BurstNumber - Flood.FirstNumber].Sea, Speed(x.Grid), Distance(x.Grid, flood.Burst, eye)))
                    continue;
                burstTime.Start();
                burstIn = x;
                burstRoom = flood.Burst;
                burstNumber = flood.BurstNumber;
                Vector3 size = burstRoom.High - burstRoom.Low;
                Log.Info($"Flooding: '{x.Grid.DisplayName}': the simulation takes over a room of {size.X:F0} x {size.Y:F0} x {size.Z:F0} m with what is around it");
                break;
            }
        // However it ended, and in whichever reading of the grid: only the room it is at is held
        foreach (var x in entries)
        {
            var flood = x.Volume?.Flood;
            if (flood == null) continue;
            for (int k = 0; k < flood.Rooms.Length; k++)
                flood.Rooms[k].Hold = burstTime.Running && x == burstIn && k == burstNumber - Flood.FirstNumber;
        }
        if (!burstTime.Running)
        {
            burst = null;
            return;
        }
        OverTheSea(burstIn.Grid, out Vector3 localUp, out _, out long planet);
        // The grid's axes: the one nearest to up, and the room's long side
        Vector3I up = Vector3I.Round(Vector3.DominantAxisProjection(localUp) / localUp.AbsMax()), ahead = Vector3I.Zero;
        Vector3 room3 = (burstRoom.High - burstRoom.Low) * (Vector3.One - Vector3.Abs(new Vector3(up)));
        ahead[room3.X >= room3.Y && room3.X >= room3.Z ? 0 : room3.Y >= room3.Z ? 1 : 2] = 1;
        var grid = burstIn.Grid;
        Vector3 velocity = Vector3.Zero, spin = Vector3.Zero;
        if (grid.Physics != null && !grid.IsStatic)
        {
            velocity = grid.Physics.GetVelocityAtPoint(grid.WorldMatrix.Translation);
            spin = grid.Physics.AngularVelocity;
        }
        Vector3 level = 0.5f * (burstRoom.RoomLow + burstRoom.RoomHigh);
        if (burstNumber != 0)
        {
            var now = burstIn.Volume.Flood;
            // Full, it has no surface any more. That of the last reading, in a ship that has turned since, would leave air under its highest corner
            var its = now.Rooms[burstNumber - Flood.FirstNumber];
            level = its.Surface(now.Up, now.Cell).Middle;
            if (its.Sea > its.Top) level += now.Up * (4 * MathHelper.Clamp((float)(its.Water / its.Total - 0.97) / 0.029f, 0, 1));
        }
        burst = new BurstState
        {
            Ship = new HullState(grid.EntityId, planet, burstRoom.Open, burstIn.RenderId, grid.WorldMatrix, velocity, spin, ahead, up), Room = burstRoom,
            Number = burstNumber, Floats = !grid.IsStatic, Level = level, Calm = burstTime.Calm,
        };
    }

    /// <summary>
    /// There is only one simulation, and the sea closes over all of this ship, or of the other half of it (D26): that is more to look at than the water in one of its rooms. Not for an eye in a room of hers. While it does, no burst starts in another ship either.
    /// </summary>
    private static bool GivesWay(Entry entry, Vector3D eye) => !InRoom(entry, eye) &&
        HullShape.SinksBy(Vector3D.Transform((burstRoom.Low + burstRoom.High) / 2, entry.Grid.WorldMatrix), Vector3.Distance(burstRoom.Low, burstRoom.High) / 2);

    private static bool InRoom(Entry entry, Vector3D eye) => entry.Volume != null &&
        entry.Volume.At((Vector3)Vector3D.TransformNormal(eye - entry.Grid.WorldMatrix.Translation, MatrixD.Transpose(entry.Grid.WorldMatrix))) >> 4 != 0;

    private static float Speed(MyCubeGrid grid) => grid.Physics == null || grid.IsStatic ? 0 : grid.Physics.LinearVelocity.Length();

    /// <summary>From the eye to a room (m), 0 in it.</summary>
    private static float Distance(MyCubeGrid grid, BurstRoom room, Vector3D eye)
    {
        var local = (Vector3)Vector3D.TransformNormal(eye - grid.WorldMatrix.Translation, MatrixD.Transpose(grid.WorldMatrix));
        return Vector3.Distance(local, Vector3.Clamp(local, room.RoomLow, room.RoomHigh));
    }

    private static void Publish()
    {
        afloat = entries.Count > 0;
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
                    list[n].Bursting = x == burstIn ? burstNumber : 0;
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
