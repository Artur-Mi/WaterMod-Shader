using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace FluidBox
{
    /// <summary>P7: draws the volume's water on the GPU as it could look in the game (Shaders/Look.hlsl): a surface from
    /// the particles at twice the grid's resolution, see-through water, a foam map that outlives the box, spray and mist.
    /// 48-byte particles only.</summary>
    public sealed class Look : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Constants
        {
            public int Fx, Fy, Fz, Pool;
            public float FH, Dx, Rest, BandY;
            public int Nx, Ny, Nz, NumDiffuse;
            public float CornerX, CornerZ, BoxCos, BoxSin;
            public float SizeX, SizeZ, Time, FrameDt;
            public Vec3 Eye; public float TanHalf;
            public Vec3 Right; public int W;
            public Vec3 Up; public int H;
            public Vec3 Fwd; public int RowStart;
            public float FoamX, FoamZ, FoamTexel; public int FoamN;
            public int ShiftX, ShiftZ; public float FoamFade, FoamGain;
            public Vec3 Sun; public float SeaScale;
            public float R0, Isolated, CalmLow, CalmHigh;
            public float Heave, SlopeX, SlopeZ, Top;
            public Vec3 HullVel; public float SprayGain;
            public float HullX, HullZ, MistGain, EdgeFade;
            public float Thin, Full, SprayDiv, Fresh;
            public float SteepFoam, MistFrom, MistFull, DropGain;
            public float PatchBias, BallR, MeshStep, QuadGain;
            public float HullMost; public Vec3 Unused;
        }

        readonly bool game;                     // the game's way of drawing (M8 step 2): height patch, coarse foam map, quads
        readonly int FoamSize;
        readonly float Texel;
        readonly Gpu gpu;
        readonly Fluid fluid;
        readonly int w, h;                      // of the finished picture; drawn at twice that
        readonly Buffer cb, hullCb;
        readonly GpuBuffer sum, foamSum, picture, accum, output;
        GpuBuffer foamA, foamB;
        readonly Texture3D[] tex = new Texture3D[2];
        readonly ShaderResourceView[] srv = new ShaderResourceView[2];
        readonly UnorderedAccessView[] uav = new UnorderedAccessView[2];
        readonly SamplerState linear;
        readonly ComputeShader csSplat, csField, csSmooth, csFoamSplat, csFoam, csMarch, csSpray, csSprayWater, csCompose;
        Constants k;
        bool started;
        double foamX, foamZ;
        readonly int smooths;
        readonly float steady;                  // s: the heights are averaged over about this long, in the ship's frame
        readonly bool levels;                   // --patchlevels 1: print the patch's heights
        public readonly StageTimer Prepare, Draw;
        readonly GameLook quads;
        /// <summary>The heights come from it and not from the water's particles (follow --light 1).</summary>
        public LightWater Light;

        public Look(Gpu gpu, Fluid fluid, Dictionary<string, string> o, int width, int height, bool game = false)
        {
            this.game = game; FoamSize = game ? 512 : 1280; Texel = game ? 0.25f : 0.125f;
            this.gpu = gpu; this.fluid = fluid; w = width; h = height;
            var s = fluid.S;
            if (s.ParticleBytes != 48 || !s.White) throw new Exception("--look needs --pbytes 48 and the white water");
            int fine = (int)Program.F(o, "fine", 2);
            // A spray particle stands for its share of water: with finer cells there are more of them, each with less
            float share = Math.Min(2, (float)Math.Pow(s.Dx / 0.5f, 3));
            k = new Constants
            {
                Fx = s.Nx * fine, Fy = s.Ny * fine, Fz = s.Nz * fine, Pool = fluid.NumParticles, FH = s.Dx / fine, Dx = s.Dx, Rest = s.RestLevel,
                BandY = fluid.BandBottom, Nx = s.Nx, Ny = s.Ny, Nz = s.Nz, NumDiffuse = s.WhitePool, SizeX = s.Nx * s.Dx, SizeZ = s.Nz * s.Dx,
                W = 2 * w, H = 2 * h, FoamTexel = Texel, FoamN = FoamSize, FoamFade = Program.F(o, "trail", 7), FoamGain = Program.F(o, "foamgain", 0.32f) * (game ? 0.95f * (float)Math.Max(1, Math.Pow(s.Dx / 0.5f, 2)) : 1),
                Sun = new Vec3(Program.F(o, "sunx", -0.35f), Program.F(o, "suny", 0.55f), Program.F(o, "sunz", 0.75f)).Normalized, SeaScale = Program.F(o, "sea", Program.F(o, "swell", 1)),
                R0 = Program.F(o, "r0", 0.5f) * s.Dx / 2, Isolated = Program.F(o, "isolated", 0.35f), CalmLow = Program.F(o, "calmlow", 0.02f), CalmHigh = Program.F(o, "calmhigh", 0.14f),
                SprayGain = Program.F(o, "spraygain", 1) * share, MistGain = Program.F(o, "mist", 0.05f) * share, EdgeFade = Program.F(o, "edge", 5),
                Thin = Program.F(o, "thin", 1.5f), Full = Program.F(o, "full", 8), SprayDiv = Program.F(o, "spraydiv", 1),
                SteepFoam = Program.F(o, "steepfoam", 0.6f), MistFrom = Program.F(o, "mistfrom", 7), MistFull = Program.F(o, "mistfull", 16), DropGain = Program.F(o, "dropgain", 1),
                PatchBias = Program.F(o, "patchbias", 0.74f * s.Dx), BallR = Program.F(o, "ball", 0.9f * s.Dx), MeshStep = Program.F(o, "mesh", 0.5f), QuadGain = Program.F(o, "quadgain", 0.55f),
            };
            k.HullMost = ClientPlugin.Render.HullBox.HighestFor(fluid.Hull.Beam, s.Dx);
            k.Top = s.Ny * s.Dx - s.RestLevel + 0.2f;
            smooths = (int)Program.F(o, "smooth", 2);
            steady = Program.F(o, "steady", 0.2f);
            levels = o.ContainsKey("patchlevels");
            sum = gpu.Structured<int>(4 * k.Fx * k.Fy * k.Fz);
            foamSum = gpu.Structured<int>(2 * FoamSize * FoamSize);
            foamA = gpu.StructuredStride(8, FoamSize * FoamSize, null);
            foamB = gpu.StructuredStride(8, FoamSize * FoamSize, null);
            picture = gpu.StructuredStride(16, 4 * w * h, null);
            accum = gpu.Structured<int>(4 * w * h);
            output = gpu.Structured<uint>(w * h);
            for (int i = 0; i < 2; i++)
            {
                tex[i] = new Texture3D(gpu.Device, new Texture3DDescription
                {
                    Width = k.Fx, Height = k.Fy, Depth = k.Fz, MipLevels = 1, Format = Format.R32_Float, Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
                });
                srv[i] = new ShaderResourceView(gpu.Device, tex[i]);
                uav[i] = new UnorderedAccessView(gpu.Device, tex[i]);
            }
            linear = new SamplerState(gpu.Device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue,
            });
            const string f = "Look.hlsl";
            // HOLD: the hull is hollow, with water of its own in it
            ComputeShader Kernel(string name, params (string, string)[] with) => gpu.Compile(f, name, fluid.Hull.Holed ? with.Concat(new[] { ("HOLD", "1") }).ToArray() : with);
            csSplat = Kernel("K_SPLAT"); csField = Kernel("K_FIELD"); csSmooth = Kernel("K_SMOOTH");
            csFoamSplat = game ? Kernel("K_FOAMSPLAT", ("GAME", "1")) : Kernel("K_FOAMSPLAT"); csFoam = Kernel("K_FOAM"); csMarch = game ? Kernel("K_MARCH", ("GAME", "1")) : Kernel("K_MARCH");
            csSpray = Kernel("K_SPRAY", ("SOURCE", "0")); csSprayWater = Kernel("K_SPRAY", ("SOURCE", "1")); csCompose = game ? Kernel("K_COMPOSE", ("GAME", "1")) : Kernel("K_COMPOSE");
            cb = gpu.Constants<Constants>();
            hullCb = gpu.ConstantsBytes(Hull.ConstantFloats * 4);
            if (game) quads = new GameLook(gpu, s);
            Prepare = new StageTimer(gpu); Draw = new StageTimer(gpu);
        }

        static readonly double[][] Waves =      // as in Look.hlsl
        {
            new[] { 0.92, 0.39, 46, 0.150 }, new[] { 0.55, 0.84, 31, 0.090 }, new[] { 0.99, -0.12, 19, 0.055 }, new[] { 0.31, 0.95, 13.1, 0.034 },
            new[] { 0.80, -0.60, 8.7, 0.022 }, new[] { 0.71, 0.70, 5.9, 0.015 }, new[] { -0.25, 0.97, 4.1, 0.010 },
        };
        double Swell(double x, double z) => Sea(x, z, k.Time, k.SeaScale);

        /// <summary>The swell's height (m) at a world point; the same waves as in Look.hlsl.</summary>
        public static double Sea(double x, double z, double time, double scale)
        {
            double sumH = 0;
            for (int i = 0; i < Waves.Length; i++)
            {
                double q = 2 * Math.PI / Waves[i][2];
                sumH += Waves[i][3] * Math.Sin(q * (Waves[i][0] * x + Waves[i][1] * z) - Math.Sqrt(9.81 * q) * time + i * 1.7);
            }
            return sumH * scale;
        }

        /// <summary>How the hull lies on the swell: the plane that fits the swell under it (height, slope ahead and across).</summary>
        public static (double heave, double ahead, double across) Ride(double x, double z, double yaw, Hull hull, double time, double scale)
        {
            double c = Math.Cos(yaw), s = Math.Sin(yaw), h = 0, a = 0, b = 0, aa = 0, bb = 0;
            const int na = 8, nb = 3;
            for (int i = 0; i < na; i++)
                for (int j = 0; j < nb; j++)
                {
                    double u = ((i + 0.5) / na - 0.5) * hull.Length, v = ((j + 0.5) / nb - 0.5) * hull.Beam;
                    double y = Sea(x + c * u - s * v, z + s * u + c * v, time, scale);
                    h += y; a += y * u; b += y * v; aa += u * u; bb += v * v;
                }
            return (h / (na * nb), a / aa, b / bb);
        }

        void Run(ComputeShader cs, int x, int y, int z, ShaderResourceView[] t, params UnorderedAccessView[] u)
        {
            var c = gpu.Ctx.ComputeShader;
            c.Set(cs); c.SetConstantBuffer(0, cb); c.SetConstantBuffer(1, hullCb); c.SetSampler(0, linear);
            for (int i = 0; i < t.Length; i++) c.SetShaderResource(i, t[i]);
            for (int i = 0; i < u.Length; i++) c.SetUnorderedAccessView(i, u[i]);
            gpu.Ctx.Dispatch(x, y, z);
            for (int i = 0; i < t.Length; i++) c.SetShaderResource(i, null);
            for (int i = 0; i < u.Length; i++) c.SetUnorderedAccessView(i, null);
        }

        /// <summary>How much of the foam map is white: all of it added up, and what is at least half covered (m2).</summary>
        public (double All, double Half) Foam()
        {
            double all = 0, half = 0;
            float[] map = foamA.Read<float>();
            for (int i = 0; i < map.Length; i += 2) { all += map[i]; if (map[i] >= 0.5f) half++; }
            return (all * Texel * Texel, half * Texel * Texel);
        }

        /// <summary>The lowest and the highest point of the height patch as drawn (m).</summary>
        public (double Low, double High) Heights()
        {
            var now = quads.ReadPatch(); double low = 0, high = 0;
            for (int i = 0; i < now.Length; i += 4) { low = Math.Min(low, now[i]); high = Math.Max(high, now[i]); }
            return (low, high);
        }

        float[] patchSum;
        int patchSums;
        /// <summary>--dump 1: the patch, added up for a mean.</summary>
        public void AddUp()
        {
            var now = quads.ReadPatch();
            if (patchSum == null) patchSum = new float[now.Length];
            for (int i = 0; i < now.Length; i++) patchSum[i] += now[i];
            patchSums++;
        }

        /// <summary>--dump 1: the mean patch, the last one and the foam map, for a look at them outside (floats, a line of what they are before them).</summary>
        public void Dump(string path, Hull hull, float speed)
        {
            using (var f = new BinaryWriter(File.Create(path)))
            {
                var c = System.Globalization.CultureInfo.InvariantCulture;
                string head = string.Join(" ", new[] { 2 * k.Nx, 2 * k.Nz, FoamSize, 0 }.Select(x => x.ToString())) + " " + string.Join(" ", new[] { k.Dx / 2, Texel, k.CornerX, k.CornerZ, k.BoxCos, k.BoxSin, k.FoamX, k.FoamZ, hull.X, hull.Z,
                    hull.Length, hull.Beam, hull.Draft, speed, k.HullMost }.Select(x => x.ToString("R", c)));
                f.Write(System.Text.Encoding.ASCII.GetBytes(head.PadRight(1023) + "\n"));
                foreach (var x in patchSum) f.Write(x / patchSums);
                foreach (var x in quads.ReadPatch()) f.Write(x);
                foreach (var x in foamA.Read<float>()) f.Write(x);
            }
        }

        BinaryWriter series;
        /// <summary>--series 1: the drops drawn and the raw heights of every step, for how thick and how lively the water is.</summary>
        public void Series(string path)
        {
            if (series == null)
            {
                series = new BinaryWriter(File.Create(path));
                series.Write(2 * k.Nx); series.Write(2 * k.Nz); series.Write(k.Dx / 2); series.Write(FoamSize); series.Write(Texel);
            }
            var drops = quads.ReadDrops(); var patch = quads.ReadPatch(); var foam = foamA.Read<float>();
            series.Write(drops.Length / 9);
            foreach (var x in new[] { k.Time, k.HullX, k.HullZ, k.BoxCos, k.BoxSin, k.CornerX, k.CornerZ, k.FoamX, k.FoamZ }) series.Write(x);
            foreach (var x in drops) series.Write(x);
            for (int i = 0; i < patch.Length; i += 4) series.Write(patch[i]);
            for (int i = 0; i < foam.Length; i += 2) series.Write((byte)(255 * Math.Min(foam[i], 1)));
            series.Flush();
        }

        static int G(int n, int size) => (n + size - 1) / size;

        /// <summary>After every simulation frame, drawn or not: the foam map has a memory.</summary>
        public void Update(float time, float dt, double cornerX, double cornerZ, double yaw, double hullX, double hullZ)
        {
            k.Time = time; k.FrameDt = dt;
            k.BoxCos = (float)Math.Cos(yaw); k.BoxSin = (float)Math.Sin(yaw);
            // World positions relative to a corner near the hull would jump; these runs stay within some hundred metres
            k.CornerX = (float)cornerX; k.CornerZ = (float)cornerZ; k.HullX = (float)hullX; k.HullZ = (float)hullZ;
            // The map follows the hull by whole texels, most of it behind
            double size = FoamSize * Texel;
            double back = size / 2 - fluid.Hull.Length / 2 - 25;   // 25 m of map ahead of the bow
            double fx = Math.Floor((hullX - Math.Cos(yaw) * back - size / 2) / Texel) * Texel, fz = Math.Floor((hullZ - Math.Sin(yaw) * back - size / 2) / Texel) * Texel;
            k.ShiftX = started ? (int)Math.Round((fx - foamX) / Texel) : 0; k.ShiftZ = started ? (int)Math.Round((fz - foamZ) / Texel) : 0;
            foamX = fx; foamZ = fz; k.FoamX = (float)fx; k.FoamZ = (float)fz;
            var ride = Ride(hullX, hullZ, yaw, fluid.Hull, time, k.SeaScale);
            k.Heave = (float)ride.heave;
            k.SlopeX = (float)(k.BoxCos * ride.ahead - k.BoxSin * ride.across); k.SlopeZ = (float)(k.BoxSin * ride.ahead + k.BoxCos * ride.across);
            k.Fresh = started && steady > 0 ? 1 - (float)Math.Exp(-dt / steady) : 1;
            k.HullVel = new Vec3(fluid.Hull.Vx, 0, fluid.Hull.Vz);
            gpu.SetConstants(cb, ref k);
            gpu.Ctx.UpdateSubresource(fluid.Hull.Constants(rigid: true), hullCb);
            Prepare.Begin();
            foamSum.Clear();
            Prepare.Mark("foam map: clear");
            Run(csFoamSplat, G(fluid.S.WhitePool, 256), 1, 1, new[] { fluid.Diffuse.Srv }, foamSum.Uav);
            Prepare.Mark("foam map: splat");
            Run(csFoam, G(FoamSize, 8), G(FoamSize, 8), 1, new[] { foamSum.Srv, foamA.Srv }, foamB.Uav);
            (foamA, foamB) = (foamB, foamA);
            Prepare.Mark("foam map");
            if (game)
            {
                var q = quads;
                int px = G(2 * k.Nx, 8), pz = G(2 * k.Nz, 8), at = 0;
                if (Light != null) Light.Patch(q.Uavs[0]);
                else
                {
                q.High.Clear();
                Run(q.CsTop, G(k.Nx, 8), G(k.Nz, 8), 1, new[] { fluid.Flag.Srv, fluid.Open.Srv }, q.Top.Uav);
                Run(q.CsSplat, G(k.Pool, 256), 1, 1, new[] { fluid.Particles.Srv, q.Top.Srv }, q.High.Uav);
                Run(q.CsPatch, px, pz, 1, new[] { q.High.Srv, q.Top.Srv }, q.Uavs[0]);
                for (int i = 0; i < smooths + 4; i++) { Run(i < smooths ? q.CsSmooth : q.CsFill, px, pz, 1, new[] { q.Srvs[at] }, q.Uavs[1 - at]); at = 1 - at; }
                }
                Run(q.CsSlope, px, pz, 1, new[] { q.Srvs[at], q.Srvs[q.Now] }, q.Uavs[5 - q.Now]);
                q.Now = 5 - q.Now;
                Prepare.Mark("height patch");
                if (levels) Console.WriteLine($"  t={time:0.0} " + q.Levels(at) + "; drawn " + q.Levels(q.Now));
                q.ResetArgs();
                Run(q.CsList, G(k.NumDiffuse, 256), 1, 1, new[] { fluid.Diffuse.Srv }, q.List.Uav, q.ArgsUav);
                if (Light == null) Run(q.CsListWater, G(k.Pool, 256), 1, 1, new[] { fluid.Particles.Srv, q.Top.Srv }, q.List.Uav, q.ArgsUav);
                Prepare.Mark("spray list");
            }
            Prepare.End();
            started = true;
        }

        void March(ShaderResourceView surface)
        {
            const int strip = 96;               // the driver gives up on one dispatch that takes seconds
            for (int y = 0; y < k.H; y += strip)
            {
                k.RowStart = y;
                gpu.SetConstants(cb, ref k);
                Run(csMarch, G(k.W, 8), G(Math.Min(strip, k.H - y), 8), 1, new[] { surface, foamA.Srv }, picture.Uav);
                gpu.Ctx.Flush();
            }
            Draw.Mark("march (4 a pixel)");
        }

        /// <summary>A picture. The camera is given from the hull's place on the calm sea, in the hull's axes (x ahead, y up, z to
        /// starboard).</summary>
        public Image Frame(Vec3 eye, Vec3 target, float fov, string label, bool timed)
        {
            Vec3 World(Vec3 v) => new Vec3(k.HullX + k.BoxCos * v.X - k.BoxSin * v.Z, v.Y, k.HullZ + k.BoxSin * v.X + k.BoxCos * v.Z);
            k.Eye = World(eye);
            k.Fwd = (World(target) - k.Eye).Normalized;
            k.Right = Vec3.Cross(k.Fwd, new Vec3(0, 1, 0)).Normalized;
            k.Up = Vec3.Cross(k.Right, k.Fwd);
            k.TanHalf = (float)Math.Tan(fov * Math.PI / 360);
            k.RowStart = 0;
            gpu.SetConstants(cb, ref k);
            Draw.Begin();
            if (game)
            {
                March(quads.Srvs[quads.Now]);
                quads.Draw(cb, linear, picture.Srv, (int)(k.W / k.SprayDiv), (int)(k.H / k.SprayDiv));
                Draw.Mark("spray quads");
                Run(csCompose, G(w, 8), G(h, 8), 1, new[] { picture.Srv, quads.AccumSrv }, output.Uav);
                Draw.End();
                return Finish(label);
            }
            sum.Clear();
            Run(csSplat, G(k.Pool, 256), 1, 1, new[] { fluid.Particles.Srv, fluid.Flag.Srv }, sum.Uav);
            Draw.Mark("surface: splat");
            int gx = G(k.Fx, 4), gy = G(k.Fy, 4), gz = G(k.Fz, 4), at = 0;
            Run(csField, gx, gy, gz, new[] { sum.Srv, fluid.Flag.Srv }, uav[0]);
            for (int i = 0; i < smooths; i++) { Run(csSmooth, gx, gy, gz, new[] { srv[at] }, uav[1 - at]); at = 1 - at; }
            Draw.Mark("surface: field");
            March(srv[at]);
            accum.Clear();
            Run(csSpray, G(fluid.S.WhitePool, 64), 1, 1, new[] { fluid.Diffuse.Srv, picture.Srv }, accum.Uav);
            Run(csSprayWater, G(k.Pool, 64), 1, 1, new[] { fluid.Particles.Srv, picture.Srv, fluid.Count.Srv }, accum.Uav);
            Draw.Mark("spray");
            Run(csCompose, G(w, 8), G(h, 8), 1, new[] { picture.Srv, accum.Srv }, output.Uav);
            Draw.Mark("compose");
            Draw.End();
            return Finish(label);
        }

        Image Finish(string label)
        {
            var img = new Image(w, h);
            Array.Copy(output.Read<uint>(), img.Px, w * h);
            if (label != null) img.Text(label);
            return img;
        }

        public static readonly Dictionary<string, (Vec3 eye, Vec3 target, float fov)> Views = new Dictionary<string, (Vec3, Vec3, float)>
        {
            ["chase"] = (new Vec3(-30, 9.5f, 15), new Vec3(3, 0, -1), 46),
            ["bow"] = (new Vec3(23, 3.2f, 13), new Vec3(6, 0.6f, 0), 50),
            ["side"] = (new Vec3(2, 2.6f, 21), new Vec3(1, 0.6f, 0), 58),
            ["top"] = (new Vec3(-14, 34, 4), new Vec3(-9, 0, 0), 62),
            // The frigate (80 m, its volume at the bow only)
            ["fbow"] = (new Vec3(66, 6, 30), new Vec3(36, 1.5f, 0), 50),
            ["fside"] = (new Vec3(28, 7, 40), new Vec3(32, 1.5f, 0), 50),
            ["fchase"] = (new Vec3(-4, 17, 30), new Vec3(36, 0, 4), 50),
            ["head"] = (new Vec3(38, 14, 0), new Vec3(6, -1, 0), 40),
            ["stem"] = (new Vec3(20, 8, 13), new Vec3(6, 0, 2), 46),
            ["fhead"] = (new Vec3(110, 34, 0), new Vec3(30, -2, 0), 40),
            ["fstem"] = (new Vec3(66, 22, 34), new Vec3(32, 1, 4), 46),
            ["stop"] = (new Vec3(-10, 15, 19), new Vec3(17, 0, 0), 58),        // the water ahead of a boat that brakes (--stop)
            ["hold"] = (new Vec3(-15, 17, -18), new Vec3(2, -4, 1), 52),       // into the holed ship (--boat hold), and by its hole
            ["breach"] = (new Vec3(-2.5f, 2.2f, -5.5f), new Vec3(6, -3.2f, 5), 68),
            ["over"] = (new Vec3(25, 27, 0), new Vec3(7, 0, 0), 50),
            ["fover"] = (new Vec3(66, 62, 0), new Vec3(30, 0, 0), 50),
            // Small boats, from where the game's scene openboat looks
            ["sbow"] = (new Vec3(17, 5, 10), new Vec3(4, 0.5f, 0), 60),
            ["sdeck"] = (new Vec3(6, 9, 7), new Vec3(0, 0.5f, 0), 60),
            ["sover"] = (new Vec3(17, 18, 0), new Vec3(5, 0, 0), 50),
            ["wake"] = (new Vec3(-5, 5.5f, 1.5f), new Vec3(-32, -1.5f, 0), 62),
        };

        public static void SaveJpeg(Image img, string path)
        {
            using (var bmp = new Bitmap(img.W, img.H, PixelFormat.Format24bppRgb))
            {
                var d = bmp.LockBits(new Rectangle(0, 0, img.W, img.H), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                var row = new byte[d.Stride];
                for (int y = 0; y < img.H; y++)
                {
                    for (int x = 0; x < img.W; x++) { uint c = img.Px[x + y * img.W]; row[3 * x] = (byte)c; row[3 * x + 1] = (byte)(c >> 8); row[3 * x + 2] = (byte)(c >> 16); }
                    Marshal.Copy(row, 0, d.Scan0 + y * d.Stride, d.Stride);
                }
                bmp.UnlockBits(d);
                using (var q = new EncoderParameters(1))
                {
                    q.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 93L);
                    bmp.Save(path, ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg"), q);
                }
            }
        }

        public void Dispose()
        {
            series?.Dispose(); Prepare.Dispose(); Draw.Dispose(); linear.Dispose(); quads?.Dispose();
            for (int i = 0; i < 2; i++) { srv[i].Dispose(); uav[i].Dispose(); tex[i].Dispose(); }
        }
    }
}
