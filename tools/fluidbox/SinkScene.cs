using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using SharpDX.Mathematics.Interop;
using VRageMath;

namespace FluidBox
{
    /// <summary>
    /// D26: the sea around a ship that goes under, as the plugin runs it (HullFluid.cs, HullBox.LayOutSinking). The ship of the game's scene
    /// "sinking", 27.5 x 12.5 m, with a house and two crates on its deck. SurfaceScene draws it with the sea's own shaders:
    ///   FluidBox.exe surface --waterline 5 --plunge 1|2|3|4|5 [--late S] [--swell M] [--still 1] [--band M] [--hz N] [--tag T]
    /// plunge 1: by the bow, as in the game; 2: level, all of its deck at once; 3: the ship of "filmliner", 200 x 20 m, the way it went down in the game on 2026-12-29.
    /// 4 (D28): the first one falls into the sea, from --drop M (10) with its bow up by --tilt DEGREES (4), simulated from when the plugin would, or from --before S before it touches. 5: that ship of 200 m does.
    /// late: the box comes that much after the sea begins to close, as when a room still has it. swell: 0.3 m, in the game 1. still 1: the plain sea, as it was before. band: m of water with particles in it; hz: steps a second.
    /// </summary>
    sealed class SinkScene : BurstScene
    {
        /// <summary>The ship's middle, grid frame (m).</summary>
        public static readonly Vector3 Middle = new Vector3(12.5f, 5, 5);
        // s, its middle over the sea (m), the bow up (degrees)
        public static readonly double[,] Bow = { { 0, -2.7, -14 }, { 3, -3.5, -19 }, { 6, -4.5, -26 }, { 8, -5.6, -35 }, { 10, -7, -43 }, { 14, -12, -48 }, { 18, -19, -50 }, { 26, -34, -50 } };
        public static readonly double[,] Level = { { 0, -5.8, 0 }, { 1, -6.4, 0 }, { 2, -7.6, 0 }, { 26, -46, 0 } };
        // The film's seconds less 20
        public static readonly Vector3 LongMiddle = new Vector3(98.75f, 7.5f, 8.75f);
        public static readonly double[,] Long = { { 0, -4.03, -2 }, { 2, -4.16, -2 }, { 4, -4.4, -2.7 }, { 6, -4.86, -3.2 }, { 8, -5.71, -5 }, { 10, -7.14, -6.7 }, { 12, -9.02, -9 }, { 14, -11.16, -11 }, { 16, -13.23, -13.5 }, { 18, -15.52, -16 },
            { 20, -18.18, -18.5 }, { 22, -21.14, -21.5 }, { 24, -24.34, -24 }, { 26, -27.97, -27.5 }, { 28, -32.03, -30 }, { 30, -36.3, -33 }, { 32, -40.66, -36 }, { 34, -45.19, -38 }, { 36, -50.08, -39.5 }, { 38, -55.21, -41 },
            { 40, -60.15, -42.5 }, { 42, -64.97, -44 }, { 44, -69.87, -45 }, { 46, -74.7, -46 }, { 50, -84.78, -46 }, { 58, -104.67, -46 } };
        /// <summary>D28: one that falls into the sea from so high (m, its underside), the bow up by so much (degrees): it touches at 1 s, dips under and comes up to float.</summary>
        public static double[,] Fall(double drop, double tilt, bool large = false)
        {
            const double g = 9.81, dt = 1 / 600.0;
            double half = large ? 8.75 : 6.25, draft = large ? 6 : 4.25;
            double t = 1 - Math.Sqrt(2 * drop / g), height = drop + half + (large ? 100 : 13.75) * Math.Abs(Math.Sin(tilt * Math.PI / 180)), v = 0, pitch = tilt, turning = 0;
            var points = new List<(double t, double h, double p)>();
            for (int n = 0; t < 14; n++, t += dt)
            {
                if (n % 24 == 0) points.Add((t, height, pitch));
                double wet = MathHelper.Clamp(half - height, 0, 2 * half), touched = Math.Min(wet, 1);
                v += dt * (-g + g * wet / draft - 0.09 * touched * v * Math.Abs(v) - 0.5 * touched * v);
                turning += dt * touched * (-6 * pitch - 2.5 * turning);
                height += dt * v; pitch += dt * turning;
            }
            var path = new double[points.Count, 3];
            for (int i = 0; i < points.Count; i++) { path[i, 0] = points[i].t; path[i, 1] = points[i].h; path[i, 2] = points[i].p; }
            return path;
        }
        readonly double[,] path;
        readonly bool falls, large;
        /// <summary>The middle of this one.</summary>
        public readonly Vector3 Its;

        /// <summary>How it lies then: its middle over the sea (m), the bow up (rad).</summary>
        public (double height, double pitch) At(double t) => At(path, t);
        public static (double height, double pitch) At(double[,] path, double t)
        {
            int n = path.GetLength(0), i = 1;
            while (i < n - 1 && t > path[i, 0]) i++;
            // Smooth through the points (Catmull and Rom)
            double u = MathHelper.Clamp((t - path[i - 1, 0]) / (path[i, 0] - path[i - 1, 0]), 0, 1);
            double Through(int k)
            {
                double Rise(int j) => j <= 0 || j >= n - 1 ? 0 : (path[j + 1, k] - path[j - 1, k]) / (path[j + 1, 0] - path[j - 1, 0]);
                double a = path[i - 1, k], b = path[i, k], w = path[i, 0] - path[i - 1, 0], p = Rise(i - 1) * w, q = i == n - 1 ? b - a : Rise(i) * w;
                return a + u * (p + u * (3 * (b - a) - 2 * p - q + u * (2 * (a - b) + p + q)));
            }
            return (Through(1), Through(2) * Math.PI / 180);
        }

        /// <summary>The same for the middle of all of it, with what stands on its deck (PlungeCheck).</summary>
        public static Func<double, (double, double, double)> Way(HullField field, double[,] path)
        {
            double up = (field.Min.Y + field.Max.Y) / 2 - (path == Long ? LongMiddle : Middle).Y;
            return t => { var (h, p) = At(path, t); return (h + up * Math.Cos(p), p, 0); };
        }

        static MatrixD Pose(double[,] path, double t, in MatrixD world, bool large)
        {
            var (height, pitch) = At(path, t);
            Vector3 its = large || path == Long ? LongMiddle : Middle;
            return MatrixD.CreateTranslation(-(Vector3D)its) * MatrixD.CreateRotationZ(pitch) * MatrixD.CreateTranslation(new Vector3D(its.X, Sea + height, its.Z)) * world;
        }

        readonly HullField field;
        readonly bool still;
        readonly Dictionary<Moment, float> shows = new Dictionary<Moment, float>();
        double starts;
        readonly float waves;
        /// <summary>The swell goes on, at the speed Calm says.</summary>
        public static double Timer(double t) => 1234.5 + 0.04 * 60 * t;
        public override bool Gone => true;

        HullState Ship(double t, in MatrixD world, float seconds) => Ship(field, path, t, world, seconds, large);
        /// <summary>As the game hands it over: the speed is that of the grid's zero, which lies at her stern.</summary>
        public static HullState Ship(HullField field, double[,] path, double t, in MatrixD world, float seconds, bool large = false)
        {
            var now = Pose(path, t, world, large); var before = Pose(path, t - seconds, world, large);
            var spin = Vector3D.TransformNormal(new Vector3D(0, 0, At(path, t).pitch - At(path, t - seconds).pitch) / seconds, world);
            return new HullState(1, 1, field, 0, now, (Vector3)((now.Translation - before.Translation) / seconds), (Vector3)spin, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
        }

        public SinkScene(Gpu gpu, Dictionary<string, string> o, float[] times)
        {
            float which = Program.F(o, "plunge", 1);
            falls = which >= 4;
            large = which == 3 || which == 5;
            path = falls ? Fall(Program.F(o, "drop", 10), Program.F(o, "tilt", large ? 1 : 4), large) : which > 2 ? Long : which > 1 ? Level : Bow;
            Its = large ? LongMiddle : Middle;
            still = Program.F(o, "still", 0) > 0;
            Fine = Program.F(o, "fine", 0) > 0;
            field = Field(Solids, large);
            waves = Program.F(o, "swell", 0.3f);
            foreach (float at in times) Moments.Add(new Moment { Time = at });
            if (still) return;
            Run(gpu, o, times);
        }

        public static HullField Field(List<BoundingBox> solids = null, bool large = false)
        {
            var blocks = new List<HullField.Block>();
            void Steel(int x0, int x1, int y0, int y1, int z0, int z1)
            {
                for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                    blocks.Add(new HullField.Block { Min = new Vector3I(x, y, z), Max = new Vector3I(x, y, z), Coverage = Enumerable.Repeat((byte)16, 64).ToArray() });
                solids?.Add(new BoundingBox((new Vector3(x0, y0, z0) - 0.5f) * 2.5f, (new Vector3(x1, y1, z1) + 0.5f) * 2.5f));
            }
            if (large)
            {
                // LINER (tests/wms/game.py)
                Steel(0, 71, 0, 6, 0, 7);
                for (int s = 1; s < 4; s++) Steel(69 + 3 * s, Math.Min(71 + 3 * s, 79), 0, 6, s, 7 - s);
                Steel(14, 25, 7, 8, 2, 5);
                Steel(18, 23, 9, 10, 2, 5);
                Steel(60, 63, 7, 7, 2, 5);
                return new HullField(blocks, 2.5f, 4, 1);
            }
            Steel(0, 10, 0, 4, 0, 4);
            Steel(1, 2, 5, 6, 1, 3);
            Steel(6, 6, 5, 5, 1, 1);
            Steel(8, 8, 5, 5, 3, 3);
            return new HullField(blocks, 2.5f, 4, 1);
        }

        void Run(Gpu gpu, Dictionary<string, string> o, float[] times)
        {
            const double radius = 60000;
            float step = 1 / Program.F(o, "hz", falls ? 60 : 25);
            var world = MatrixD.Identity;
            world.Translation = new Vector3D(0, radius - Sea, 0);
            var water = Calm(radius, waves);
            var box = new HullBox();
            // When the plugin would, and how much of it shows then (Plunge)
            var strength = new float[(int)(times.Max() * 60) + 60];
            if (falls)
            {
                starts = o.ContainsKey("before") ? 1 - Program.F(o, "before", 0) : FallCheck.Follow(FallCheck.Way(path, 0, large), 3).from;
                if (starts < 0) throw new Exception("it does not fall");
                for (int i = 0; i < strength.Length; i++) strength[i] = 1;
            }
            else starts = PlungeCheck.Follow(field, Way(field, path), times.Max() + 0.5, (t, plunge) => strength[(int)Math.Round(t * 60)] = plunge.Strength).from;
            if (starts < 0) throw new Exception("it does not go under");
            double closes = starts;
            starts += Program.F(o, "late", 0);
            var ship = Ship(starts, world, step);
            if (!box.LayOutSinking(ship, water, ship.World, Fine, null, falls)) throw new Exception("too large a ship");
            float band = Program.F(o, "band", 2.5f);
            var s = new FluidSettings
            {
                // HullFluid.Allocate, around a ship
                Nx = box.Nx, Ny = box.Ny, Nz = box.Nz, Dx = box.Dx, Dt = step, Iterations = 8, Omega = 1.7f, ParticleBytes = 48, BandCells = Math.Max(4, (int)Math.Round(band / box.Dx)), OpenSortEvery = 4, Apron = 1,
                HullRoof = true, SurfaceLevel = true, Boundary = 3, RestLevel = box.Rest, SpongeCells = HullBox.Strip(box.Dx), SpongeRate = 4, White = true,
            };
            float share = Math.Min((float)Math.Pow(s.Dx / 0.5, 3), 1);
            s.KTa = 10 * share; s.KWc = 20 * share; s.KDet = 10 * share;
            var hull = new Hull { Name = "ship", Riding = true, Placed = true };
            hull.Use(box, field);
            gpu.FieldMode = true;
            const string f = "HullFluidCS.hlsl";
            if (o.TryGetValue("kernels", out string older)) gpu.Kernels = older;
            var pf = ("PFMT", "48");
            ComputeShader fill = gpu.Compile(f, "K_FILL", pf), swell = gpu.Compile(f, "K_SWELL"), foamSplat = gpu.Compile(f, "K_FOAMSPLAT"), foam = gpu.Compile(f, "K_FOAM"),
                top = gpu.Compile(f, "K_TOP"), patchSplat = gpu.Compile(f, "K_PSPLAT", pf), height = gpu.Compile(f, "K_PATCH"), even = gpu.Compile(f, "K_PSMOOTH"),
                fillIn = gpu.Compile(f, "K_PSMOOTH", ("FILL", "1")), steep = older != null ? null : gpu.Compile(f, "K_PSMOOTH", ("STEEP", "1")), slope = gpu.Compile(f, "K_PSLOPE"), patchBlend = gpu.Compile(f, "K_PBLEND"),
                ring = falls && older == null ? gpu.Compile(f, "K_RING") : null;
            var its = new FieldOnGpu(gpu, field, s.Nx * s.Nz);
            gpu.Field = its;
            int pool = (int)(s.Nx * s.Nz * s.BandCells * 8 * 1.3f);
            var fluid = new Fluid(gpu, s, new Particle[pool], hull);
            gpu.FieldMode = false;
            var ctx = gpu.Ctx;
            var foamSum = gpu.Structured<int>(2 * HullBox.FoamN * HullBox.FoamN);
            var foams = Enumerable.Range(0, 2).Select(i => Foam(gpu)).ToArray();
            // The one that is drawn also keeps the wave that leaves the box, as in HullFluid.Allocate
            (Texture2D texture, ShaderResourceView srv, UnorderedAccessView uav) Drawn() => Map(gpu, Math.Max(2 * s.Nx, HullBox.RingColumns), 2 * s.Nz + HullBox.RingRows, SharpDX.DXGI.Format.R16G16B16A16_Float);
            var patches = Enumerable.Range(0, 5).Select(i => i == 4 ? Drawn() : Patch(gpu, s)).ToArray();
            bool rings = ring != null && Program.F(o, "rings", 1) > 0;
            int foamNow = 0, patchNow = 2;
            GpuBuffer patchTop = gpu.Structured<int>(s.Nx * s.Nz), patchHigh = gpu.Structured<int>(8 * s.Nx * s.Nz);
            void Dispatch(ComputeShader cs, UnorderedAccessView to, ShaderResourceView t0, ShaderResourceView t1, int x, int y)
            {
                var c = ctx.ComputeShader;
                c.Set(cs);
                c.SetConstantBuffer(0, fluid.SimCb); c.SetConstantBuffer(1, fluid.HullCb);
                c.SetShaderResource(0, t0); c.SetShaderResource(1, t1);
                c.SetShaderResource(8, its.Swell.Srv); c.SetShaderResource(9, its.Srv); c.SetSampler(2, its.Linear);
                c.SetUnorderedAccessView(0, to);
                ctx.Dispatch(x, y, 1);
                c.SetUnorderedAccessView(0, null);
                c.SetShaderResource(0, null); c.SetShaderResource(1, null); c.SetShaderResource(2, null);
            }
            void Flat(ComputeShader cs, UnorderedAccessView to, ShaderResourceView t0, ShaderResourceView t1 = null) => Dispatch(cs, to, t0, t1, (2 * s.Nx + 7) / 8, (2 * s.Nz + 7) / 8);

            box.PlaceSinking(ship, water, ship.World, 0);
            box.Step(ship, water, ship.World, Timer(starts));
            box.PlaceFoam(0);
            fluid.SendConstants();
            gpu.Field = null;
            gpu.Run(swell, fluid.SimCb, (s.Nx * s.Nz + 255) / 256, new GpuBuffer[0], new[] { its.Swell }, fluid.HullCb);
            gpu.Field = its;
            gpu.Run(fill, fluid.SimCb, (pool + 255) / 256, new GpuBuffer[0], new[] { fluid.Particles, fluid.Counter }, fluid.HullCb);
            Console.WriteLine($"  a ship of {field.Max.X - field.Min.X:0.0} x {field.Max.Z - field.Min.Z:0.0} m goes under from {closes:0.0} s, simulated from {starts:0.0} s; box {s.Nx} x {s.Ny} x {s.Nz} cells of {s.Dx} m, {pool} particle slots");

            StageTimer stepping = new StageTimer(gpu), drawing = new StageTimer(gpu);
            foreach (var m in Moments)
                shows[m] = (float)Math.Min(strength[(int)Math.Round(m.Time * 60)], Math.Max(4 * (m.Time - starts), 0));      // HullFluid.PrepareSinking
            foreach (var m in Moments.Where(x => x.Time <= starts))
            {
                m.Patch = Drawn().srv;
                m.Foam = Foam(gpu).srv;
            }
            int steps = (int)Math.Round((times.Max() - starts) / step), trace = (int)Program.F(o, "trace", 0);
            for (int n = 1; n <= steps; n++)
            {
                double t = starts + n * step;
                ship = Ship(t, world, step);
                box.PlaceSinking(ship, water, ship.World, step);
                box.Step(ship, water, ship.World, Timer(t), step);
                if (!rings) box.H.RoomHigh.W = 0;
                box.PlaceFoam(step);
                fluid.Step(stepping);
                drawing.Begin();
                patchHigh.Clear();
                Dispatch(top, patchTop.Uav, fluid.Flag.Srv, fluid.Open.Srv, (s.Nx + 7) / 8, (s.Nz + 7) / 8);
                Dispatch(patchSplat, patchHigh.Uav, fluid.Particles.Srv, patchTop.Srv, (fluid.NumParticles + 255) / 256, 1);
                Flat(height, patches[0].uav, patchHigh.Srv, patchTop.Srv);
                int at_ = 0;
                for (int i = 0; i < 6; i++, at_ = 1 - at_) Flat(i < 2 ? even : fillIn, patches[1 - at_].uav, patches[at_].srv);
                if (steep != null) { Flat(steep, patches[1 - at_].uav, patches[at_].srv); at_ = 1 - at_; }
                if (rings) ctx.ComputeShader.SetShaderResource(2, patches[4].srv);
                Flat(slope, patches[5 - patchNow].uav, patches[at_].srv, patches[patchNow].srv);
                patchNow = 5 - patchNow;
                if (rings) Dispatch(ring, patches[4].uav, patches[patchNow].srv, patches[5 - patchNow].srv, HullBox.RingColumns / 8, 1);
                box.H.PatchParams = new Vector4(1, 1, step, 0);
                fluid.SendConstants();
                Flat(patchBlend, patches[4].uav, patches[5 - patchNow].srv, patches[patchNow].srv);
                drawing.Mark("patch");
                foamSum.Clear();
                Dispatch(foamSplat, foamSum.Uav, fluid.Diffuse.Srv, null, (s.WhitePool + 255) / 256, 1);
                Dispatch(foam, foams[1 - foamNow].uav, foamSum.Srv, foams[foamNow].srv, HullBox.FoamN / 8, HullBox.FoamN / 8);
                foamNow = 1 - foamNow;
                drawing.Mark("foam");
                drawing.End();
                if (trace > 0 && n % trace == 0) Tell(t);
                foreach (var m in Moments.Where(x => (int)Math.Round((x.Time - starts) / step) == n && x.Time > starts))
                {
                    var keptPatch = Drawn();
                    ctx.CopyResource(patches[4].texture, keptPatch.texture);
                    m.Patch = keptPatch.srv;
                    m.RingLow = box.H.RoomLow; m.RingHigh = box.H.RoomHigh;
                    var keptFoam = Foam(gpu);
                    ctx.CopyResource(foams[foamNow].texture, keptFoam.texture);
                    m.Foam = keptFoam.srv;
                    ListBubbles(gpu, fluid, its, keptFoam.srv, m);
                    ListSpray(gpu, fluid, its, patchTop.Srv, m);
                    Tell(t);
                }
            }
            Console.WriteLine("  each step: " + Short(stepping));
            Console.WriteLine("  its surface: " + Short(drawing));
            gpu.Field = null;

            void Tell(double t)
            {
                var parts = fluid.ReadParticles();
                int alive = 0, inSteel = 0; double fastest = 0;
                var back = MatrixD.Transpose(ship.World.GetOrientation());
                foreach (var p in parts)
                {
                    if (p.PadP <= 0) continue;
                    alive++;
                    var at = (Vector3)Vector3D.TransformNormal(box.Corner + box.X * (p.X * s.Dx) + box.Y * (p.Y * s.Dx) + box.Z * (p.Z * s.Dx) - ship.World.Translation, back);
                    if (field.At(at) < -0.25f) inSteel++;
                    fastest = Math.Max(fastest, Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy + p.Vz * p.Vz));
                }
                var h = Heights(gpu, patches[4].texture, 4, 2 * s.Nx, 2 * s.Nz);
                // Her deck: how much of it lies under the calm sea, how much of that the drawn sea covers, and how much it covers where no water is (stains)
                var water_ = new HashSet<int>();
                foreach (var p in parts)
                    if (p.PadP > 0) for (int i = -1; i <= 1; i++) for (int j = -1; j <= 1; j++) water_.Add((int)p.X + i + s.Nx * ((int)p.Z + j));
                double under = 0, covered = 0, stains = 0, texel = s.Dx * s.Dx / 4, deep = 0;
                Vector3D shipUp = Vector3D.TransformNormal(Vector3D.Up, ship.World);
                float deck = path == Long ? 16.25f : 11.25f;
                for (int z = 0; z < 2 * s.Nz; z++) for (int x = 0; x < 2 * s.Nx; x++)
                {
                    Vector3D on = box.Corner + box.X * ((x + 0.5) * s.Dx / 2) + box.Z * ((z + 0.5) * s.Dx / 2) + box.Y * box.Rest;     // on the calm sea
                    if (waves > 0)
                    {
                        WaveNoiseMirror.Split(Vector3D.Normalize(on), radius, Timer(t), water.WaveScale, out var cell, out var frac);
                        on += box.Y * (WaveNoiseMirror.NoiseGrad(cell, frac).W * waves);
                    }
                    double rise = (deck - Vector3D.TransformNormal(on - ship.World.Translation, back).Y) / Vector3D.Dot(box.Y, shipUp);    // up to the deck
                    var local = (Vector3)Vector3D.TransformNormal(on + box.Y * rise - ship.World.Translation, back);
                    if (rise > 1 || field.At(local - Vector3.Up * 0.6f) > 0 || field.At(local + Vector3.Up * 0.6f) < 0) continue;
                    if (rise < 0) { under += texel; if (rise < -1.5) deep += texel; }
                    if (h[x + 2 * s.Nx * z] < rise + 0.02) continue;
                    covered += texel;
                    if (!water_.Contains(x / 2 + s.Nx * (z / 2))) stains += texel;
                }
                if (falls)
                {
                    // Out from the middle of her side, averaged over 6 m along it
                    var ring = new List<string>();
                    double side = s.Nz * s.Dx / 2;
                    for (double r = 6.75; r < side - 0.5; r += 1.5)
                    {
                        double sum = 0; int n_ = 0;
                        for (int x = 0; x < 2 * s.Nx; x++) if (Math.Abs((x + 0.5) * s.Dx / 2 - s.Nx * s.Dx / 2) < 3) { sum += h[x + 2 * s.Nx * (int)((side - r) / (s.Dx / 2))]; n_++; }
                        ring.Add($"{sum / n_:+0.00;-0.00}");
                    }
                    Console.WriteLine("    the sea beside her, every 1.5 m from 0.5 m off (m): " + string.Join(" ", ring));
                    if (rings)
                    {
                        // What was written down along the line (HullRing.hlsli) at the middle of that side: the last 6 s, every 0.4 s
                        var all = Heights(gpu, patches[4].texture); int wide = Math.Max(2 * s.Nx, HullBox.RingColumns), last = (int)box.H.RoomHigh.X;
                        float low = 6 + box.H.RoomHigh.Z, sideX = s.Nx * s.Dx - 2 * low, sideZ = s.Nz * s.Dx - 2 * low, len = 2 * (sideX + sideZ) + 2 * (float)Math.PI * box.H.RoomHigh.Z;
                        int column = (int)(sideX / 2 / len * HullBox.RingColumns);
                        Console.WriteLine($"    its wave along the line, {box.H.RoomHigh.Z:0.0} m off her, now and back in time every 0.4 s (m): " + string.Join(" ", Enumerable.Range(0, 15).Where(i => last - 8 * i > 0)
                            .Select(i => $"{all[column + wide * (2 * s.Nz + (last - 8 * i & HullBox.RingRows - 1))]:+0.00;-0.00}")) + $"; {20 / box.H.RoomHigh.Y:0.0} m/s");
                    }
                }
                if (falls && Program.F(o, "side", 0) > 0)
                {
                    // The particles in the four columns beside her near side, by row from the top, and the sea drawn there
                    double half = field.Max.Z - (field.Min.Z + field.Max.Z) / 2, calm = box.Rest / s.Dx;
                    for (int d = 0; d < 4; d++)
                    {
                        int z = (int)((s.Nz * s.Dx / 2 + half + 0.05 + d * s.Dx) / s.Dx);
                        for (int part = 0; part < 4; part++)
                        {
                            int x0 = s.Nx / 2 - 14 + 7 * part;
                            var rows = new int[s.Ny];
                            foreach (var p in parts) if (p.PadP > 0 && (int)p.Z == z && (int)p.X >= x0 && (int)p.X < x0 + 4) rows[(int)p.Y]++;
                            Console.WriteLine($"      {(d + 0.5) * s.Dx:0.0} m off, part {part}: drawn {h[2 * x0 + 4 + 2 * s.Nx * (2 * z)]:+0.00;-0.00}, particles in 4 cells by height: " + string.Join(" ", Enumerable.Range(0, s.Ny).Reverse().Where(y => y > calm - 6).Select(y => $"{(y + 0.5 - calm) * s.Dx:0.0}:{rows[y]}")));
                        }
                    }
                }
                double white = Heights(gpu, foams[foamNow].texture, 2).Count(x => x > 0.1f) * box.FoamTexel * box.FoamTexel;
                Console.WriteLine($"    her deck: {under:0} m2 under the calm sea ({deep:0} deeper than 1.5 m), {covered:0} covered, {stains:0} of that without water; foam on {white:0} m2");
                double lowest = h.Min(), highest = h.Max(), mean = h.Average();
                Console.WriteLine($"  after {t:0.0} s: middle {At(t).height:0.0} m, {At(t).pitch * 180 / Math.PI:0} degrees; {alive} particles, {inSteel} in steel, fastest {fastest:0.0} m/s; the sea from {lowest:0.00} to {highest:+0.00;-0.00} m, {mean:+0.000;-0.000} on average; {fluid.WCounter.Read<int>()[0]} drops, foam and bubbles made");
            }
        }

        public static WaterSnapshot Calm(double radius, float swell = 0) => new WaterSnapshot(1, Vector3D.Zero, radius, swell, 0.04f, 3, 0, 0, Vector3D.Up, Vector3D.Zero, true, true, null, null, null, 1234.5, 0, 60, 1, 1);

        /// <summary>The first channel; of a larger map only so many columns and rows.</summary>
        internal static float[] Heights(Gpu gpu, Texture2D patch, int channels = 4, int width = 0, int height = 0)
        {
            var d = patch.Description; d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read;
            using (var read = new Texture2D(gpu.Device, d))
            {
                gpu.Ctx.CopyResource(patch, read);
                var data = gpu.Ctx.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                if (width == 0) { width = d.Width; height = d.Height; }
                var h = new float[width * height]; var row = new ushort[channels * width];
                for (int y = 0; y < height; y++)
                {
                    SharpDX.Utilities.Read(data.DataPointer + y * data.RowPitch, row, 0, row.Length);
                    for (int x = 0; x < width; x++) h[y * width + x] = new VRageMath.PackedVector.HalfVector2 { PackedValue = row[channels * x] }.ToVector2().X;
                }
                gpu.Ctx.UnmapSubresource(read, 0);
                return h;
            }
        }

        public override HullConstants Constants(Moment m, WaterSnapshot water, in MatrixD world, Vector3D camera)
        {
            var box = new HullBox();
            var ship = Ship(starts, world, 1 / 30f);
            if (!box.LayOutSinking(ship, water, ship.World, Fine, null, falls)) throw new Exception("no box");
            box.PlaceSinking(ship, water, ship.World, 0);
            box.Step(ship, water, ship.World, water.WaveTimer);
            box.PlaceFoam(0);
            box.SetView(camera);
            box.H.FoamParams.X = still ? 0 : 1;
            box.H.PatchParams = new Vector4(1, still ? 0 : shows[m], 1 / 30f, 0);
            box.H.RoomLow = m.RingLow; box.H.RoomHigh = m.RingHigh;
            return box.ForSea(false);       // as HullFluid.BindView
        }
    }
}
