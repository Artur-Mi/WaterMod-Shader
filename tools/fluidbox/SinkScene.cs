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
    ///   FluidBox.exe surface --waterline 5 --plunge 1|2 [--still 1] [--band M] [--hz N] [--tag T]
    /// plunge 1: by the bow, as in the game; 2: level, all of its deck at once. still 1: the plain sea, as it was before. band: m of water with particles in it; hz: steps a second.
    /// </summary>
    sealed class SinkScene : BurstScene
    {
        /// <summary>The ship's middle, grid frame (m).</summary>
        public static readonly Vector3 Middle = new Vector3(12.5f, 5, 5);
        // s, its middle over the sea (m), the bow up (degrees)
        public static readonly double[,] Bow = { { 0, -2.7, -14 }, { 3, -3.5, -19 }, { 6, -4.5, -26 }, { 8, -5.6, -35 }, { 10, -7, -43 }, { 14, -12, -48 }, { 18, -19, -50 }, { 26, -34, -50 } };
        public static readonly double[,] Level = { { 0, -5.8, 0 }, { 1, -6.4, 0 }, { 2, -7.6, 0 }, { 26, -46, 0 } };
        readonly double[,] path;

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
            double up = (field.Min.Y + field.Max.Y) / 2 - Middle.Y;
            return t => { var (h, p) = At(path, t); return (h + up * Math.Cos(p), p, 0); };
        }

        MatrixD Pose(double t, in MatrixD world)
        {
            var (height, pitch) = At(t);
            return MatrixD.CreateTranslation(-(Vector3D)Middle) * MatrixD.CreateRotationZ(pitch) * MatrixD.CreateTranslation(new Vector3D(Middle.X, Sea + height, Middle.Z)) * world;
        }

        readonly HullField field;
        readonly bool still;
        readonly Dictionary<Moment, float> shows = new Dictionary<Moment, float>();
        double starts;
        public override bool Gone => true;

        HullState Ship(double t, in MatrixD world, float seconds)
        {
            var now = Pose(t, world); var before = Pose(t - seconds, world);
            var turn = MatrixD.Transpose(before.GetOrientation()) * now.GetOrientation();
            var spin = Vector3D.TransformNormal(new Vector3D(0, 0, At(t).pitch - At(t - seconds).pitch) / seconds, world);
            return new HullState(1, 1, field, 0, now, (Vector3)((now.Translation - before.Translation) / seconds), (Vector3)spin, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
        }

        public SinkScene(Gpu gpu, Dictionary<string, string> o, float[] times)
        {
            path = Program.F(o, "plunge", 1) > 1 ? Level : Bow;
            still = Program.F(o, "still", 0) > 0;
            Fine = Program.F(o, "fine", 0) > 0;
            field = Field(Solids);
            foreach (float at in times) Moments.Add(new Moment { Time = at });
            if (still) return;
            Run(gpu, o, times);
        }

        public static HullField Field(List<BoundingBox> solids = null)
        {
            var blocks = new List<HullField.Block>();
            void Steel(int x0, int x1, int y0, int y1, int z0, int z1)
            {
                for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                    blocks.Add(new HullField.Block { Min = new Vector3I(x, y, z), Max = new Vector3I(x, y, z), Coverage = Enumerable.Repeat((byte)16, 64).ToArray() });
                solids?.Add(new BoundingBox((new Vector3(x0, y0, z0) - 0.5f) * 2.5f, (new Vector3(x1, y1, z1) + 0.5f) * 2.5f));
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
            float step = 1 / Program.F(o, "hz", 25);
            var world = MatrixD.Identity;
            world.Translation = new Vector3D(0, radius - Sea, 0);
            var water = Calm(radius);
            var box = new HullBox();
            // When the plugin would, and how much of it shows then (Plunge)
            var strength = new float[(int)(times.Max() * 60) + 60];
            starts = PlungeCheck.Follow(field, Way(field, path), times.Max() + 0.5, (t, plunge) => strength[(int)Math.Round(t * 60)] = plunge.Strength).from;
            if (starts < 0) throw new Exception("it does not go under");
            var ship = Ship(starts, world, step);
            if (!box.LayOutSinking(ship, water, ship.World, Fine)) throw new Exception("too large a ship");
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
                fillIn = gpu.Compile(f, "K_PSMOOTH", ("FILL", "1")), steep = older != null ? null : gpu.Compile(f, "K_PSMOOTH", ("STEEP", "1")), slope = gpu.Compile(f, "K_PSLOPE"), patchBlend = gpu.Compile(f, "K_PBLEND");
            var its = new FieldOnGpu(gpu, field, s.Nx * s.Nz);
            gpu.Field = its;
            int pool = (int)(s.Nx * s.Nz * s.BandCells * 8 * 1.3f);
            var fluid = new Fluid(gpu, s, new Particle[pool], hull);
            gpu.FieldMode = false;
            var ctx = gpu.Ctx;
            var foamSum = gpu.Structured<int>(2 * HullBox.FoamN * HullBox.FoamN);
            var foams = Enumerable.Range(0, 2).Select(i => Foam(gpu)).ToArray();
            var patches = Enumerable.Range(0, 5).Select(i => Patch(gpu, s)).ToArray();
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
                c.SetShaderResource(0, null); c.SetShaderResource(1, null);
            }
            void Flat(ComputeShader cs, UnorderedAccessView to, ShaderResourceView t0, ShaderResourceView t1 = null) => Dispatch(cs, to, t0, t1, (2 * s.Nx + 7) / 8, (2 * s.Nz + 7) / 8);

            box.PlaceSinking(ship, water, ship.World, 0);
            box.Step(ship, water, ship.World, 1234.5);
            box.PlaceFoam(0);
            fluid.SendConstants();
            gpu.Field = null;
            gpu.Run(swell, fluid.SimCb, (s.Nx * s.Nz + 255) / 256, new GpuBuffer[0], new[] { its.Swell }, fluid.HullCb);
            gpu.Field = its;
            gpu.Run(fill, fluid.SimCb, (pool + 255) / 256, new GpuBuffer[0], new[] { fluid.Particles, fluid.Counter }, fluid.HullCb);
            Console.WriteLine($"  a ship of 27.5 x 12.5 m goes under, simulated from {starts:0.0} s; box {s.Nx} x {s.Ny} x {s.Nz} cells of {s.Dx} m, {pool} particle slots");

            StageTimer stepping = new StageTimer(gpu), drawing = new StageTimer(gpu);
            foreach (var m in Moments)
                shows[m] = strength[(int)Math.Round(m.Time * 60)];
            foreach (var m in Moments.Where(x => x.Time <= starts))
            {
                m.Patch = Patch(gpu, s).srv;
                m.Foam = Foam(gpu).srv;
            }
            int steps = (int)Math.Round((times.Max() - starts) / step), trace = (int)Program.F(o, "trace", 0);
            for (int n = 1; n <= steps; n++)
            {
                double t = starts + n * step;
                ship = Ship(t, world, step);
                box.PlaceSinking(ship, water, ship.World, step);
                box.Step(ship, water, ship.World, 1234.5);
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
                Flat(slope, patches[5 - patchNow].uav, patches[at_].srv, patches[patchNow].srv);
                patchNow = 5 - patchNow;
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
                    var keptPatch = Patch(gpu, s);
                    ctx.CopyResource(patches[4].texture, keptPatch.texture);
                    m.Patch = keptPatch.srv;
                    var keptFoam = Foam(gpu);
                    ctx.CopyResource(foams[foamNow].texture, keptFoam.texture);
                    m.Foam = keptFoam.srv;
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
                var h = Heights(gpu, patches[4].texture);
                double lowest = h.Min(), highest = h.Max(), mean = h.Average();
                Console.WriteLine($"  after {t:0.0} s: middle {At(t).height:0.0} m, {At(t).pitch * 180 / Math.PI:0} degrees; {alive} particles, {inSteel} in steel, fastest {fastest:0.0} m/s; the sea from {lowest:0.00} to {highest:+0.00;-0.00} m, {mean:+0.000;-0.000} on average; {fluid.WCounter.Read<int>()[0]} drops, foam and bubbles made");
            }
        }

        public static WaterSnapshot Calm(double radius) => new WaterSnapshot(1, Vector3D.Zero, radius, 0, 0.04f, 3, 0, 0, Vector3D.Up, Vector3D.Zero, true, true, null, null, null, 1234.5, 0, 60, 1, 1);

        internal static float[] Heights(Gpu gpu, Texture2D patch, int channels = 4)
        {
            var d = patch.Description; d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read;
            using (var read = new Texture2D(gpu.Device, d))
            {
                gpu.Ctx.CopyResource(patch, read);
                var data = gpu.Ctx.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                var h = new float[d.Width * d.Height]; var row = new ushort[channels * d.Width];
                for (int y = 0; y < d.Height; y++)
                {
                    SharpDX.Utilities.Read(data.DataPointer + y * data.RowPitch, row, 0, row.Length);
                    for (int x = 0; x < d.Width; x++) h[y * d.Width + x] = new VRageMath.PackedVector.HalfVector2 { PackedValue = row[channels * x] }.ToVector2().X;
                }
                gpu.Ctx.UnmapSubresource(read, 0);
                return h;
            }
        }

        public override HullConstants Constants(Moment m, WaterSnapshot water, in MatrixD world, Vector3D camera)
        {
            var box = new HullBox();
            var ship = Ship(starts, world, 1 / 30f);
            if (!box.LayOutSinking(ship, water, ship.World, Fine)) throw new Exception("no box");
            box.PlaceSinking(ship, water, ship.World, 0);
            box.Step(ship, water, ship.World, water.WaveTimer);
            box.PlaceFoam(0);
            box.H.RoomPlane = Vector4.Zero;     // as HullFluid.BindView
            box.SetView(camera);
            box.H.FoamParams.X = still ? 0 : 1;
            box.H.PatchParams = new Vector4(1, still ? 0 : shows[m], 1 / 30f, 0);
            return box.H;
        }
    }
}
