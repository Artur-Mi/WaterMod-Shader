using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using VRageMath;

namespace FluidBox
{
    /// <summary>
    /// Part of the command "field": rooms that fill and drain (Flood.cs, M8 step 7b), against sums by hand: how much a room holds, how
    /// fast water comes in through a hole, what goes from room to room, and that nothing gets lost when a grid is read again.
    /// </summary>
    static class FloodCheck
    {
        const float Block = 2.5f, Tick = 1 / 60f, G = 9.81f;

        /// <summary>Steel around n.X x n.Y x n.Z blocks of air from 0 on; hole: positions of the steel that are missing.</summary>
        static DryShape Box(Vector3I n, Func<Vector3I, bool> wall, params Vector3I[] holes)
        {
            bool Steel(Vector3I p) => !holes.Contains(p) && p.X >= -1 && p.Y >= -1 && p.Z >= -1 && p.X <= n.X && p.Y <= n.Y && p.Z <= n.Z
                && (p.X == -1 || p.Y == -1 || p.Z == -1 || p.X == n.X || p.Y == n.Y || p.Z == n.Z || wall != null && wall(p));
            return DryShape.Read(new Vector3I(-1), n, Block, Steel, (p, q) => Steel(p) || Steel(q));
        }

        /// <summary>One reading after another, as DryRooms.Read does it.</summary>
        static DryVolume Again(DryShape shape, Vector3 up, float sea, DryVolume before)
        {
            var waters = before?.Flood?.Waters();
            var v = DryVolume.Build(shape, up, sea, true, before, waters);
            if (v?.Flood != null && before?.Flood != null) v.Flood.Take(before.Flood, waters);
            return v;
        }

        /// <summary>The room the simulation floods (Burst.cs, HullBox.cs): its walls, its box and its time.</summary>
        static void Burst(Action<string, double, double, string> say)
        {
            var up = Vector3.Up;
            float sea = 2.5f + 4;
            var hole = new Vector3I(-1, 1, 1);
            var n = new Vector3I(3);
            var tight = DryVolume.Build(Box(n, null), up, sea);
            var holed = Again(Box(n, null, hole), up, sea, tight);
            var burst = holed.Flood?.Burst;
            if (burst == null || holed.Flood.BurstNumber != Flood.FirstNumber) { say("burst: the holed room is one for the simulation", 1, 0, "wrong"); return; }
            // By the blocks: shut, the room is solid and its hole the sea's, where that is drawn; open, both are not
            int wrong = 0, seen = 0;
            var rnd = new Random(4);
            for (int i = 0; i < 20000; i++)
            {
                var p = new Vector3((float)(rnd.NextDouble() * 16 - 5), (float)(rnd.NextDouble() * 14 - 4), (float)(rnd.NextDouble() * 14 - 4));
                if (Vector3.Min(p, burst.Low + 0.7f) != burst.Low + 0.7f || Vector3.Max(p, burst.High - 0.7f) != burst.High - 0.7f) continue;
                Vector3 c = p / Block, edge = new Vector3(Math.Abs(c.X - (float)Math.Round(c.X)), Math.Abs(c.Y - (float)Math.Round(c.Y)), Math.Abs(c.Z - (float)Math.Round(c.Z)));
                if (edge.X > 0.3f || edge.Y > 0.3f || edge.Z > 0.3f) continue;          // well inside a block
                var b = Vector3I.Round(c);
                if (b == hole && c.X - b.X > 0.15f) continue;         // the room's cells begin a quarter of a block before the hole's end
                bool inside = b.X >= 0 && b.Y >= 0 && b.Z >= 0 && b.X < 3 && b.Y < 3 && b.Z < 3 || b == hole;
                bool hull = b.X >= -1 && b.Y >= -1 && b.Z >= -1 && b.X <= 3 && b.Y <= 3 && b.Z <= 3;
                seen++;
                if (burst.Shut.At(p) < 0 != (hull && b != hole) || burst.Open.At(p) < 0 != (hull && !inside)) wrong++;
            }
            say($"burst: walls, room and hole at {seen} places", wrong + (seen < 1000 ? 1 : 0), 0, "wrong");
            say("burst: sea before the hole, walls elsewhere", Math.Abs(burst.RoomLow.X - burst.Low.X - 6.875f) + Math.Abs(burst.High.X - burst.RoomHigh.X - 2.5f) + Math.Abs(burst.RoomLow.X + 3.75f), 0.01, "");
            // The same walls again: the same object, so that nothing starts anew
            var again = Again(Box(n, null, hole), up, sea, holed);
            say("burst: nothing changed, the same room", ReferenceEquals(again.Flood?.Burst, burst) ? 0 : 1, 0, "wrong");
            // Another hole in the same side: the water runs on
            var more = Again(Box(n, null, hole, new Vector3I(-1, 2, 1)), up, sea, holed).Flood?.Burst;
            say("burst: a second hole, and the water in it goes on", more != null && more != burst && more.GoesOnFrom(burst) ? 0 : 1, 0, "wrong");
            // Small ships and rooms that stay shut have none
            say("burst: none in a tight room", tight.Flood?.Burst == null ? 0 : 1, 0, "wrong");

            // Its box, the ship lying anyhow by a few degrees: all of the room is in it, its corners where the ship has them
            const double radius = 60000;
            double off = 0, outside = 0;
            for (int seed = 0; seed < 20; seed++)
            {
                rnd = new Random(seed);
                Vector3D y = Vector3D.Normalize(new Vector3D(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5));
                var world = MatrixD.CreateRotationX(rnd.NextDouble() * 0.16 - 0.08) * MatrixD.CreateRotationZ(rnd.NextDouble() * 0.16 - 0.08) * MatrixD.CreateRotationY(rnd.NextDouble() * 6)
                    * MatrixD.CreateWorld(Vector3D.Zero, Vector3D.CalculatePerpendicularVector(y), y);
                world.Translation = y * (radius - sea);
                var water = new WaterSnapshot(1, Vector3D.Zero, radius, 1, 0.04f, 3, 0, 0, Vector3D.Up, Vector3D.Zero, true, true, null, null, null, 1234.5, 0, 60, 1, 1);
                var ship = new HullState(1, 1, burst.Open, 0, world, Vector3.Zero, Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
                var box = new ClientPlugin.Render.HullBox();
                if (!box.LayOut(ship, burst, water, world, seed % 2 == 1) || !box.Place(ship, burst, water, world)) { outside = 99; break; }
                box.Step(ship, water, world, 1234.5);
                box.SetRoom(new BurstState { Ship = ship, Room = burst, Number = 2, Level = new Vector3(2.5f, 1, 2.5f) }, water, world, 1234.5);
                // The calm sea in the box is the drawn one, with the swell that is there
                WaveNoiseMirror.Split(box.Y, radius, 1234.5, 3, out var cell, out var frac);
                double lift = WaveNoiseMirror.NoiseGrad(cell, frac).W;
                off = Math.Max(off, Math.Abs(box.H.RoomLow.W - lift));
                Vector3D level = box.Corner + box.X * (box.Nx * box.Dx / 2) + box.Z * (box.Nz * box.Dx / 2) + box.Y * box.Rest;
                off = Math.Max(off, Math.Abs(level.Length() - radius));
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? burst.RoomLow.X : burst.RoomHigh.X, (i & 2) == 0 ? burst.RoomLow.Y : burst.RoomHigh.Y, (i & 4) == 0 ? burst.RoomLow.Z : burst.RoomHigh.Z);
                    Vector3D q = Vector3D.Transform((Vector3D)corner, world) - box.Corner;
                    double qx = Vector3D.Dot(q, box.X), qy = Vector3D.Dot(q, box.Y), qz = Vector3D.Dot(q, box.Z);
                    outside = Math.Max(outside, Math.Max(Math.Max(-qx, qx - box.Nx * box.Dx), Math.Max(Math.Max(-qz, qz - box.Nz * box.Dx), -qy)));
                    outside = Math.Max(outside, Math.Max(box.H.RoomLow.X - qx, qx - box.H.RoomHigh.X));
                }
            }
            say("burst: the box's calm level and swell", off, 0.01, "m");
            say("burst: the room out of its box, the ship leaning and turned", Math.Max(outside, 0), 0.01, "m");

            // The strip along the box's sides where the sea is kept calm and filled up (HullFluid.Allocate) stays out of the room, with coarse cells too
            var sizes = new HashSet<float>();
            double least = 99;
            foreach (var m in new[] { new Vector3I(3), new Vector3I(8, 3, 6), new Vector3I(16, 3, 8), new Vector3I(24, 3, 10), new Vector3I(32, 4, 14) })
            {
                var large = Again(Box(m, null, hole), up, sea, DryVolume.Build(Box(m, null), up, sea)).Flood?.Burst;
                if (large == null) { least = -99; break; }
                for (int seed = 0; seed < 10; seed++)
                {
                    rnd = new Random(seed);
                    var world = MatrixD.CreateRotationX(rnd.NextDouble() * 0.1 - 0.05) * MatrixD.CreateRotationZ(rnd.NextDouble() * 0.1 - 0.05) * MatrixD.CreateRotationY(rnd.NextDouble() * 6);
                    world.Translation = new Vector3D(0, radius - sea, 0);
                    var water = new WaterSnapshot(1, Vector3D.Zero, radius, 1, 0.04f, 3, 0, 0, Vector3D.Up, Vector3D.Zero, true, true, null, null, null, 1234.5, 0, 60, 1, 1);
                    var ship = new HullState(1, 1, large.Open, 0, world, Vector3.Zero, Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
                    var box = new ClientPlugin.Render.HullBox();
                    if (!box.LayOut(ship, large, water, world, seed % 2 == 1)) continue;        // too large: it rises level only
                    box.Place(ship, large, water, world);
                    sizes.Add(box.Dx);
                    double strip = ClientPlugin.Render.HullBox.Strip(box.Dx) * box.Dx;
                    for (int i = 0; i < 8; i++)
                    {
                        var corner = (new Vector3((i & 1) == 0 ? 0 : m.X, (i & 2) == 0 ? 0 : m.Y, (i & 4) == 0 ? 0 : m.Z) - 0.5f) * Block;
                        Vector3D q = Vector3D.Transform((Vector3D)corner, world) - box.Corner;
                        double qx = Vector3D.Dot(q, box.X), qz = Vector3D.Dot(q, box.Z);
                        least = Math.Min(least, Math.Min(Math.Min(qx, box.Nx * box.Dx - qx), Math.Min(qz, box.Nz * box.Dx - qz)) - strip);
                    }
                }
            }
            say($"burst: the calm strip's reach into the room, cells of {string.Join(", ", sizes.OrderBy(x => x))} m", Math.Max(-least, 0), 0.01, "m");

            // A ship that goes down with it: the room stays in its box, whose sea is the real one until the ceiling is under as well; from then on the walls stand still in it
            {
                double left = 0, false_ = 0, moves = 0, missing = 0, lingers = 0, jump = 0, dragged = 0;
                foreach (var m in new[] { new Vector3I(3), new Vector3I(4, 3, 3), new Vector3I(8, 3, 6) })
                {
                    var large = Again(Box(m, null, hole), up, sea, DryVolume.Build(Box(m, null), up, sea)).Flood?.Burst;
                    if (large == null) { left = 99; break; }
                    var box = new ClientPlugin.Render.HullBox();
                    var water = new WaterSnapshot(1, Vector3D.Zero, radius, 1, 0.04f, 3, 0, 0, Vector3D.Up, Vector3D.Zero, true, true, null, null, null, 1234.5, 0, 60, 1, 1);
                    float tall = large.RoomHigh.Y - large.RoomLow.Y, before = 1;
                    for (int i = 0; i <= 400; i++)
                    {
                        double down = i * 0.05, lean = Math.Min(i * 0.002, 0.5);         // 1.5 m/s
                        var middle = (Vector3D)(large.RoomLow + large.RoomHigh) / 2;
                        var world = MatrixD.CreateTranslation(-middle) * MatrixD.CreateRotationZ(-lean) * MatrixD.CreateTranslation(middle);
                        world.Translation += new Vector3D(0, radius - sea - down, 0);
                        var ship = new HullState(1, 1, large.Open, 0, world, new Vector3(0, -1.5f, 0), Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
                        if (i == 0 && !box.LayOut(ship, large, water, world, false, true) || !box.Place(ship, large, water, world)) { left = 99; break; }
                        box.Step(ship, water, world, 1234.5);
                        double highest = -99;
                        for (int c = 0; c < 8; c++)
                        {
                            Vector3D q = Vector3D.Transform((Vector3D)large.Corner(c), world);
                            highest = Math.Max(highest, q.Length() - radius);
                            q -= box.Corner;
                            double x = Vector3D.Dot(q, box.X), z = Vector3D.Dot(q, box.Z);
                            left = Math.Max(left, Math.Max(-Vector3D.Dot(q, box.Y), Math.Max(Math.Max(-x, x - box.Nx * box.Dx), Math.Max(-z, z - box.Nz * box.Dx))));
                        }
                        double under = radius - (box.Corner + box.X * (box.Nx * box.Dx / 2) + box.Z * (box.Nz * box.Dx / 2) + box.Y * box.Rest).Length();
                        if (highest > 0 && m.X < 8) false_ = Math.Max(false_, under);        // a long room leans deeper than the box is made
                        if (i == 400) moves = Math.Max(moves, Math.Abs(box.H.HullAt0.Y));
                        // How much of its sea is drawn: all of it as long as the box lies at the real one, none once it is 0.75 m down, and softly between
                        if (under < 0.001) missing = Math.Max(missing, 1 - box.RealSea);
                        if (under > 0.8) lingers = Math.Max(lingers, box.RealSea);
                        jump = Math.Max(jump, Math.Abs(box.RealSea - before));
                        before = box.RealSea;
                    }
                    // Of a wreck the room is gone: the box stays with the sea and the hull goes down through its floor
                    var stays = new ClientPlugin.Render.HullBox();
                    for (int i = 0; i <= 400; i += 20)
                    {
                        var middle = (Vector3D)(large.RoomLow + large.RoomHigh) / 2;
                        var world = MatrixD.CreateTranslation(-middle) * MatrixD.CreateTranslation(middle);
                        world.Translation += new Vector3D(0, radius - sea - i * 0.05, 0);
                        var ship = new HullState(1, 1, large.Open, 0, world, new Vector3(0, -1.5f, 0), Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
                        if (i == 0 && !stays.LayOut(ship, large, water, world, false, true)) { dragged = 99; break; }
                        if (!stays.Place(ship, large, water, world, true)) break;       // its floor has let her go
                        dragged = Math.Max(dragged, Math.Max(radius - (stays.Corner + stays.X * (stays.Nx * stays.Dx / 2) + stays.Z * (stays.Nz * stays.Dx / 2) + stays.Y * stays.Rest).Length(), 1 - stays.RealSea));
                    }
                }
                say("burst: a hold that goes down out of its box", Math.Max(left, 0), 0.01, "m");
                say("burst: its box's sea lower than the real one with its ceiling still over that", false_, 0.01, "m");
                say("burst: its walls' way up or down in the box at 20 m", moves, 0.02, "m/s");
                say("burst: its box's sea missing from the picture while it is the real one", missing, 0.01, "");
                say("burst: that sea still in the picture with the box 0.8 m down", lingers, 0.01, "");
                say("burst: how much of it goes in one step", jump, 0.25, "");
                say("burst: a wreck's box going down with her", dragged, 0.01, "m");
            }

            // An explosion breaks a ship in two through her hold (DryRooms.TakeParts): each part is a grid of its own with half of it, open where she broke, and it fills from there
            {
                var m = new Vector3I(8, 3, 4);
                DryShape Part(int from, int to)
                {
                    bool Steel(Vector3I p) => p.X >= from && p.X <= to && (p.X == -1 || p.X == m.X || p.Y == -1 || p.Y == m.Y || p.Z == -1 || p.Z == m.Z)
                        && p.X >= -1 && p.X <= m.X && p.Y >= -1 && p.Y <= m.Y && p.Z >= -1 && p.Z <= m.Z;
                    return DryShape.Read(new Vector3I(from, -1, -1), new Vector3I(to, m.Y, m.Z), Block, Steel, (p, q) => Steel(p) || Steel(q));
                }
                var whole = DryVolume.Build(Box(m, null), up, sea);
                double size = 0, wide = 0, starts_ = 0, fits = 0, shared = 0;
                float half = 4 * 3 * 4 * Block * Block * Block, end_ = 3 * 4 * Block * Block;
                foreach (var part in new[] { Part(-1, 3), Part(4, 8) })
                {
                    var f = Again(part, up, sea, whole.Copy()).Flood;
                    if (f == null || f.Rooms.Length != 1) { size = 9; break; }
                    size = Math.Max(size, Math.Abs(f.Rooms[0].Total / half - 1));
                    wide = Math.Max(wide, Math.Abs(f.Rooms[0].Openings.Where(o => o.To == 0).Sum(o => o.Area) / end_ - 1));
                    starts_ = Math.Max(starts_, f.Rooms[0].Water / half);
                    if (f.Burst == null) fits = 1;
                }
                say("blast: each half's part of the hold", size, 0.05, "");
                say("blast: open where the ship broke", wide, 0.05, "");
                say("blast: and dry at first", starts_, 0.01, "");
                say("blast: both are rooms for the simulation", fits, 0, "wrong");
                // Broken while water was in it: each half keeps its share, and what is copied runs by itself
                var leaking = Again(Box(m, null, hole), up, sea, whole);
                while (leaking.Flood.Rooms[0].Water < 0.4 * leaking.Flood.Rooms[0].Total) leaking.Flood.Run(Tick, sea);
                double had = leaking.Flood.Rooms[0].Water;
                foreach (var part in new[] { Part(-1, 3), Part(4, 8) }) shared += Again(part, up, sea, leaking.Copy()).Flood?.Rooms.Sum(r => r.Water) ?? 0;
                say("blast: water that was in it, over both halves", Math.Abs(shared / had - 1), 0.05, "");
                var copy = leaking.Copy();
                for (int i = 0; i < 60; i++) copy.Flood.Run(Tick, sea);
                say("blast: a copy leaves the rooms it is from alone", Math.Abs(leaking.Flood.Rooms[0].Water - had), 0, "m3");
                // Hit again on another side: another box. The old one calms down to the level, and is not cut off
                var twice = Again(Box(m, null, hole, new Vector3I(2, 1, m.Z)), up, sea, leaking);
                bool goes = twice.Flood?.Burst != null && twice.Flood.Burst.GoesOnFrom(leaking.Flood.Burst);
                var fade = new BurstTime();
                fade.Start();
                double took = 0;
                for (; took < 9 && fade.Running; took += Tick) fade.Next(twice.Flood.Rooms[0], sea, 0, 10, Tick, goes);
                say($"blast: a second hit from another side, the simulation calms in {took:0.0} s", twice.Flood?.Burst != null && !goes && took > 2 && took < 3 ? 0 : 1, 0, "wrong");
                fade = new BurstTime();
                fade.Start();
                double hurried = 0;
                for (; hurried < 9 && fade.Running; hurried += Tick) fade.Next(leaking.Flood.Rooms[0], sea, 0, 10, Tick, true, true);
                say($"blast: the ship goes under, the simulation calms in {hurried:0.0} s", hurried > 1 && hurried < 1.5 ? 0 : 1, 0, "wrong");
                // All of one end is gone, and the deck: no room any more. The same box runs out with the walls that are left
                {
                    bool Steel(Vector3I p) => p.X >= -1 && p.X <= 3 && p.Y >= -1 && p.Y < m.Y && p.Z >= -1 && p.Z <= m.Z && (p.X == -1 || p.Y == -1 || p.Z == -1 || p.Z == m.Z);
                    var shape = DryShape.Read(new Vector3I(-1, -1, -1), new Vector3I(3, m.Y - 1, m.Z), Block, Steel, (p, q) => Steel(p) || Steel(q));
                    var rest = Again(shape, up, sea, leaking);
                    var was = leaking.Flood.Burst;
                    var left = BurstRoom.Wreck(shape, rest, was);
                    Vector3 Middle(int x, int y, int z) => new Vector3(x, y, z) * Block;
                    float inWall = Math.Max(left.Open.At(Middle(-1, 1, 1)), left.Open.At(Middle(1, -1, 1))), free = Math.Min(left.Open.At(Middle(m.X, 1, 1)), left.Open.At(Middle(1, m.Y, 1)));
                    say("blast: it runs out in the same box", left.GoesOnFrom(was) && left.Open.Size == was.Open.Size && left.Low == was.Low ? 0 : 1, 0, "wrong");
                    say("blast: the walls that are left are there, those that are gone are not", inWall < -0.5f && free > 0.5f ? 0 : 1, 0, "wrong");
                    var runsOut = new BurstTime();
                    runsOut.Start();
                    // So wide a hole fills it by hand within a second: the level is up while the sea still runs in
                    var filled = leaking.Copy().Flood.Rooms[0];
                    filled.Water = 0.99 * filled.Total;
                    for (int i = 0; i < 40; i++) runsOut.Next(filled, sea, 1, 10, Tick);
                    double lasts = 0, full = 0, most = runsOut.Calm, before = most, jump = 0;
                    for (; lasts < 20 && runsOut.Running; lasts += Tick)
                    {
                        runsOut.Wreck(1, 10, Tick);
                        if (runsOut.Calm == 0) full = lasts;
                        jump = Math.Max(jump, Math.Abs(runsOut.Calm - before));
                        before = runsOut.Calm;
                    }
                    say($"blast: {100 * most:0} % calm when the hold is gone, no jump from there", most > 0.1 && jump < 0.03 ? 0 : 1, 0, "wrong");
                    say($"blast: the sea runs in for {full:0.0} s, over after {lasts:0.0} s", full > 3.5 && full < 4.5 && lasts > 6 && lasts < 7 ? 0 : 1, 0, "wrong");
                }
            }

            // Its time: starts in the nearly empty room, runs until the level is up, then fades; and gives way to a ship that sails off
            var flood = Again(Box(n, null, hole), up, sea, tight).Flood;
            var room = flood.Rooms[0];
            bool starts = BurstTime.Starts(room, sea, 0, 10), late = false;
            var time = new BurstTime();
            time.Start();
            double from = 0, end = 0;
            for (int i = 0; i < 60 * 200 && time.Running; i++)
            {
                flood.Run(Tick, sea);
                time.Next(room, sea, 0, 10, Tick);
                late |= room.Water > 0.5 * room.Total && BurstTime.Starts(room, sea, 0, 10);
                if (from == 0 && time.Calm > 0) from = i * Tick;
                end = i * Tick;
            }
            say($"burst: runs {end:0} s, calms from {from:0} s on, the room {100 * room.Water / room.Total:0} % full", starts && !late && !time.Running && end - from < 3 && room.Water > 0.9 * room.Total ? 0 : 1, 0, "wrong");
            time.Start();
            for (int i = 0; i < 60 * 4; i++) time.Next(holed.Flood.Rooms[0], sea, 12, 10, Tick);
            say("burst: over when the ship sails off", time.Running || BurstTime.Starts(holed.Flood.Rooms[0], sea, 12, 10) ? 1 : 0, 0, "wrong");
        }

        public static void Run(Gpu gpu, Action<string, double, double, string> say)
        {
            Burst(say);
            // The test room of the game: 3 x 3 x 3 blocks inside, its middle under 4 m of sea; one block of a side goes
            var n = new Vector3I(3);
            var hole = new Vector3I(-1, 1, 1);
            var up = Vector3.Up;
            float sea = 2.5f + 4, volume = 27 * Block * Block * Block, floor = -1.25f, area = Block * Block, side = 9 * area;
            var tight = Again(Box(n, null), up, sea, null);
            // Shut in the sea, as a room closed under water: full, and draining. (DryRooms.cs does not ask so of a grid it has just met.)
            say("flooding: a room shut under water starts full", Math.Abs(tight.Flood.Rooms.Single().Water / tight.Flood.Rooms[0].Total - 1), 0.001, "");
            tight = DryVolume.Build(Box(n, null), up, sea);
            var holed = Again(Box(n, null, hole), up, sea, tight);
            var room = holed.Flood?.Rooms.Length == 1 ? holed.Flood.Rooms[0] : null;
            if (room == null) { say("flooding: a hole makes one room that fills", 1, 0, "wrong"); return; }
            // The hole's own block was steel, a quarter of which counted as the room's
            say("flooding: what the test room holds, by hand", Math.Abs(room.Total / (volume + area * Block / 4) - 1), 0.01, "");
            say("flooding: how large its hole is", Math.Abs(room.Openings.Where(o => o.To == 0).Sum(o => o.Area) / area - 1), 0.01, "");
            // Where the drawing joins its water to the sea's (FloodLay.LayMouths): one hole, at the wall's end
            var mouth = room.Mouths.Length == 1 ? room.Mouths[0] : default;
            var there = new Vector3(-1.875f, 2.5f, 2.5f);
            say("flooding: where its hole is", room.Mouths.Length != 1 ? 99 : Math.Max(Vector3.Distance(mouth.At, new Vector3(-1.25f, 2.5f, 2.5f)), Vector3.Distance(room.Door, there) - 0.35), 0.01, "m");
            say("flooding: how wide and high that is", Math.Abs(2 * mouth.Along.Length() * (mouth.High - mouth.Low) / area - 1), 0.01, "");
            say("flooding: which way it leads in", Vector3.Distance(mouth.In, Vector3.Right) + Math.Abs(mouth.Along.X) + Math.Abs(mouth.Along.Y) + mouth.To, 1e-4, "");
            int Joined(float level, float seaThere)
            {
                room.Level = level; room.Sea = seaThere;
                var all = new[] { room.Surface(up, holed.Flood.Cell) };
                return ClientPlugin.Render.FloodLay.LayMouths(all, 0, 0, up, MatrixD.Identity, Vector3D.Zero, new Vector4[ClientPlugin.Render.FloodLay.Rows], 0);
            }
            float levelThen = room.Level, seaThen = room.Sea;
            // The sea higher, lower, a wave under the sill; under water on both sides; both far under the sill; the room drawn by the simulation is not asked
            bool right = Joined(2, 3) == 1 && Joined(3, 2) == 1 && Joined(0, 0.5f) == 1 && Joined(4.5f, 5) == 0 && Joined(-1, -1) == 0;
            room.Level = levelThen; room.Sea = seaThen;
            say("flooding: when its water is joined to the sea's", right ? 0 : 1, 0, "wrong");
            say("flooding: water in it at first", room.Water, 0.01, "m3");
            // By hand: as long as the water stands under the hole, the sea stands h over each quarter of a metre of it; then the root law
            double level = floor, held = 0, time = 0, dt = 0.001;
            double[] at = new double[3];
            for (int i = 0; i < 200000 && sea - level > 0.05; i++)
            {
                double flow = 0;
                for (int k = 0; k < 4; k++)
                {
                    double y = 2.5 - 1.25 + (k + 0.5) * 0.625;
                    flow += 0.6 * area / 4 * Math.Sqrt(2 * G * Math.Max(sea - Math.Max(level, y), 0));
                }
                held += flow * dt;
                time += dt;
                double full = held / (volume + area * Block / 4);
                if (full > 0.25 && at[0] == 0) at[0] = time;
                if (full > 0.75 && at[1] == 0) at[1] = time;
                if (full >= 1) break;
                level = floor + held / side;
            }
            at[2] = time;
            double worst = 0, t = 0;
            var got = new double[3];
            for (; t < 200 && !room.Done; t += Tick)
            {
                holed.Flood.Run(Tick, sea);
                if (room.Water > 0.25 * room.Total && got[0] == 0) got[0] = t;
                if (room.Water > 0.75 * room.Total && got[1] == 0) got[1] = t;
            }
            got[2] = t;
            for (int i = 0; i < 3; i++) worst = Math.Max(worst, Math.Abs(got[i] / at[i] - 1));
            say($"flooding: the test room is full after {t:0.0} s, by hand {at[2]:0.0} s", worst, 0.03, "");

            // Read again every half second on the way, and rolled over by up to 20 degrees meanwhile: no water lost or made
            var v = Again(Box(n, null, hole), up, sea, tight);
            var plain = Again(Box(n, null, hole), up, sea, tight);
            double lost = 0, slip = 0;
            for (int i = 0; i < 9; i++)
            {
                for (int k = 0; k < 30; k++) { v.Flood.Run(Tick, sea); plain.Flood.Run(Tick, sea); }
                double was = v.Flood.Rooms[0].Water;
                v = Again(Box(n, null, hole), up, sea, v);
                lost = Math.Max(lost, Math.Abs(v.Flood.Rooms[0].Water - was));
                slip = Math.Max(slip, Math.Abs(v.Flood.Rooms[0].Water - plain.Flood.Rooms[0].Water));
            }
            say("flooding: water lost when a grid is read again", lost, 0.5, "m3");
            say("flooding: nine readings on the way against none", slip, 5, "m3");
            double tilt = 0;
            for (int i = 1; i <= 10; i++)
            {
                double was = v.Flood.Rooms[0].Water;
                var leaning = Vector3.Normalize(new Vector3((float)Math.Sin(i * 0.035), 1, 0));
                v = Again(Box(n, null, hole), leaning, sea, v);
                tilt = Math.Max(tilt, Math.Abs(v.Flood.Rooms[0].Water - was));
            }
            say("flooding: water lost as it rolls by 2 degrees at a time", tilt, 1, "m3");

            // The hole is closed again: it drains in half a minute, and is a dry room after that
            v = Again(Box(n, null), up, sea, plain);
            bool shut = v.Flood != null && v.Flood.Rooms.Length == 1 && v.Flood.Rooms[0].Shut;
            double part = shut ? v.Flood.Rooms[0].Water / v.Flood.Rooms[0].Total : 0;
            for (t = 0; shut && t < 100 && !v.Flood.Rooms[0].Done; t += Tick) v.Flood.Run(Tick, sea);
            v = Again(Box(n, null), up, sea, v);
            say($"flooding: shut, it drains {part:P0} in {t:0.0} s", shut ? Math.Abs(t / (30 * part) - 1) : 1, 0.05, "");
            say("flooding: and is dry after that", v.Flood == null && v.IsDry(new Vector3(2.5f)) ? 0 : 1, 0, "wrong");

            Stays(say, Box(n, null), Box(n, null, hole), sea);
            TwoRooms(say);
            Boat(say);
            Levels(gpu, say);
        }

        /// <summary>Two rooms of 3 x 3 x 3 with a wall between them that has an open door, one of them holed.</summary>
        /// <summary>A full room with a small hole stays a room while the eye is near, or it would have the sea's daylight in it all at once.</summary>
        static void Stays(Action<string, double, double, string> say, DryShape tight, DryShape holed, float sea)
        {
            int wrong = 0, asked = 0;
            string which = "";
            void Want(bool right) { asked++; if (!right) { wrong++; which += " " + asked; } }
            void Fill(DryVolume x, float to) { for (int i = 0; i < 60 * 60; i++) { x.Flood.Near = true; x.Flood.Run(Tick, to); } }
            var before = DryVolume.Build(tight, Vector3.Up, sea);
            var v = Again(holed, Vector3.Up, sea, before);
            float under = Math.Max(sea, v.Flood.Rooms[0].Top + 1);
            Fill(v, under);
            Want(v.Flood.Rooms[0].Full && !v.Flood.Rooms[0].Done && v.Flood.Rooms[0].Dim && v.Flood.Rooms[0].Sky < 0.3f);
            var surfaces = v.Flood.Show(Vector3.Up, out var levels);
            Want((surfaces == null || surfaces.Length == 0) && levels.Of(v.Flood.Rooms[0].Number) >= DryLevels.All);
            Want(!v.Flood.Changed);
            // Read again it is the same room, still full
            v = Again(holed, Vector3.Up, under, v);
            Want(v?.Flood?.Rooms.Length == 1);
            if (v?.Flood == null) { say("flooding: a full dark room stays a room" + which, wrong, 0, "wrong"); return; }
            Fill(v, under);
            Want(v.Flood.Rooms[0].Full && !v.Flood.Rooms[0].Done);
            // Lifted up: it has a surface again, and runs out
            float low = v.Flood.Rooms[0].Bottom + 0.6f * (v.Flood.Rooms[0].Top - v.Flood.Rooms[0].Bottom);
            Fill(v, low);
            Want(!v.Flood.Rooms[0].Full && v.Flood.Show(Vector3.Up, out _)?.Length == 1);
            // From far off it may be the sea
            Fill(v, under);
            v.Flood.Near = false;
            v.Flood.Run(Tick, under);
            Want(v.Flood.Rooms[0].Done && v.Flood.Changed);
            say("flooding: a full dark room stays a room" + which, wrong, 0, "wrong");
        }

        static void TwoRooms(Action<string, double, double, string> say)
        {
            string which = "";
            int asked = 0;
            var n = new Vector3I(7, 3, 3);
            Vector3I hole = new Vector3I(-1, 1, 1), door = new Vector3I(3, 0, 1);
            Func<Vector3I, bool> between = p => p.X == 3, open = p => p.X == 3 && p != door;
            float sea = 2.5f + 4;
            int wrong = 0;
            void Want(bool right) { asked++; if (!right) { wrong++; which += " " + asked; } }
            // With the door shut only the holed room fills; the other stays dry
            var tight = DryVolume.Build(Box(n, between), Vector3.Up, sea);
            var v = Again(Box(n, between, hole), Vector3.Up, sea, tight);
            Vector3 near = new Vector3(2.5f, 1, 2.5f), far = new Vector3(12.5f, 1, 2.5f);
            Want(v.Flood?.Rooms.Length == 1);
            Want(v.IsDry(far) && !v.IsDry(near));
            // It opens when the first room is half full: the water goes on into the other
            for (int i = 0; i < 150; i++) v.Flood.Run(Tick, sea);
            double before = v.Flood.Rooms[0].Water;
            v = Again(Box(n, open, hole), Vector3.Up, sea, v);
            Want(v.Flood?.Rooms.Length == 2);
            var wet = v.Flood.Rooms.OrderByDescending(r => r.Water).ToArray();
            Want(Math.Abs(wet[0].Water - before) < 3 && wet[1].Water < 0.5);
            Want(Math.Abs(wet[0].Openings.Where(o => o.To == wet[1].Number).Sum(o => o.Area) - Block * Block) < 0.1 && wet[1].Openings.All(o => o.To == wet[0].Number));
            say("flooding: two rooms with a door" + which, wrong, 0, "wrong");
            // What leaves one is in the other: with the sea just under the hole, nothing comes in
            double all = v.Flood.Rooms.Sum(r => r.Water), drift = 0;
            for (int i = 0; i < 1200; i++)
            {
                v.Flood.Run(Tick, 1.2f);
                drift = Math.Max(drift, v.Flood.Rooms.Sum(r => r.Water) - all);
            }
            say("flooding: water made between two rooms", drift, 0.01, "m3");
            say("flooding: their levels in the end", Math.Abs(v.Flood.Rooms[0].Level - v.Flood.Rooms[1].Level), 0.02, "m");
            // The sea again, and read as the game reads: at last all of it is the sea
            int readings = 0;
            for (; readings < 400 && v?.Flood != null; readings++)
            {
                for (int k = 0; k < 30; k++) v.Flood.Run(Tick, sea);
                v = Again(Box(n, open, hole), Vector3.Up, sea, v);
            }
            say($"flooding: both are the sea after {readings / 2f:0} s", v == null && readings < 120 ? 0 : 1, 0, "wrong");
        }

        /// <summary>An open hold of 6 x 1 x 3 blocks of 0.5 m whose rail goes under: it fills over the rail, and drains when the rail is up again.</summary>
        static void Boat(Action<string, double, double, string> say)
        {
            const float block = 0.5f;
            bool Steel(Vector3I p) => p.X >= -1 && p.Z >= -1 && p.X <= 12 && p.Z <= 4 && (p.Y == -1 || p.Y >= 0 && p.Y < 3 && (p.X == -1 || p.Z == -1 || p.X == 12 || p.Z == 4));
            var shape = DryShape.Read(new Vector3I(-1), new Vector3I(12, 4, 4), block, Steel, (p, q) => Steel(p) || Steel(q));
            int wrong = 0;
            string which = "";
            int asked = 0;
            void Want(bool right) { asked++; if (!right) { wrong++; which += " " + asked; } }
            // The rail is at 1.25 m
            var v = DryVolume.Build(shape, Vector3.Up, 0.6f);
            Want(v != null && v.IsDry(new Vector3(3, 0.5f, 1)));
            // Read with the sea 0.3 m lower than it stands (DryRooms.Margin)
            var under = Again(shape, Vector3.Up, 1.35f, v);
            Want(under?.Flood?.Rooms.Length == 1 && !under.Flood.Rooms[0].Shut);
            if (under?.Flood == null) { say("flooding: an open boat", wrong + 1, 0, "wrong"); return; }
            var hold = under.Flood.Rooms[0];
            Want(!hold.Dim && hold.Sky > 0.99f);
            Want(hold.Openings.All(o => o.Height > 1.1f));
            double t = 0;
            for (; t < 60 && !hold.Done; t += Tick) under.Flood.Run(Tick, 1.65f);
            Want(t > 0.5 && t < 20);
            under = Again(shape, Vector3.Up, 1.35f, under);
            Want(under == null);
            // Lifted out again: full, and draining
            under = Again(shape, Vector3.Up, 0.6f, under);
            Want(under?.Flood?.Rooms.Length == 1 && under.Flood.Rooms[0].Shut);
            say($"flooding: an open boat fills over its rail in {t:0.0} s, and drains" + which, wrong, 0, "wrong");
        }

        /// <summary>A half-full box in a grid that lies askew: metres of dry way along rays, here and on the GPU, against small steps.</summary>
        static void Levels(Gpu gpu, Action<string, double, double, string> say)
        {
            var n = new Vector3I(7, 3, 3);
            var tight = DryVolume.Build(Box(n, p => p.X == 3), Vector3.Up, 6.5f);
            var up = Vector3.Normalize(new Vector3(0.12f, 1, -0.2f));
            var v = Again(Box(n, p => p.X == 3, new Vector3I(-1, 1, 1)), up, 6.5f, tight);
            for (int i = 0; i < 400; i++) v.Flood.Run(Tick, 6.5f);
            var surfaces = v.Flood.Show(up, out DryLevels levels);
            const int rays = 3000;
            var rnd = new Random(5);
            var turn = MatrixD.CreateFromYawPitchRoll(1, 0.3, 2);
            turn.Translation = new Vector3D(3, -2, 5);
            var ask = new Vector4[2 * rays];
            var want = new Vector2[rays];
            var inside = new bool[rays];
            double along = 0, first = 0;
            float R() => (float)rnd.NextDouble() - 0.5f;
            for (int i = 0; i < rays; i++)
            {
                Vector3 o = new Vector3(7.5f, 2.5f, 2.5f) + new Vector3(R() * 25, R() * 14, R() * 14), d = Vector3.Normalize(new Vector3(R(), R(), R()));
                float length = (float)rnd.NextDouble() * 25;
                want[i].X = v.Along(o, d, 0, length, levels, out want[i].Y);
                inside[i] = v.IsDry(o, levels);
                if (i < 400)
                {
                    double sum = 0, lead = 0;
                    bool leading = true;
                    const double step = 0.004;
                    for (double t = step / 2; t < length; t += step)
                    {
                        bool dry = v.IsDry(o + d * (float)t, levels);
                        leading &= dry;
                        if (dry) sum += step;
                        if (leading) lead += step;
                    }
                    along = Math.Max(along, Math.Abs(sum - want[i].X));
                    first = Math.Max(first, Math.Abs(lead - want[i].Y));
                }
                ask[2 * i] = new Vector4((Vector3)Vector3D.Transform((Vector3D)o, turn), length);
                ask[2 * i + 1] = new Vector4((Vector3)Vector3D.TransformNormal((Vector3D)d, turn), 0);
            }
            say("flooding: dry metres along a ray over a room's water", along, 0.05, "m");
            say("flooding: where such a ray meets the water", first, 0.05, "m");
            var got = DryCheck.OnGpu(gpu, v, levels, turn, ask);
            var off = new double[rays];
            int other = 0;
            for (int i = 0; i < rays; i++)
            {
                off[i] = Math.Max(Math.Abs(got[i].X - want[i].X), Math.Abs(got[i].Y - want[i].Y));
                if (got[i].Z > 0.5f != inside[i]) other++;
            }
            Array.Sort(off);
            say("flooding: the GPU's rays against these (99 %)", off[(int)(0.99 * rays)], 0.01, "m");
            say("flooding: points the GPU puts elsewhere", other, 2, "points");

            // The square that is drawn: level, over all of the room, facing up
            var s = surfaces.Single();
            ClientPlugin.Render.FloodLay.Lay(s, up, out Vector3 u, out Vector3 w);
            double miss = Math.Max(Math.Abs(Vector3.Dot(u, up)), Math.Abs(Vector3.Dot(w, up)));
            if (Vector3.Dot(Vector3.Cross(u, w), up) < 0) miss = 9;
            miss = Math.Max(miss, Math.Abs(Vector3.Dot(up, s.Middle) - levels.Of(s.Number)));
            for (int i = 0; i < 4000; i++)
            {
                var p = new Vector3(7.5f + R() * 20, 0, 2.5f + R() * 12);
                p.Y = (levels.Of(s.Number) - 0.02f - up.X * p.X - up.Z * p.Z) / up.Y;
                if (v.At(p) >> 4 != s.Number) continue;
                Vector3 from = p - s.Middle;
                miss = Math.Max(miss, Math.Max(Math.Abs(Vector3.Dot(from, u)) / u.LengthSquared(), Math.Abs(Vector3.Dot(from, w)) / w.LengthSquared()) - 1);
            }
            say("flooding: the drawn square lies level and covers the room", miss, 0.001, "");
        }
    }
}
