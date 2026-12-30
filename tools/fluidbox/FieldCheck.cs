using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;

namespace FluidBox
{
    /// <summary>A hull volume and the swell map as the kernels read them (t8, t9, s2): what HullFluid.cs binds in the game.</summary>
    public sealed class FieldOnGpu
    {
        public readonly HullField Field;
        public readonly ShaderResourceView Srv;
        public readonly SamplerState Linear;
        public readonly GpuBuffer Swell;

        public FieldOnGpu(Gpu gpu, HullField field, int columns)
        {
            Field = field;
            var h = System.Runtime.InteropServices.GCHandle.Alloc(field.Distance, System.Runtime.InteropServices.GCHandleType.Pinned);
            var texture = new Texture3D(gpu.Device, new Texture3DDescription
            {
                Width = field.Size.X, Height = field.Size.Y, Depth = field.Size.Z, MipLevels = 1, Format = Format.R16_SNorm,
                Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
            }, new[] { new SharpDX.DataBox(h.AddrOfPinnedObject(), field.Size.X * 2, field.Size.X * field.Size.Y * 2) });
            h.Free();
            Srv = new ShaderResourceView(gpu.Device, texture);
            Linear = new SamplerState(gpu.Device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp, MaximumLod = float.MaxValue,
            });
            Swell = gpu.StructuredStride(16, columns, null);
            Swell.Clear();
        }
    }

    /// <summary>
    /// Command "field": the code that puts a real ship into the simulation (the plugin's HullField.cs, HullBox.cs and
    /// HullField.hlsli), checked against plain arithmetic. No water is simulated.
    /// </summary>
    static class FieldCheck
    {
        static int faults;

        static void Say(string what, double worst, double allowed, string unit = "m")
        {
            bool ok = worst <= allowed;
            if (!ok) faults++;
            Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}: {worst:0.0000} {unit}, {allowed} allowed");
        }

        public static int Run(Gpu gpu)
        {
            faults = 0;
            Shapes();
            Pace();
            Boxes();
            LightCheck.Run(Say);
            PlungeCheck.Run(Say);
            FallCheck.Run(Say);
            SplashCheck.Run(Say);
            foreach (bool large in new[] { false, true }) RingCheck.Run(gpu, SinkScene.Field(null, large), large, Say);
            for (int seed = 1; seed <= 4; seed++) Placement(gpu, seed);
            Placement(gpu, 5, true);
            DryCheck.Run(gpu, Say);
            SeaScene.Check(gpu, Say);
            MirrorScene.Check(gpu, Say);
            Console.WriteLine(faults == 0 ? "field: ok" : $"field: {faults} faults");
            return faults == 0 ? 0 : 1;
        }

        /// <summary>HullFluid.Update's bookkeeping at some frame rates: the water's time must be the game's.</summary>
        static void Pace()
        {
            var rnd = new Random(1);
            foreach (double dx in new[] { 0.5, 0.375 })            // High, Ultra
            foreach (double top in new[] { 3.0, 8.65, 14 })
            foreach (double fps in new[] { 120.0, 60, 41.7, 30.9, 25, 20 })
            {
                var time = new HullBox.StepTime();
                time.SetSpeed(top, dx);
                time.Reset();
                int steps = 0;
                double halves = 0, game = 0, water = 0;
                bool second = false;
                for (int frame = 0; frame < 60 * fps; frame++)
                {
                    double seconds = (0.8 + 0.4 * rnd.NextDouble()) / fps;
                    time.SetSpeed(top * (1 + 0.3 * Math.Sin(frame / fps)), dx);     // speeds up and slows down
                    time.Add(seconds);
                    bool count = frame > 10 * fps;
                    if (count) game += seconds;
                    halves = Math.Min(halves + seconds * 2 / time.Usual, 2);
                    for (; halves >= 1; halves--, second = !second)
                    {
                        if (second) continue;
                        time.Next();
                        if (count) { water += time.Now; steps++; }
                    }
                }
                Say($"the water's time against the game's at {fps} fps, {top} m/s, cells of {dx} m, {steps / game:0} steps a second", Math.Abs(water / game - 1), 0.02, "");
            }
        }

        /// <summary>The box of a ship that brakes (HullBox.RunOn) and the one of Ultra.</summary>
        static void Boxes()
        {
            var box = new HullBox();
            bool fits = box.LayOut(20, 7.5f, 1.5f, true);
            Say($"Ultra's box: {box.Nx} x {box.Ny} x {box.Nz} cells of {box.Dx} m", fits && box.Dx == 0.375f && box.Nx * box.Ny * box.Nz <= 330000 ? 0 : 1, 0, "wrong");
            box.LayOut(20, 7.5f, 1.5f);
            Say($"High's box: {box.Nx} x {box.Ny} x {box.Nz} cells of {box.Dx} m", box.Dx == 0.5f && box.Nx * box.Ny * box.Nz <= 140000 ? 0 : 1, 0, "wrong");
            box.LayOut(90, 20, 6, true);
            Say($"Ultra with a ship too large for it: cells of {box.Dx} m", box.Dx > 0.375f ? 0 : 1, 0, "wrong");

            const float furthest = 26;
            var ends = new List<double>();
            foreach (float fps in new[] { 20f, 40, 120 })
            {
                // From 25 m/s by 30 m/s2 to a stop, 6 s there, then off again at 8 m/s
                var run = new HullBox.RunOn();
                float ship = 25, dt = 1 / fps, was = 0, over = 25;
                double jump = 0, out_ = 0, back = 0;
                for (float t = 0; t < 20; t += dt)
                {
                    ship = t < 1 ? 25 : t < 8 ? Math.Max(0, ship - 30 * dt) : Math.Min(8, ship + 2 * dt);
                    run.Next(ship, dt, furthest);
                    out_ = Math.Max(out_, Math.Max(-run.Metres, run.Metres - furthest));
                    // Over the water the box may slow down as the water ahead of it does, not stop dead
                    float now = ship + (run.Metres - was) / dt;
                    if (t > 1 && t < 8) { jump = Math.Max(jump, over - now - 15 * dt); back = Math.Max(back, -now); }
                    over = now; was = run.Metres;
                    if (t < 8) { if (t + dt >= 8) ends.Add(run.Metres); }
                }
                Say($"a ship that brakes at {fps} fps: its box beyond its reach", out_, 0.001, "m");
                Say($"a ship that brakes at {fps} fps: its box goes back over its foam", back, 0.6, "m/s");
                Say($"a ship that brakes at {fps} fps: where its box is once it has sailed on", run.Metres, 0.1, "m");
                Say($"a ship that brakes at {fps} fps: its box stops dead", jump, 2, "m/s");
            }
            Say($"its box runs {ends[0]:0.0}, {ends[1]:0.0} and {ends[2]:0.0} m ahead at 20, 40 and 120 fps", ends.Max() - ends.Min(), 1.5, "m");
            var gentle = new HullBox.RunOn();
            double most = 0;
            for (float v = 10; v > 0; v -= 3 / 60f) { gentle.Next(v, 1 / 60f, furthest); most = Math.Max(most, gentle.Metres); }
            Say("a ship that slows down gently: how far its box leaves it", most, 0.01, "m");
        }

        static void Shapes()
        {
            var rnd = new Random(1);
            var boat = TestBoat.Field();
            // The prototype's boat is the same one, made of exact boxes and a wedge
            var exact = Hull.Blocky("boat", 20, 7.5f, 1.5f, true);
            double faces = 0, slope = 0, wrongSide = 0;
            for (int i = 0; i < 200000; i++)
            {
                var p = new Vector3(rnd.Next(-1300, 1300) / 100f, rnd.Next(-400, 600) / 100f, rnd.Next(-600, 600) / 100f);
                float want = exact.Sdf(p.X, p.Y, p.Z), have = boat.At(p + new Vector3(8.75f, 0.25f, 2.5f));
                if (Math.Abs(want) > 0.3f && want < 0 != have < 0) wrongSide = Math.Max(wrongSide, Math.Abs(want));
                if (Math.Abs(want) > 0.05f) continue;
                // Away from the edges, which cells of 0.625 m round off
                bool inside = Math.Abs(p.Z) < 3 && p.Y > -0.9f && p.Y < 2.9f && p.X > -9;
                if (inside && p.X < 6.5f && Math.Abs(p.Z) > 3.4f) faces = Math.Max(faces, Math.Abs(have - want));
                if (Math.Abs(p.Z) < 3 && p.X > 8.1f && p.X < 9.4f && p.Y < 0.4f) slope = Math.Max(slope, Math.Abs(have - want));
            }
            foreach (var y in new[] { 0f, 1f, 2f })
                foreach (var side in new[] { -3.75f, 3.75f })
                    faces = Math.Max(faces, Math.Abs(boat.At(new Vector3(0, y, side) + new Vector3(8.75f, 0.25f, 2.5f))));
            Say("the test boat's flat sides", faces, 0.01);
            Say("its sloped bow", slope, 0.06);
            Say("deepest point on the wrong side of its surface", wrongSide, 0.3);
            Say("its bounds", (boat.Max - boat.Min - new Vector3(20, 5, 7.5f)).AbsMax(), 0.01);

            // An open boat (walls and a floor) is dry inside, layer by layer; with a gap in the side it is not
            var full = new byte[64];
            for (int i = 0; i < 64; i++) full[i] = 16;
            foreach (bool gap in new[] { false, true })
            {
                var blocks = new List<HullField.Block>();
                for (int x = 0; x < 6; x++) for (int y = 0; y < 3; y++) for (int z = 0; z < 4; z++)
                    if ((y == 0 || x == 0 || x == 5 || z == 0 || z == 3) && !(gap && y > 0 && x == 2 && z == 0))
                        blocks.Add(new HullField.Block { Min = new Vector3I(x, y, z), Max = new Vector3I(x, y, z), Coverage = full });
                var open = new HullField(blocks, 2.5f, 4, 1);
                float middle = open.At(new Vector3(6.25f, 2.5f, 3.75f));
                Say(gap ? "with a gap in its side the sea comes in" : "an open boat is dry inside", gap ? Math.Max(0, 0.5 - middle) : Math.Max(0, middle + 0.5), 0);
            }

            // A small lamp's box and a very big ship
            var lamp = new HullField(new List<HullField.Block> { new HullField.Block { Min = Vector3I.Zero, Max = Vector3I.Zero, Lo = new Vector3(-1.25f), Hi = new Vector3(0, 1.25f, 1.25f) } }, 2.5f, 4, 1);
            Say("half a block", Math.Abs(lamp.At(Vector3.Zero)), 0.01);
            var big = new List<HullField.Block>();
            for (int x = 0; x < 120; x++) for (int y = 0; y < 24; y++) for (int z = 0; z < 24; z++)
                big.Add(new HullField.Block { Min = new Vector3I(x, y, z), Max = new Vector3I(x, y, z), Coverage = full });
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var ship = new HullField(big, 2.5f, 4, 1);
            Console.WriteLine($"     a solid block of 300 x 60 x 60 m, {big.Count} blocks: {ship.Size.X} x {ship.Size.Y} x {ship.Size.Z} cells of {ship.Cell} m, {ship.Lines.Length / 2} lines, built in {watch.ElapsedMilliseconds} ms");
            Say("its side", Math.Abs(ship.At(new Vector3(100, 30, -1.25f))), 0.02);
        }

        /// <summary>A small catamaran, 12 x 5 m: the deck lies on two narrow hulls, with nothing but air and sea below it.</summary>
        static HullField ThinDeck(out BoundingBox[] solid)
        {
            var full = HullField.CoverageOf(new[] { new Vector3(-1, -1, -1), new Vector3(1, -1, -1), new Vector3(-1, 1, -1), new Vector3(1, 1, -1),
                new Vector3(-1, -1, 1), new Vector3(1, -1, 1), new Vector3(-1, 1, 1), new Vector3(1, 1, 1) }, 1);
            var blocks = new List<HullField.Block>();
            for (int x = 0; x < 24; x++)
            for (int z = 0; z < 10; z++)
            for (int y = 0; y < 4; y++)
            {
                var at = new Vector3I(x, y, z);
                if (y < 3 ? z == 0 || z == 9 : x < 12) blocks.Add(new HullField.Block { Min = at, Max = at, Coverage = full });
                else if (y == 3) blocks.Add(new HullField.Block { Min = at, Max = at, Lo = new Vector3(at) * 0.5f - new Vector3(0.25f, 0.03f, 0.25f), Hi = new Vector3(at) * 0.5f + new Vector3(0.25f, 0.03f, 0.25f) });
            }
            solid = new[] { new BoundingBox(new Vector3(-0.25f, 1.25f, -0.25f), new Vector3(5.75f, 1.75f, 4.75f)), new BoundingBox(new Vector3(5.75f, 1.47f, -0.25f), new Vector3(11.75f, 1.53f, 4.75f)),
                new BoundingBox(new Vector3(-0.25f), new Vector3(11.75f, 1.25f, 0.25f)), new BoundingBox(new Vector3(-0.25f, -0.25f, 4.25f), new Vector3(11.75f, 1.25f, 4.75f)) };
            return new HullField(blocks, 0.5f, 1, 1);
        }

        /// <summary>A rolling, pitching and turning boat on a swell: where the GPU has it, and that its velocity carries it there.</summary>
        /// <param name="thin">only the spray, over a boat whose deck is one small block thick, and panels ahead</param>
        static void Placement(Gpu gpu, int seed, bool thin = false)
        {
            var rnd = new Random(seed);
            Vector3D Any() => Vector3D.Normalize(new Vector3D(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5));
            var solid = new[] { new BoundingBox(new Vector3(-1.25f), new Vector3(18.75f, 3.75f, 6.25f)) };
            var field = thin ? ThinDeck(out solid) : TestBoat.Field();
            const double radius = 60000;
            const float speed = 0.1f, scale = 3;     // 2.5 times the usual speed, so that the swell's rise counts
            var centre = Any() * 1e6;
            var tide = Any();
            Vector3D up = Any();
            var water = new WaterSnapshot(1, centre, radius, 1.5f, speed, scale, 2, 0, tide, Vector3D.Zero, true, true, null, null, null, 1234.5, 0, 60, 1, 1);
            double Surface(Vector3D dir, double t)
            {
                WaveNoiseMirror.Split(dir, radius, t, scale, out var cell, out var frac);
                return radius + Vector3D.Dot(dir, tide) * 2 + 1.5 * WaveNoiseMirror.NoiseGrad(cell, frac).W;
            }

            // Listing and nose up by a few degrees, on any heading; 12 m/s, turning, rolling and heaving
            var level = MatrixD.CreateWorld(Vector3D.Zero, Vector3D.CalculatePerpendicularVector(up), up);
            var turnedBy = MatrixD.CreateRotationX(0.12) * MatrixD.CreateRotationZ(-0.08) * MatrixD.CreateFromAxisAngle(Vector3D.Up, rnd.NextDouble() * 6);
            MatrixD world0 = turnedBy * level;
            world0.Translation = centre + up * (Surface(up, water.WaveTimer) - 0.5);
            Vector3 v = (Vector3)(Vector3D.TransformNormal(new Vector3D(12, 1, 0.5), world0)), spin = (Vector3)(up * 0.35 + world0.Right * 0.2 + world0.Backward * 0.1);
            const double dt = 1.0 / 30;              // a step: the GPU's filter moves in 1/256 of a cell, 0.07 m/s here
            Vector3D axis = Vector3D.Normalize(spin);
            MatrixD world1 = world0;
            world1.Translation = Vector3D.Zero;
            world1 *= MatrixD.CreateFromAxisAngle(axis, spin.Length() * dt);
            world1.Translation = world0.Translation + (Vector3D)v * dt;
            double timer1 = water.WaveTimer + speed * 60 * dt;
            var ship = new HullState(1, 1, field, 0, world0, v, spin, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));

            var box = new HullBox();
            if (!box.LayOut(ship, water, world0, false, out _, out _, out _) || !box.Place(ship, water, world0)) { faults++; Console.WriteLine("FAIL no box"); return; }
            var on = new FieldOnGpu(gpu, field, box.Nx * box.Nz);
            var test = gpu.Compile("FieldTest.hlsl", "FIELD_TEST");
            gpu.FieldMode = true;
            var map = gpu.Compile("HullFluidCS.hlsl", "K_SWELL");
            gpu.FieldMode = false;
            var cb = gpu.ConstantsBytes(System.Runtime.InteropServices.Marshal.SizeOf(typeof(HullConstants)));

            const int n = 20000;
            var points = new Vector4[n];
            for (int i = 0; i < n; i++)
                points[i] = new Vector4((float)(0.1 + 0.8 * rnd.NextDouble()) * box.Nx * box.Dx, (float)(box.Rest - 3 + 6 * rnd.NextDouble()),
                    (float)(0.1 + 0.8 * rnd.NextDouble()) * box.Nz * box.Dx, 0);
            Vector4[] Ask(Vector4[] at)
            {
                gpu.Ctx.UpdateSubresource(ref box.H, cb);
                gpu.Field = null;
                gpu.Run(map, null, (box.Nx * box.Nz + 255) / 256, new GpuBuffer[0], new[] { on.Swell }, cb);
                gpu.Field = on;
                var from = gpu.StructuredStride(16, n, at);
                var to = gpu.StructuredStride(16, 2 * n, null);
                gpu.Run(test, null, (n + 63) / 64, new[] { from }, new[] { to }, cb);
                gpu.Field = null;
                return to.Read<Vector4>();
            }

            box.Step(ship, water, world0, water.WaveTimer);
            var a0 = Ask(points);
            double swell = 0, place = 0;
            for (int i = 0; i < n; i++)
            {
                Vector3D q = box.Corner + box.X * points[i].X + box.Y * box.Rest + box.Z * points[i].Z - centre;
                swell = Math.Max(swell, Math.Abs(Surface(Vector3D.Normalize(q), water.WaveTimer) - q.Length() - a0[2 * i].Y));
                Vector3D w = box.Corner + box.X * points[i].X + box.Y * (points[i].Y + a0[2 * i].Y) + box.Z * points[i].Z;
                float want = field.At((Vector3)Vector3D.TransformNormal(w - world0.Translation, MatrixD.Transpose(world0)));
                if (Math.Abs(want) < 1.5f) place = Math.Max(place, Math.Abs(want - a0[2 * i].X));
            }
            double highest = Enumerable.Range(0, n).Max(i => Math.Abs(a0[2 * i].Y));
            Say($"boat {seed}: the swell over the box (up to {highest:0.00} m high)", swell, 0.02);
            Say($"boat {seed}: where the GPU has the hull", place, 0.01);

            // A point that moves with the hull keeps its distance to it: right only if the velocity, the turning, the swell's
            // rise and slope and the box's move all have the right sign and size.
            box.Place(ship, water, world1);
            box.Step(ship, water, world1, timer1);
            var moved = new Vector4[n];
            var m = box.H.BoxMove;
            for (int i = 0; i < n; i++)
            {
                Vector4 u = a0[2 * i + 1];
                float x = (points[i].X + u.X * (float)dt) / box.Dx, y = points[i].Y + u.Y * (float)dt, z = (points[i].Z + u.Z * (float)dt) / box.Dx;
                moved[i] = new Vector4((m.X * x - m.Y * z + m.Z) * box.Dx, y, (m.Y * x + m.X * z + m.W) * box.Dx, 0);
            }
            var a1 = Ask(moved);
            var drift = new List<double>();
            for (int i = 0; i < n; i++)
                if (Math.Abs(a0[2 * i].X) < 1) drift.Add(Math.Abs(a1[2 * i].X - a0[2 * i].X) / dt);
            drift.Sort();
            if (thin)
            {
                SprayCheck.Run(gpu, box, on, centre, dir => Surface(dir, timer1), seed, solid, (what, much, most, unit) => Say(what, much, most, unit));
                return;
            }
            PatchCheck.Run(gpu, box, seed, (what, much, most, unit) => Say(what, much, most, unit));
            SprayCheck.Run(gpu, box, on, centre, dir => Surface(dir, timer1), seed, solid, (what, much, most, unit) => Say(what, much, most, unit));
            PatchCheck.Foam(gpu, ship, water, world0, seed, (what, much, most, unit) => Say(what, much, most, unit));
            PartsCheck.Run(box, seed, (what, much, most, unit) => Say(what, much, most, unit));
            Say($"boat {seed}: the hull's own velocity against its motion (95 % of {drift.Count} points)", drift[(int)(0.95 * drift.Count)], 0.15, "m/s");
        }
    }
}
