using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using VRageMath;

namespace FluidBox
{
    /// <summary>
    /// Part of the command "field": the plugin's watertight rooms (DryVolume.cs, DryRooms.hlsli) on made-up grids of random
    /// walls and windows, against the slowest and plainest way to do the same.
    /// </summary>
    static class DryCheck
    {
        public static void Run(Gpu gpu, Action<string, double, double, string> say)
        {
            Submarine(say);
            OpenBoat(say);
            FloodCheck.Run(gpu, say);
            double wrong = 0, along = 0, first = 0, onGpu = 0, points = 0;
            int rooms = 0;
            for (int seed = 1; seed <= 12; seed++)
            {
                var rnd = new Random(seed);
                var n = new Vector3I(rnd.Next(4, 11), rnd.Next(4, 9), rnd.Next(4, 11));
                var steel = new HashSet<Vector3I>();
                var pane = new Dictionary<Vector3I, Vector3I>();         // an open cell with one tight side
                var min = new Vector3I(rnd.Next(-9, 9), rnd.Next(-9, 9), rnd.Next(-9, 9));
                foreach (var p in Cells(min, n))
                {
                    double r = rnd.NextDouble();
                    if (r < 0.42) steel.Add(p);
                    else if (r < 0.6) pane[p] = Base6Directions.GetIntVector(rnd.Next(6));
                }
                bool Tight(Vector3I p, Vector3I q) => steel.Contains(p) || steel.Contains(q) || pane.TryGetValue(p, out var d) && p + d == q || pane.TryGetValue(q, out d) && q + d == p;
                var volume = DryVolume.Build(DryShape.Read(min, min + n - 1, 2.5f, steel.Contains, Tight));

                // The sea, one careful step at a time until nothing changes
                var sea = new HashSet<Vector3I> { min - 1 };
                for (int before = 0; before != sea.Count;)
                {
                    before = sea.Count;
                    foreach (var p in Cells(min - 1, n + 2))
                        if (!sea.Contains(p) && Base6Directions.IntDirections.Any(d => sea.Contains(p + d) && !Tight(p, p + d))) sea.Add(p);
                }
                bool any = Cells(min, n).Any(p => !sea.Contains(p) && !steel.Contains(p));
                if (volume == null) { if (any) wrong++; continue; }
                rooms++;
                foreach (var p in Cells(min - 1, n + 2))
                    if (!steel.Contains(p) && volume.IsDry(new Vector3(p) * 2.5f + new Vector3(0.6f, -0.7f, 0.4f)) == sea.Contains(p)) wrong++;

                // Rays from anywhere, through a grid that lies askew
                const int rays = 1500;
                var turn = MatrixD.CreateFromYawPitchRoll(rnd.NextDouble() * 6, rnd.NextDouble() * 6, rnd.NextDouble() * 6);
                turn.Translation = new Vector3D(rnd.Next(-9, 9), rnd.Next(-9, 9), rnd.Next(-9, 9));
                Vector3 centre = (new Vector3(min) + new Vector3(n - 1) / 2) * 2.5f;
                var ask = new Vector4[2 * rays];
                var want = new Vector2[rays];
                var inside = new bool[rays];
                for (int i = 0; i < rays; i++)
                {
                    Vector3 o = centre + new Vector3((float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f) * new Vector3(n + 3) * 2.5f;
                    Vector3 d = Vector3.Normalize(new Vector3((float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f));
                    float length = (float)rnd.NextDouble() * 30;
                    want[i].X = volume.Along(o, d, 0, length, default, out want[i].Y);
                    inside[i] = volume.IsDry(o);
                    if (i < 300)
                    {
                        double sum = 0, lead = 0;
                        bool leading = true;
                        const double step = 0.004;
                        for (double t = step / 2; t < length; t += step)
                        {
                            bool dry = volume.IsDry(o + d * (float)t);
                            leading &= dry;
                            if (dry) sum += step;
                            if (leading) lead += step;
                        }
                        along = Math.Max(along, Math.Abs(sum - want[i].X));
                        // A corner shaved by less than the step tells the two apart by a whole room: compare only clear ones
                        if (Math.Abs(lead - want[i].Y) < 0.05 || Clear(volume, o, d, (float)Math.Min(lead, want[i].Y))) first = Math.Max(first, Math.Abs(lead - want[i].Y));
                    }
                    ask[2 * i] = new Vector4((Vector3)Vector3D.Transform((Vector3D)o, turn), length);
                    ask[2 * i + 1] = new Vector4((Vector3)Vector3D.TransformNormal((Vector3D)d, turn), 0);
                }
                var got = OnGpu(gpu, volume, default, turn, ask);
                var off = new List<double>();
                int other = 0;
                for (int i = 0; i < rays; i++)
                {
                    off.Add(Math.Max(Math.Abs(got[i].X - want[i].X), Math.Abs(got[i].Y - want[i].Y)));
                    if (got[i].Z > 0.5f != inside[i]) other++;
                }
                off.Sort();
                onGpu = Math.Max(onGpu, off[(int)(0.99 * rays)]);
                points = Math.Max(points, other);
            }
            say($"rooms: cells on the wrong side ({rooms} random grids with rooms)", wrong, 0, "cells");
            say("rooms: dry metres along a ray", along, 0.05, "m");
            say("rooms: where a ray meets the first water", first, 0.05, "m");
            say("rooms: the GPU's rays against these (99 %)", onGpu, 0.01, "m");
            say("rooms: points the GPU puts elsewhere", points, 1, "points");
        }

        /// <summary>The shader's walk (DryRooms.hlsli) along rays, two rows each: start and length, direction. Dry metres, those before the first water, starts dry.</summary>
        public static Vector4[] OnGpu(Gpu gpu, DryVolume volume, DryLevels levels, MatrixD turn, Vector4[] ask)
        {
            int rays = ask.Length / 2;
            var raw = new byte[464];
            void Put(int at, params float[] v) => Buffer.BlockCopy(v, 0, raw, at, v.Length * 4);
            void PutInts(int at, params int[] v) => Buffer.BlockCopy(v, 0, raw, at, v.Length * 4);
            PutInts(0, 1, 0, volume.Flood != null ? 1 : 0, 0);
            Vector3 back = (Vector3)Vector3D.TransformNormal(-turn.Translation, MatrixD.Transpose(turn));
            Vector3 q0 = (back - volume.Origin) / volume.Cell;
            Vector3 x = (Vector3)turn.Right / volume.Cell, y = (Vector3)turn.Up / volume.Cell, z = (Vector3)turn.Backward / volume.Cell;
            Put(16, x.X, x.Y, x.Z, q0.X, y.X, y.Y, y.Z, q0.Y, z.X, z.Y, z.Z, q0.Z);
            PutInts(208, volume.Size.X, volume.Size.Y, volume.Size.Z, 0);
            Vector3 up = levels.Up * volume.Cell;
            Put(272, up.X, up.Y, up.Z, Vector3.Dot(levels.Up, volume.Origin));
            Put(336, levels.Low.X, levels.Low.Y, levels.Low.Z, levels.Low.W, levels.High.X, levels.High.Y, levels.High.Z, levels.High.W);
            var cb = gpu.ConstantsBytes(464);
            gpu.Ctx.UpdateSubresource(raw, cb);
            var cells = new uint[(volume.Data.Length + 3) / 4];
            Buffer.BlockCopy(volume.Data, 0, cells, 0, volume.Data.Length);
            var from = gpu.StructuredStride(16, 2 * rays, ask);
            var data = gpu.StructuredStride(4, cells.Length, cells);
            var to = gpu.StructuredStride(16, rays, null);
            gpu.Run(gpu.Compile("DryTest.hlsl", "DRY_TEST"), null, (rays + 63) / 64, new[] { from, data }, new[] { to }, cb);
            return to.Read<Vector4>();
        }

        /// <summary>No border within a hair of the ray's way there: rounding cannot decide which cell comes first.</summary>
        static bool Clear(DryVolume v, Vector3 o, Vector3 d, float t)
        {
            bool dry = v.IsDry(o + d * (t + 0.02f));
            Vector3 a = Vector3.CalculatePerpendicularVector(d), b = Vector3.Cross(a, d);
            foreach (var s in new[] { a, b, -a, -b })
                if (v.IsDry(o + d * (t + 0.02f) + s * 0.02f) != dry) return false;
            return true;
        }

        /// <summary>A room of steel with a pane in one wall, by hand: where exactly the water begins.</summary>
        static void Submarine(Action<string, double, double, string> say)
        {
            // 5 x 5 x 5 blocks, hollow; at x = 4 a window of one block with its glass on the outer side, then on the inner one
            double worst = 0;
            foreach (bool outer in new[] { true, false })
            {
                var window = new Vector3I(4, 2, 2);
                bool Steel(Vector3I p) => p != window && p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < 5 && p.Y < 5 && p.Z < 5 && (p.X % 4 == 0 || p.Y % 4 == 0 || p.Z % 4 == 0);
                var glass = outer ? new Vector3I(5, 2, 2) : new Vector3I(3, 2, 2);
                bool Tight(Vector3I p, Vector3I q) => Steel(p) || Steel(q) || p == window && q == glass || q == window && p == glass;
                var v = DryVolume.Build(DryShape.Read(Vector3I.Zero, new Vector3I(4), 2.5f, Steel, Tight));
                v.Along(new Vector3(5, 5, 5), Vector3.Right, 0, 100, default, out float lead);
                worst = Math.Max(worst, Math.Abs(lead - (outer ? 6.25 : 3.75)));
                // Through steel the border is a cell deep in the wall
                v.Along(new Vector3(5, 5, 5), Vector3.Up, 0, 100, default, out lead);
                worst = Math.Max(worst, Math.Abs(lead - 4.375));
            }
            // A hole lets the sea in
            bool Holed(Vector3I p) => p != new Vector3I(0, 2, 2) && p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < 5 && p.Y < 5 && p.Z < 5 && (p.X % 4 == 0 || p.Y % 4 == 0 || p.Z % 4 == 0);
            if (DryVolume.Build(DryShape.Read(Vector3I.Zero, new Vector3I(4), 2.5f, Holed, (p, q) => Holed(p) || Holed(q))) != null) worst = 99;
            say("rooms: the water starts at the glass", worst, 0.01, "m");
        }

        /// <summary>
        /// A boat without a lid, 12 x 4 blocks of 0.5 m: a floor of steel, and sides of thin plates that are not airtight, one
        /// block and a half high. Where the sea stands in it, by hand.
        /// </summary>
        static void OpenBoat(Action<string, double, double, string> say)
        {
            const float block = 0.5f;
            var n = new Vector3I(12, 3, 4);
            bool Floor(Vector3I p) => p.Y == 0 && p.X >= 0 && p.Z >= 0 && p.X < n.X && p.Z < n.Z;
            DryShape Boat(bool hole, bool box)
            {
                ulong Plates(Vector3I p)
                {
                    if (hole && p.X == 5 && p.Y == 1 && p.Z == 0 || p.Y < 1 || p.Y > 2 || p.X < 0 || p.Z < 0 || p.X >= n.X || p.Z >= n.Z) return 0;
                    ulong cells = 0;
                    Vector3 lo = Vector3.Zero, hi = new Vector3(4, p.Y == 2 ? 1.9f : 4, 4);       // cells
                    var stamp = new ulong[1];
                    void Plate(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { DryShape.Stamp(stamp, Vector3I.One, a, b, c); DryShape.Stamp(stamp, Vector3I.One, a, c, d); }
                    if (p.X == 0) Plate(new Vector3(0.1f, lo.Y, 0), new Vector3(0.1f, hi.Y, 0), new Vector3(0.1f, hi.Y, 4), new Vector3(0.1f, lo.Y, 4));
                    if (p.X == n.X - 1) Plate(new Vector3(3.9f, lo.Y, 0), new Vector3(3.9f, hi.Y, 0), new Vector3(3.9f, hi.Y, 4), new Vector3(3.9f, lo.Y, 4));
                    if (p.Z == 0) Plate(new Vector3(0, lo.Y, 0.1f), new Vector3(0, hi.Y, 0.1f), new Vector3(4, hi.Y, 0.1f), new Vector3(4, lo.Y, 0.1f));
                    if (p.Z == n.Z - 1) Plate(new Vector3(0, lo.Y, 3.9f), new Vector3(0, hi.Y, 3.9f), new Vector3(4, hi.Y, 3.9f), new Vector3(4, lo.Y, 3.9f));
                    cells |= stamp[0];
                    // A machine on the floor, hollow
                    if (box && p.Y == 1 && p.X == 6 && p.Z == 2)
                        for (int i = 0; i < 64; i++)
                            if (i % 4 % 3 == 0 || i / 4 % 4 % 3 == 0 || i / 16 % 3 == 0) cells |= 1ul << i;
                    return cells;
                }
                return DryShape.Read(Vector3I.Zero, n - 1, block, Floor, (p, q) => Floor(p) || Floor(q), Plates, p => Floor(p) || Plates(p) != 0 ? 1 + p.X + 100 * p.Y + 10000 * p.Z : 0);
            }
            // The floor's top is at 0.25 m, the rail at 1 m
            Vector3 hold = new Vector3(2.75f, 0.4f, 0.75f), beside = new Vector3(2.75f, 0.4f, -0.4f), under = new Vector3(2.75f, -0.4f, 0.75f);
            int wrong = 0;
            void Want(bool right) { if (!right) wrong++; }
            var v = DryVolume.Build(Boat(false, true), Vector3.Up, 0.6f);
            Want(v != null && v.IsDry(hold) && v.IsDry(new Vector3(2.75f, 0.9f, 0.75f)) && !v.IsDry(new Vector3(2.75f, 1.2f, 0.75f)) && !v.IsDry(beside) && !v.IsDry(under));
            Want(v != null && !v.IsDry(new Vector3(3, 0.5f, 1)));                        // inside the machine
            Want(DryVolume.Build(Boat(false, false), Vector3.Up, 1.1f) == null);          // its rail is under
            Want(DryVolume.Build(Boat(true, false), Vector3.Up, 0.6f) == null);           // a hole under the sea
            Want(DryVolume.Build(Boat(false, false)) == null);                            // no airtight room
            Want(DryVolume.Build(Boat(false, false), Vector3.Down, 0.6f) == null);        // keel up
            // Down by the head by 6 degrees: the bow's rail at 0.42 m, the stern's at 1.0; the same sea floods it, a lower one does not
            var tilt = Vector3.Normalize(new Vector3(-0.105f, 1, 0));
            Want(DryVolume.Build(Boat(false, false), tilt, 0.6f) == null);
            v = DryVolume.Build(Boat(false, false), tilt, 0.2f);
            Want(v != null && v.IsDry(new Vector3(5, 0.35f, 0.75f)) && !v.IsDry(new Vector3(0.5f, 0.9f, 0.75f)));
            say("rooms: an open boat, level, down by the head, holed, sunk, keel up", wrong, 0, "wrong");
        }

        static IEnumerable<Vector3I> Cells(Vector3I min, Vector3I n)
        {
            for (int z = 0; z < n.Z; z++)
            for (int y = 0; y < n.Y; y++)
            for (int x = 0; x < n.X; x++)
                yield return min + new Vector3I(x, y, z);
        }
    }
}
