using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRageMath;

namespace FluidBox
{
    /// <summary>
    /// M8 step 7b (D22): water that bursts into the hold of a big ship, as the plugin runs it (HullFluid.cs in a room): the same reading of the
    /// blocks, box, kernels and rate. SurfaceScene draws its moments with the sea's own shaders (--waterline 5).
    /// </summary>
    class BurstScene
    {
        const float Block = 2.5f;
        /// <summary>The sea over the middle of the lowest blocks (m).</summary>
        public const float Sea = 5.75f;

        public sealed class Moment
        {
            public float Time, Calm, Foamy = 1;
            public ShaderResourceView Surface, Foam;
            public DryLevels Levels;
            public Vector3 Level;
            public string Say;
            public FloodSurface[] Flat;         // with a level only
            public ShaderResourceView Patch;    // the sea before the hole
            public VRageMath.Vector4 RingLow, RingHigh;     // of a ship that fell: its wave beyond the box (HullRing.hlsli)
            public ShaderResourceView Bubbles;  // the bubbles in the water (K_SPRAYLIST SOURCE 2)
            public int BubbleCount;
            public ShaderResourceView Drops;    // the spray (SOURCE 0 and 1)
            public int DropCount;
            public HullBox.Lay? From;           // --handover: this box lies where the ship goes under, and took over the water of that one
        }

        public readonly List<Moment> Moments = new List<Moment>();
        /// <summary>The ship's blocks, a few large boxes of them (grid frame, m).</summary>
        public readonly List<BoundingBox> Solids = new List<BoundingBox>();
        public DryVolume Volume;
        public ShaderResourceView Shut;
        public bool Fine;
        BurstRoom room;
        bool gone;
        /// <summary>--wreck S, and that long ago: she has no room any more.</summary>
        public virtual bool Gone => gone;
        protected BurstScene() { }
        /// <summary>A deck over the front of the hold, so that it is dark, and a window beside the hole: a wall that is not drawn.</summary>
        readonly bool roof;
        /// <summary>The hole reaches from under the sea to half a metre over it.</summary>
        readonly bool high;
        /// <summary>Its lower row of blocks is there: a sill 2 m under the sea.</summary>
        readonly bool sill;

        /// <summary>--sink 1: instead the floating ship of the game's scene "sinking", 11 x 5 x 5 blocks with two holds, holed ahead. It goes down as it did there</summary>
        readonly bool sink;
        /// <summary>--rate N: steps a second. The game makes 25 at the most, 19 at 43 fps and as few as 16 (HullBox.StepTime)</summary>
        readonly float rate;
        // By how full its fore hold is: its middle over the sea (m), the bow up (degrees)
        static readonly float[,] Sinks = { { 0, 0, 0 }, { 0.08f, -0.9f, -4 }, { 0.18f, -1.2f, -6 }, { 0.38f, -1.4f, -9 }, { 0.49f, -1.7f, -10 }, { 0.59f, -2.1f, -11 }, { 0.71f, -2.7f, -14 }, { 0.84f, -3.5f, -19 }, { 0.97f, -4.5f, -26 }, { 1, -5.6f, -35 }, { 1.1f, -5.9f, -38 }, { 1.2f, -6.5f, -42 }, { 1.3f, -6.6f, -43 } };
        /// <summary>--heave 0, --pitch 0: without that part of it; --lower M: from the start so much lower (m)</summary>
        static readonly float[] still = { 0, 1, 1 }, lower = { 0, 0, 0 };
        static MatrixD Sunk(double full, in MatrixD world)
        {
            int i = 1;
            while (i < Sinks.GetLength(0) - 1 && full > Sinks[i, 0]) i++;
            double u = MathHelper.Clamp((full - Sinks[i - 1, 0]) / (Sinks[i, 0] - Sinks[i - 1, 0]), 0, 1);
            double Between(int k) => still[k] * (Sinks[i - 1, k] + u * (Sinks[i, k] - Sinks[i - 1, k])) + lower[k];
            var middle = new Vector3D(12.5, 5, 5);
            return MatrixD.CreateTranslation(-middle) * MatrixD.CreateRotationZ(Between(2) * Math.PI / 180) * MatrixD.CreateTranslation(middle + new Vector3D(0, Between(1), 0)) * world;
        }

        /// <summary>17 x 4 x 7 blocks, open above, a bulkhead with a doorway, crates; two blocks of the starboard side are gone.</summary>
        bool Steel(Vector3I p, bool holed)
        {
            // An explosion at its side: a round chunk of wall, floor, rail and what stands near
            if (blast > 0 && holed && (new Vector3(p) - new Vector3(3.5f, 1.5f, 6.3f)).Length() < blast) return false;
            if (sink) return !(holed && p == new Vector3I(8, 2, 0)) && p.X >= 0 && p.X <= 10 && p.Y >= 0 && p.Y <= 4 && p.Z >= 0 && p.Z <= 4 && (p.X == 0 || p.X == 6 || p.X == 10 || p.Y % 4 == 0 || p.Z % 4 == 0);
            if (roof && p.Y == 4 && p.X >= 0 && p.X <= 9 && p.Z >= 0 && p.Z <= 6) return true;
            if (p.X < 0 || p.X > 16 || p.Y < 0 || p.Y > 3 || p.Z < 0 || p.Z > 6) return false;
            if (holed && (p.Y == 1 && !sill || high && p.Y == 2) && p.Z == 6 && (p.X == 3 || p.X == 4)) return false;
            return p.Y == 0 || p.X == 0 || p.X == 16 || p.Z == 0 || p.Z == 6 || p.X == 9 && p.Y < 3 && p.Z != 3 || Crates.Contains(p);
        }
        /// <summary>--blast R: instead of the hole, all blocks within R blocks of a place at that side are gone.</summary>
        float blast;
        /// <summary>The blocks that are left, as few boxes as a greedy search finds.</summary>
        void Rubble(Func<Vector3I, bool> stands)
        {
            Solids.Clear();
            var left = new HashSet<Vector3I>();
            for (int z = 0; z <= 6; z++) for (int y = 0; y <= 3; y++) for (int x = 0; x <= 16; x++) if (stands(new Vector3I(x, y, z))) left.Add(new Vector3I(x, y, z));
            int all = left.Count;
            while (left.Count > 0)
            {
                Vector3I from = Vector3I.Zero, to = Vector3I.Zero; int most = 0;
                foreach (var a in left)
                    foreach (var order in new[] { new Vector3I(0, 1, 2), new Vector3I(0, 2, 1), new Vector3I(1, 0, 2), new Vector3I(1, 2, 0), new Vector3I(2, 0, 1), new Vector3I(2, 1, 0) })
                    {
                        Vector3I hi = a;
                        for (int k = 0; k < 3; k++)
                            while (true)
                            {
                                Vector3I next = hi, low = a; next[order[k]]++; low[order[k]] = next[order[k]];
                                bool full = true;
                                for (int z = low.Z; z <= next.Z && full; z++) for (int y = low.Y; y <= next.Y && full; y++) for (int x = low.X; x <= next.X && full; x++) full = left.Contains(new Vector3I(x, y, z));
                                if (!full) break;
                                hi = next;
                            }
                        int size = (hi - a + 1).Volume();
                        if (size > most) { most = size; from = a; to = hi; }
                    }
                Solid(from.X, to.X, from.Y, to.Y, from.Z, to.Z);
                left.RemoveWhere(p => Vector3I.Min(p, from) == from && Vector3I.Max(p, to) == to);
            }
            Console.WriteLine($"  the blast took {17 * 4 * 7 - Empty() - all} blocks; {Solids.Count} boxes are left");
        }
        int Empty() { int n = 0; for (int z = 0; z <= 6; z++) for (int y = 0; y <= 3; y++) for (int x = 0; x <= 16; x++) if (!Steel(new Vector3I(x, y, z), false)) n++; return n; }
        static readonly Vector3I[] Crates = { new Vector3I(6, 1, 1), new Vector3I(7, 1, 2), new Vector3I(2, 1, 1), new Vector3I(12, 1, 4), new Vector3I(13, 1, 2) };

        void Solid(int x0, int x1, int y0, int y1, int z0, int z1) =>
            Solids.Add(new BoundingBox((new Vector3(x0, y0, z0) - 0.5f) * Block, (new Vector3(x1, y1, z1) + 0.5f) * Block));

        static HullState Ship(HullField field, in MatrixD world) => new HullState(1, 1, field, 0, world, Vector3.Zero, Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
        /// <summary>--turned 1: the box of the ship that goes under lies across the room's.</summary>
        bool turned;
        HullState Sinking(in MatrixD world) => new HullState(1, 1, room.Open, 0, world, Vector3.Zero, Vector3.Zero, turned ? new Vector3I(0, 0, -1) : new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));

        /// <param name="times">s after the hole is made</param>
        /// <param name="levels">instead: the room's water level, so high over the sea (m), and nothing simulated</param>
        public BurstScene(Gpu gpu, Dictionary<string, string> o, float[] times, float[] levels = null)
        {
            high = levels != null || Program.F(o, "high", 0) > 0;
            sill = Program.F(o, "high", 0) > 1;
            sink = Program.F(o, "sink", 0) > 0;
            rate = Program.F(o, "rate", 30);
            still[1] = Program.F(o, "heave", 1); still[2] = Program.F(o, "pitch", 1); lower[1] = -Program.F(o, "lower", 0);
            Fine = Program.F(o, "fine", 0) > 0;
            blast = Program.F(o, "blast", 0);
            roof = Program.F(o, "roof", 0) > 0;
            turned = Program.F(o, "turned", 0) > 0;
            Solid(0, 16, 0, 0, 0, 6);
            Solid(0, 0, 1, 3, 0, 6); Solid(16, 16, 1, 3, 0, 6);
            Solid(1, 15, 1, 3, 0, 0);
            Solid(1, 2, 1, 3, 6, 6); Solid(3, 4, high ? 3 : 2, 3, 6, 6);
            if (sill) Solid(3, 4, 1, 1, 6, 6);
            if (!roof) Solid(5, 15, 1, 3, 6, 6);
            else { Solid(5, 6, 3, 3, 6, 6); Solid(7, 15, 1, 3, 6, 6); Solid(0, 9, 4, 4, 0, 6); }
            Solid(9, 9, 1, 2, 1, 2); Solid(9, 9, 1, 2, 4, 5);
            foreach (var c in Crates) Solid(c.X, c.X, c.Y, c.Y, c.Z, c.Z);
            if (blast > 0) Rubble(p => Steel(p, true));

            Vector3 up = Vector3.Up;
            DryShape Read(bool holed) => DryShape.Read(Vector3I.Zero, sink ? new Vector3I(10, 4, 4) : new Vector3I(16, roof ? 4 : 3, 6), Block, p => Steel(p, holed), (p, q) => Steel(p, holed) || Steel(q, holed));
            var dry = DryVolume.Build(Read(false), up, Sea);
            Volume = DryVolume.Build(Read(true), up, Sea, true, dry);
            var flood = Volume.Flood;
            room = flood?.Burst ?? throw new Exception("the holed ship has no room for a burst");
            var its = flood.Rooms[flood.BurstNumber - Flood.FirstNumber];
            foreach (float level in levels ?? new float[0])
            {
                var m = new Moment { Time = level };
                its.Level = Sea + level;
                m.Flat = flood.Show(up, out m.Levels);
                m.Level = m.Flat.First(x => x.Number == flood.BurstNumber).Middle;
                Moments.Add(m);
            }
            if (levels != null) return;

            // Still, on a flat sea
            var world = MatrixD.Identity;
            const double radius = 60000;
            world.Translation = new Vector3D(0, radius - Sea, 0);
            var water = new WaterSnapshot(1, Vector3D.Zero, radius, 0, 0.04f, 3, 0, 0, Vector3D.Up, Vector3D.Zero, true, true, null, null, null, 1234.5, 0, 60, 1, 1);
            var ship = Ship(room.Open, world);
            var box = new HullBox();
            if (!box.LayOut(ship, room, water, world, Fine, sink)) throw new Exception("too large a room");
            var s = new FluidSettings
            {
                // HullFluid.Allocate, in a room
                Nx = box.Nx, Ny = box.Ny, Nz = box.Nz, Dx = box.Dx, Dt = 1f / rate, Iterations = 8, Omega = 1.7f, ParticleBytes = 48, BandCells = -1, OpenSortEvery = 4, Apron = 1,
                HullRoof = true, SurfaceLevel = true, Boundary = 3, RestLevel = box.Rest, SpongeCells = HullBox.Strip(box.Dx), SpongeRate = 4, White = true,
            };
            float share = Math.Min((float)Math.Pow(s.Dx / 0.5, 3), 1);
            s.KTa = 10 * share; s.KWc = 20 * share; s.KDet = 10 * share;
            var hull = new Hull { Name = "room", Riding = true };
            hull.Use(box, room.Open);
            gpu.FieldMode = true;
            const string f = "HullFluidCS.hlsl";
            if (o.TryGetValue("kernels", out string older)) gpu.Kernels = older;
            var pf = ("PFMT", "48");
            ComputeShader fill = gpu.Compile(f, "K_FILL", pf), swell = gpu.Compile(f, "K_SWELL"), splat = gpu.Compile(f, "K_ROOMSPLAT", pf), toField = gpu.Compile(f, "K_ROOMFIELD"),
                smooth = gpu.Compile(f, "K_ROOMSMOOTH"), blend = gpu.Compile(f, "K_ROOMBLEND"), foamSplat = gpu.Compile(f, "K_FOAMSPLAT"), foam = gpu.Compile(f, "K_FOAM"),
                drops = gpu.Compile(f, "K_SPRAYLIST", ("SOURCE", "0")), flying = gpu.Compile(f, "K_SPRAYLIST", ("SOURCE", "1"), pf);
            ComputeShader top = gpu.Compile(f, "K_TOP"), patchSplat = gpu.Compile(f, "K_PSPLAT", pf), height = gpu.Compile(f, "K_PATCH"), even = gpu.Compile(f, "K_PSMOOTH"),
                fillIn = gpu.Compile(f, "K_PSMOOTH", ("FILL", "1")), steep = older != null ? null : gpu.Compile(f, "K_PSMOOTH", ("STEEP", "1")), slope = gpu.Compile(f, "K_PSLOPE"), patchBlend = gpu.Compile(f, "K_PBLEND");
            var shut = new FieldOnGpu(gpu, room.Shut, s.Nx * s.Nz);
            var open = new FieldOnGpu(gpu, room.Open, s.Nx * s.Nz);
            Shut = shut.Srv;
            gpu.Field = open;
            int pool = (int)(s.Nx * s.Nz * (int)Math.Round(s.RestLevel / s.Dx) * 8 * 1.1f);
            var fluid = new Fluid(gpu, s, new Particle[pool], hull);
            gpu.FieldMode = false;
            var ctx = gpu.Ctx;
            var sum = gpu.Structured<int>(16 * fluid.NumCells);
            var foamSum = gpu.Structured<int>(2 * HullBox.FoamN * HullBox.FoamN);
            var surfaces = Enumerable.Range(0, 5).Select(i => Surface(gpu, s)).ToArray();
            var foams = Enumerable.Range(0, 2).Select(i => Foam(gpu)).ToArray();
            int now = 2, foamNow = 0, patchNow = 2;
            var patches = Enumerable.Range(0, 5).Select(i => Patch(gpu, s)).ToArray();
            GpuBuffer patchTop = gpu.Structured<int>(s.Nx * s.Nz), patchHigh = gpu.Structured<int>(8 * s.Nx * s.Nz);
            foreach (var t in surfaces) ctx.ClearUnorderedAccessView(t.uav, new RawVector4(1, 1, 1, 1));

            void Dispatch(ComputeShader cs, UnorderedAccessView to, ShaderResourceView t0, ShaderResourceView t1, int x, int y, int z)
            {
                var c = ctx.ComputeShader;
                c.Set(cs);
                c.SetConstantBuffer(0, fluid.SimCb); c.SetConstantBuffer(1, fluid.HullCb);
                c.SetShaderResource(0, t0); c.SetShaderResource(1, t1);
                c.SetShaderResource(8, open.Swell.Srv); c.SetShaderResource(9, open.Srv); c.SetShaderResource(10, shut.Srv); c.SetSampler(2, open.Linear);
                c.SetUnorderedAccessView(0, to);
                ctx.Dispatch(x, y, z);
                c.SetUnorderedAccessView(0, null);
                c.SetShaderResource(0, null); c.SetShaderResource(1, null);
            }
            void Over(ComputeShader cs, UnorderedAccessView to, ShaderResourceView t0, ShaderResourceView t1 = null) => Dispatch(cs, to, t0, t1, (2 * s.Nx + 3) / 4, (2 * s.Ny + 3) / 4, (2 * s.Nz + 3) / 4);

            gone = false;
            var runsOut = new BurstTime();
            float faded = 0;            // s since it has run out
            // --handover S: from then on the box of a ship that goes under has that water (HullFluid.PrepareSinking with one to take over). She lies still here,
            // so that all that changes is the box. --band M: with particles only so deep (m; 0: to its floor). --fresh 1: that box starts from the calm sea
            int handAt = (int)Math.Round(Program.F(o, "handover", -1) * rate);
            HullBox.Lay? from_ = null;
            ComputeShader around = null, carry = null, carryWhite = null, carryPatch = null;
            if (handAt > 0)
            {
                gpu.FieldMode = true;
                around = gpu.Compile(f, "K_FILL", pf, ("AROUND", "1")); carry = gpu.Compile(f, "K_CARRY", pf); carryWhite = gpu.Compile(f, "K_CARRY", ("WHITE", "1")); carryPatch = gpu.Compile(f, "K_CARRYPATCH");
                gpu.FieldMode = false;
            }
            void HandOver()
            {
                var was = fluid; var oldPatch = patches[patchNow]; var lay = box.Last;
                bool fresh = Program.F(o, "fresh", 0) > 0;
                ship = Sinking(world);
                if (!box.LayOutSinking(ship, water, world, Fine, lay)) throw new Exception("too large a ship");
                from_ = lay;
                float band = Program.F(o, "band", HullBox.TakenDeep);
                s = new FluidSettings
                {
                    Nx = box.Nx, Ny = box.Ny, Nz = box.Nz, Dx = box.Dx, Dt = s.Dt, Iterations = 8, Omega = 1.7f, ParticleBytes = 48, BandCells = band > 0 ? (int)Math.Round(band / box.Dx) : -1, OpenSortEvery = 4, Apron = 1,
                    HullRoof = true, SurfaceLevel = true, Boundary = 3, RestLevel = box.Rest, SpongeCells = HullBox.Strip(box.Dx), SpongeRate = 4, White = true, KTa = s.KTa, KWc = s.KWc, KDet = s.KDet,
                };
                hull = new Hull { Name = "ship", Riding = true, Placed = true };
                hull.Use(box, room.Open);
                open = new FieldOnGpu(gpu, room.Open, s.Nx * s.Nz);
                gpu.FieldMode = true;
                gpu.Field = open;
                pool = (int)(s.Nx * s.Nz * (band > 0 ? s.BandCells * 1.3f : (int)Math.Round(s.RestLevel / s.Dx) * 1.1f) * 8);
                fluid = new Fluid(gpu, s, new Particle[pool], hull);
                gpu.FieldMode = false;
                patches = Enumerable.Range(0, 5).Select(i => Patch(gpu, s)).ToArray();
                patchTop = gpu.Structured<int>(s.Nx * s.Nz); patchHigh = gpu.Structured<int>(8 * s.Nx * s.Nz);
                box.PlaceSinking(ship, water, world, 0);
                box.Step(ship, water, world, 1234.5, 1 / rate);
                if (!fresh) box.TakeOver(lay);
                fluid.SendConstants();
                gpu.Field = null;
                gpu.Run(swell, fluid.SimCb, (s.Nx * s.Nz + 255) / 256, new GpuBuffer[0], new[] { open.Swell }, fluid.HullCb);
                gpu.Field = open;
                fluid.Particles.Clear(); fluid.Counter.Clear();
                // HullFluid.Start
                gpu.Run(fresh ? fill : around, fluid.SimCb, (pool + 255) / 256, new GpuBuffer[0], new[] { fluid.Particles, fluid.Counter }, fluid.HullCb);
                if (!fresh)
                {
                    gpu.Run(carry, fluid.SimCb, (was.NumParticles + 255) / 256, new[] { was.Particles }, new[] { fluid.Particles, fluid.Counter }, fluid.HullCb);
                    gpu.Run(carryWhite, fluid.SimCb, (s.WhitePool + 255) / 256, new[] { was.Diffuse, was.WCounter }, new[] { fluid.Diffuse, fluid.WCounter }, fluid.HullCb);
                    for (int i = 2; i < 4; i++) Dispatch(carryPatch, patches[i].uav, oldPatch.srv, null, (2 * s.Nx + 7) / 8, (2 * s.Nz + 7) / 8, 1);
                }
                box.TakenOver();
                int brought = was.ReadParticles().Count(p => p.PadP > 0), here = fluid.ReadParticles().Count(p => p.PadP > 0);
                Console.WriteLine($"  the box of a ship that goes under takes over: {lay.Nx} x {lay.Nz} columns, now {s.Nx} x {s.Ny} x {s.Nz} cells of {s.Dx} m, {brought} particles were there, {here} are here now, {fluid.Counter.Read<int>()[0]} counted, {pool} slots");
            }
            // The sea over the old box's place: how much of it is missing (m3), its lowest point and how much it moved since the last step there
            float[] lastSeen = null;
            void Sea_(int n)
            {
                var lay = from_ ?? box.Last;
                var h = SinkScene.Heights(gpu, patches[patchNow].texture);
                var seen = new List<float>();
                for (float z = 3.25f; z < lay.Nz * lay.Dx - 3; z += 0.5f) for (float x = 3.25f; x < lay.Nx * lay.Dx - 3; x += 0.5f)
                {
                    var d = lay.Corner + lay.X * x + lay.Z * z - box.Corner;
                    int i = (int)(Vector3D.Dot(d, box.X) / s.Dx * 2), j = (int)(Vector3D.Dot(d, box.Z) / s.Dx * 2);
                    seen.Add(h[j * 2 * s.Nx + i]);
                }
                string moved = "";
                if (lastSeen != null) moved = $", moved by {seen.Zip(lastSeen, (a, b) => Math.Abs(a - b)).Max():0.00} m at the most, {seen.Zip(lastSeen, (a, b) => Math.Abs(a - b)).Average():0.000} on average";
                lastSeen = seen.ToArray();
                Console.WriteLine($"    {n / rate,5:0.00} s: {-seen.Sum() * 0.25f,5:0} m3 missing, the sea from {seen.Min():0.00} to {seen.Max():+0.00;-0.00} m{moved}; {fluid.WCounter.Read<int>()[0]} drops, foam and bubbles made");
            }
            void FoamPicture(int n)
            {
                float[] seen = SinkScene.Heights(gpu, foams[foamNow].texture, 2), h = SinkScene.Heights(gpu, patches[patchNow].texture);
                int size = HullBox.FoamN;
                double inside = 0, edge = 0; int nIn = 0, nEdge = 0;
                var picture = new byte[size * size];
                for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
                {
                    float v = seen[y * size + x];
                    // Back to box metres, as K_FOAM
                    float tu = x + 0.5f - box.H.FoamBoxU.Z, tv = y + 0.5f - box.H.FoamBoxV.Z;
                    float bx = (box.H.FoamBoxU.X * tu + box.H.FoamBoxV.X * tv) * box.FoamTexel * box.FoamTexel, bz = (box.H.FoamBoxU.Y * tu + box.H.FoamBoxV.Y * tv) * box.FoamTexel * box.FoamTexel;
                    float side = Math.Min(Math.Min(bx, s.Nx * s.Dx - bx), Math.Min(bz, s.Nz * s.Dx - bz));
                    if (side > 2) { inside += v; nIn++; }
                    if (side > 0 && side < 1) { edge += v; nEdge++; }
                    picture[y * size + x] = (byte)(255 * Math.Min(1, Math.Max(0, v)));
                }
                using (var file = System.IO.File.Create(System.IO.Path.Combine("tools/fluidbox/out", $"foam-{(int)Math.Round(n * 10 / rate):000}.pgm")))
                {
                    var head = System.Text.Encoding.ASCII.GetBytes($"P5 {size} {size} 255\n");
                    file.Write(head, 0, head.Length); file.Write(picture, 0, picture.Length);
                }
                Console.WriteLine($"    {n / rate,5:0.0} s: foam {inside / nIn:0.00} on average, {edge / nEdge:0.00} in the last metre before the box's edge; the sea from {h.Min():0.00} to {h.Max():+0.00;-0.00} m");
            }
            // --calmlevel M: with --calm, the level it calms to stands so high over the sea (m), as after minutes of flooding
            float calmLevel = Program.F(o, "calmlevel", -99);
            BurstState State(float calm)
            {
                Vector3 level = its.Surface(up, flood.Cell).Middle;
                if (calm > 0 && calmLevel > -99) level.Y = Sea + calmLevel;
                return new BurstState { Ship = ship, Room = room, Number = gone ? 0 : flood.BurstNumber, Level = level, Calm = calm };
            }
            box.Place(ship, room, water, world);
            box.Step(ship, water, world, 1234.5, 1 / rate);
            box.SetRoom(State(0), water, world, 1234.5);
            box.PlaceFoam(0);
            // The calm sea, with the room still shut
            fluid.SendConstants();
            gpu.Field = null;
            gpu.Run(swell, fluid.SimCb, (s.Nx * s.Nz + 255) / 256, new GpuBuffer[0], new[] { open.Swell }, fluid.HullCb);
            gpu.Run(swell, fluid.SimCb, (s.Nx * s.Nz + 255) / 256, new GpuBuffer[0], new[] { shut.Swell }, fluid.HullCb);
            gpu.Field = shut;
            gpu.Run(fill, fluid.SimCb, (pool + 255) / 256, new GpuBuffer[0], new[] { fluid.Particles, fluid.Counter }, fluid.HullCb);
            gpu.Field = open;
            int before = Count(fluid.ReadParticles(), box, s, out int inWall, out _);
            Console.WriteLine($"  a ship of 42 x 17 m, room {room.RoomLow} to {room.RoomHigh}, box {s.Nx} x {s.Ny} x {s.Nz} cells of {s.Dx} m, {pool} particle slots; {before} particles in the room at the start, {inWall} in its walls");

            // What flies in the room, for the spray
            const int most = 16384;
            var list = gpu.StructuredStride(36, most, null);
            var args = new SharpDX.Direct3D11.Buffer(gpu.Device, new BufferDescription(16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.DrawIndirectArguments, 0));
            var argsUav = new UnorderedAccessView(gpu.Device, args, new UnorderedAccessViewDescription
                { Format = Format.R32_UInt, Dimension = UnorderedAccessViewDimension.Buffer, Buffer = new UnorderedAccessViewDescription.BufferResource { ElementCount = 4 } });
            var argsRead = new SharpDX.Direct3D11.Buffer(gpu.Device, new BufferDescription(16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0));
            var noTop = gpu.Structured<int>(s.Nx * s.Nz);
            int[] Spray()
            {
                var c = ctx.ComputeShader;
                ctx.ClearUnorderedAccessView(argsUav, new RawInt4(0, 0, 0, 0));
                var made = new int[2];
                for (int source = 0; source < 2; source++)
                {
                    c.SetUnorderedAccessView(1, argsUav);
                    c.SetShaderResource(2, source == 1 ? fluid.Count.Srv : null);
                    Dispatch(source == 0 ? drops : flying, list.Uav, source == 0 ? fluid.Diffuse.Srv : fluid.Particles.Srv, source == 0 ? null : noTop.Srv, ((source == 0 ? s.WhitePool : fluid.NumParticles) + 255) / 256, 1, 1);
                    c.SetUnorderedAccessView(1, null);
                    c.SetShaderResource(2, null);
                    ctx.CopyResource(args, argsRead);
                    ctx.MapSubresource(argsRead, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None, out var stream);
                    var n = new int[4]; stream.ReadRange(n, 0, 4); ctx.UnmapSubresource(argsRead, 0);
                    made[source] = Math.Max(n[0], n[1]);
                    if (Program.F(o, "say", 0) > 0) Console.WriteLine("    spray arguments " + string.Join(" ", n));
                }
                return made;
            }

            StageTimer stepping = new StageTimer(gpu), drawing = new StageTimer(gpu);
            // --until S: runs on that long, to see what it costs with the ship nearly full
            float until = Program.F(o, "until", 0);
            int steps = (int)Math.Round(Math.Max(times.Max(), until) * rate);
            var last = new Dictionary<string, double>();
            var from = world;
            // --further S: the ship of --sink 1 goes on for so long once its hold is full, and calms as where the sea closes over it (BurstTime.Next, hurry)
            float further = Program.F(o, "further", 0), past = 0;
            if (sink) { steps = (int)(rate * Program.F(o, "seconds", 40)); times = new float[0]; }
            // --wreck S: after so long all that stands on her floor ahead of the first 5 m is gone, and the simulation runs out (BurstRoom.Wreck)
            int wreckAt = (int)Math.Round(Program.F(o, "wreck", -1) * rate);
            for (int n = 1; n <= steps; n++)
            {
                if (n == wreckAt)
                {
                    bool Left(Vector3I p) => Steel(p, true) && (p.Y == 0 || p.X < 3);
                    room = BurstRoom.Wreck(DryShape.Read(Vector3I.Zero, new Vector3I(16, 3, 6), Block, Left, (p, q) => Left(p) || Left(q)), null, room);
                    gone = true;
                    runsOut.Start();
                    Rubble(Left);
                    ship = Ship(room.Open, world);
                    hull.Use(box, room.Open);
                    box.Place(ship, room, water, world);
                    box.Step(ship, water, world, 1234.5, 1 / rate);
                    box.SetRoom(State(0), water, world, 1234.5);
                    fluid.SendConstants();
                    open = new FieldOnGpu(gpu, room.Open, s.Nx * s.Nz);
                    gpu.Field = null;
                    gpu.Run(swell, fluid.SimCb, (s.Nx * s.Nz + 255) / 256, new GpuBuffer[0], new[] { open.Swell }, fluid.HullCb);
                    gpu.Field = open;
                }
                if (sink)
                {
                    if (its.Water > 0.985 * its.Total && (past += s.Dt) > further) break;
                    // Where it lies a step later, and how it moves there
                    var next = Sunk(its.Water / its.Total + past / 12, from);
                    var turn = MatrixD.Transpose(world.GetOrientation()) * next.GetOrientation();
                    ship = new HullState(1, 1, room.Open, 0, next, (Vector3)((next.Translation - world.Translation) * rate), (Vector3)(new Vector3D(0, 0, Math.Atan2(turn.M12, turn.M11)) * rate), new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
                    world = next;
                    box.Place(ship, room, water, world);
                    box.Step(ship, water, world, 1234.5, 1 / rate);
                    box.SetRoom(State(0), water, world, 1234.5);
                    if (n % (int)rate == 1)
                    {
                        var back = MatrixD.Transpose(world.GetOrientation());
                        int within = 0; float lowest = 99, side = 99;
                        var packed = new Dictionary<int, int>(); double through = 0; int inHole = 0, over = 0;
                        foreach (var p in fluid.ReadParticles())
                        {
                            if (p.PadP <= 0) continue;
                            var at = (Vector3)Vector3D.TransformNormal(box.Corner + box.X * (p.X * s.Dx) + box.Y * (p.Y * s.Dx) + box.Z * (p.Z * s.Dx) - world.Translation, back);
                            if (Math.Abs(at.X - 20) < 2.5f && at.Y > 6.7f && at.Y < 8 && at.Z > 1.25f && at.Z < 2.75f) over++;     // against the wall over the hole
                            if (Vector3.Min(at, room.RoomLow) == room.RoomLow && Vector3.Max(at, room.RoomHigh) == room.RoomHigh)
                            {
                                within++;
                                int c = (int)p.X + s.Nx * ((int)p.Y + s.Ny * (int)p.Z);
                                packed[c] = packed.TryGetValue(c, out int k) ? k + 1 : 1;
                            }
                            // In the hole's middle metre: how fast it goes in, and how tightly it is packed
                            if (at.X > 18.75f && at.X < 21.25f && at.Y > 3.75f && at.Y < 6.25f && at.Z > -0.5f && at.Z < 0.5f) { inHole++; through += Vector3D.Dot(box.X * p.Vx + box.Y * p.Vy + box.Z * p.Vz, world.Backward); }
                        }
                        double loose = packed.Values.Sum(k => Math.Min(k, 8));
                        Console.WriteLine($"      not packed {loose * s.Dx * s.Dx * s.Dx / 8:0} m3; most in a cell {(packed.Count > 0 ? packed.Values.Max() : 0)}; in the hole {inHole / (6.25 / s.Dx / s.Dx / s.Dx):0.0} to a cell at {through / Math.Max(inHole, 1):0.0} m/s: {through * s.Dx * s.Dx * s.Dx / 8:0} m3/s; against the wall over it {over * s.Dx * s.Dx * s.Dx / 8:0.0} m3 of 9.8");
                        for (int i = 0; i < 8; i++)
                        {
                            var c = Vector3D.Transform(new Vector3D((i & 1) == 0 ? room.RoomLow.X : room.RoomHigh.X, (i & 2) == 0 ? room.RoomLow.Y : room.RoomHigh.Y, (i & 4) == 0 ? room.RoomLow.Z : room.RoomHigh.Z), world) - box.Corner;
                            float x = (float)Vector3D.Dot(c, box.X), z = (float)Vector3D.Dot(c, box.Z);
                            lowest = Math.Min(lowest, (float)Vector3D.Dot(c, box.Y));
                            side = Math.Min(side, Math.Min(Math.Min(x, s.Nx * s.Dx - x), Math.Min(z, s.Nz * s.Dx - z)));
                        }
                        float full = s.Dx * s.Dx * s.Dx / 8;
                        Console.WriteLine($"  {n / rate,4:0.0} s: simulated {within * full,4:0} m3, by hand {its.Water,4:0} of {its.Total:0}; the hold's lowest corner {lowest,5:0.0} m over the box's floor, its nearest {side:0.0} m from a side (strip {HullBox.Strip(s.Dx) * s.Dx:0.0})");
                        if (its.Water > 0.985 * its.Total && further <= 0) break;
                    }
                }
                if (n == handAt) HandOver();
                if (from_ != null)
                {
                    box.PlaceSinking(ship, water, world, s.Dt);
                    box.Step(ship, water, world, 1234.5, 1 / rate);
                }
                else if (gone && runsOut.Running) runsOut.Wreck(1, 10, s.Dt);
                else if (gone) faded += s.Dt;
                box.PlaceFoam(s.Dt);
                fluid.Step(stepping);
                drawing.Begin();
                if (from_ != null) goto noRoom;
                sum.Clear();
                Dispatch(splat, sum.Uav, fluid.Particles.Srv, fluid.Flag.Srv, (fluid.NumParticles + 255) / 256, 1, 1);
                drawing.Mark("splat");
                Over(toField, surfaces[0].uav, sum.Srv, fluid.Flag.Srv);
                drawing.Mark("field");
                Over(smooth, surfaces[1].uav, surfaces[0].srv);
                Over(smooth, surfaces[5 - now].uav, surfaces[1].srv);
                now = 5 - now;
                drawing.Mark("smooth");
                noRoom:
                // HullFluid.MakePatch
                void Flat(ComputeShader cs, UnorderedAccessView to, ShaderResourceView t0, ShaderResourceView t1 = null) => Dispatch(cs, to, t0, t1, (2 * s.Nx + 7) / 8, (2 * s.Nz + 7) / 8, 1);
                patchHigh.Clear();
                Dispatch(top, patchTop.Uav, fluid.Flag.Srv, fluid.Open.Srv, (s.Nx + 7) / 8, (s.Nz + 7) / 8, 1);
                Dispatch(patchSplat, patchHigh.Uav, fluid.Particles.Srv, patchTop.Srv, (fluid.NumParticles + 255) / 256, 1, 1);
                Flat(height, patches[0].uav, patchHigh.Srv, patchTop.Srv);
                int at_ = 0;
                for (int i = 0; i < 6; i++, at_ = 1 - at_) Flat(i < 2 ? even : fillIn, patches[1 - at_].uav, patches[at_].srv);
                if (steep != null && gone) { Flat(steep, patches[1 - at_].uav, patches[at_].srv); at_ = 1 - at_; }
                Flat(slope, patches[5 - patchNow].uav, patches[at_].srv, patches[patchNow].srv);
                patchNow = 5 - patchNow;
                drawing.Mark("patch");
                // Each frame, not each step
                box.H.PatchParams = new Vector4(1, 1, s.Dt, 0);
                if (from_ == null) box.SetRoom(State(past > 0 ? Math.Min(past / 1.25f, 1) : runsOut.Calm), water, world, 1234.5);
                fluid.SendConstants();
                Flat(patchBlend, patches[4].uav, patches[5 - patchNow].srv, patches[patchNow].srv);
                if (from_ == null)
                {
                    ctx.ComputeShader.SetShaderResource(2, patches[4].srv);
                    Over(blend, surfaces[4].uav, surfaces[5 - now].srv, surfaces[now].srv);
                    ctx.ComputeShader.SetShaderResource(2, null);
                }
                if (handAt > steps && n % 15 == 0 || handAt > 0 && (n >= handAt - 4 && n < handAt + 8 || n % 15 == 0 && n > handAt - 30)) Sea_(n);
                drawing.Mark("each frame");
                if (faded > 0) goto still;      // the map stays as it is and fades (HullFluid.FadeFoam)
                foamSum.Clear();
                Dispatch(foamSplat, foamSum.Uav, fluid.Diffuse.Srv, null, (s.WhitePool + 255) / 256, 1, 1);
                Dispatch(foam, foams[1 - foamNow].uav, foamSum.Srv, foams[foamNow].srv, HullBox.FoamN / 8, HullBox.FoamN / 8, 1);
                foamNow = 1 - foamNow;
                still:
                drawing.Mark("foam");
                drawing.End();
                // --map 1: twice a second the foam in the box as seen from above, 0 to 1, a row of the map per line of a picture (out/foam-<tenths of s>.pgm), and how much there is
                // --boil S: at that time foam all over the box's sea, as in the game once (filmsinking, 2026-12-29): it must not end at the box's edge as if cut off
                if (n == (int)Math.Round(Program.F(o, "boil", -1) * rate))
                {
                    var white = new float[8 * fluid.Diffuse.Count];
                    var random = new Random(5);
                    for (int i = 0; i < fluid.Diffuse.Count; i++)
                    {
                        white[8 * i] = (float)random.NextDouble() * s.Nx; white[8 * i + 1] = s.RestLevel / s.Dx - 0.1f; white[8 * i + 2] = (float)random.NextDouble() * s.Nz; white[8 * i + 3] = 4;
                        white[8 * i + 7] = 1;       // foam
                    }
                    gpu.Ctx.UpdateSubresource(white, fluid.Diffuse.Buffer);
                }
                if (Program.F(o, "map", 0) > 0 && n % (int)(rate / 2) == 0) FoamPicture(n);
                flood.Run(s.Dt, sink ? Vector3.Dot(up, its.Door) - (float)(Vector3D.Transform((Vector3D)its.Door, world).Length() - radius) : Sea);
                if (until > 0 && n % 120 == 0)
                {
                    string Since(StageTimer t) => string.Join(", ", t.Order.Select(x => { last.TryGetValue(x, out double was); last[x] = t.TotalMs[x]; return $"{x} {(last[x] - was) / 120:0.00}"; }));
                    int there = Count(fluid.ReadParticles(), box, s, out _, out float fast), wet = 0;
                    var flags = fluid.Flag.Read<int>();
                    double high = 0; int columns = 0;
                    for (int z = 0; z < s.Nz; z++) for (int x = 0; x < s.Nx; x++)
                    {
                        int run = 0; bool inside = false;
                        for (int y = 0; y < s.Ny; y++)
                        {
                            var at = (Vector3)(box.Corner + box.X * ((x + 0.5) * s.Dx) + box.Y * ((y + 0.5) * s.Dx) + box.Z * ((z + 0.5) * s.Dx) - new Vector3D(0, 60000 - Sea, 0));
                            if (Vector3.Min(at, room.RoomLow) != room.RoomLow || Vector3.Max(at, room.RoomHigh) != room.RoomHigh || room.Open.At(at) < 0) continue;
                            inside = true;
                            if (flags[x + s.Nx * (y + s.Ny * z)] > 0) run++;
                        }
                        if (inside) { columns++; high += run * s.Dx; wet += run; }
                    }
                    float m3 = s.Dx * s.Dx * s.Dx;
                    Console.WriteLine($"  after {n / rate:0} s: {there * m3 / 8:0} m3 of particles take up {wet * m3:0} m3, {high / columns:0.00} m deep; by hand {its.Water:0} m3, {its.Surface(up, flood.Cell).Middle.Y - room.RoomLow.Y:0.00} m; fastest {fast:0} m/s");
                    Console.WriteLine($"  {n / rate - 4:0} to {n / rate:0} s: {Since(stepping)}; surface: {Since(drawing)}");
                }

                if (wreckAt > 0 && n >= wreckAt - 15 && n <= wreckAt + 165 && (n - wreckAt) % 15 == 0)
                {
                    var all = fluid.ReadParticles();
                    int there = Count(all, box, s, out int stuck, out float fast);
                    var wild = all.Where(p => p.PadP > 0).Select(p => Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy + p.Vz * p.Vz)).OrderByDescending(v => v).Skip(200).First();
                    Console.WriteLine($"    {(n - wreckAt) / rate,4:0.0} s after the hull went: {there * s.Dx * s.Dx * s.Dx / 8,4:0} m3 where the room was, {all.Count(p => p.PadP > 0)} particles, {stuck} in a wall, fastest {fast:0.0} m/s, all but 200 under {wild:0.0}");
                }
                foreach (float at in times.Where(x => (int)Math.Round(x * rate) == n))
                {
                    var parts = fluid.ReadParticles();
                    int there = Count(parts, box, s, out inWall, out float fastest);
                    float cell = s.Dx * s.Dx * s.Dx / 8;
                    var m = new Moment { Time = at, Level = its.Surface(up, flood.Cell).Middle };
                    flood.Show(up, out m.Levels);
                    float calm = from_ != null ? 0 : gone ? faded > 0 ? 1 : runsOut.Calm : Program.F(o, "calm", 0);
                    m.From = from_;
                    m.Foamy = (float)Math.Exp(-faded / 7);
                    box.H.PatchParams = new Vector4(1, 1 - calm, s.Dt, 0);
                    if (from_ == null) box.SetRoom(State(calm), water, world, 1234.5);
                    fluid.SendConstants();
                    var kept = from_ != null ? surfaces[4] : Surface(gpu, s);
                    var keptPatch = Patch(gpu, s);
                    Dispatch(patchBlend, keptPatch.uav, patches[5 - patchNow].srv, patches[patchNow].srv, (2 * s.Nx + 7) / 8, (2 * s.Nz + 7) / 8, 1);
                    if (from_ == null)
                    {
                        ctx.ComputeShader.SetShaderResource(2, keptPatch.srv);
                        Over(blend, kept.uav, surfaces[5 - now].srv, surfaces[now].srv);
                        ctx.ComputeShader.SetShaderResource(2, null);
                        box.SetRoom(State(0), water, world, 1234.5);
                    }
                    m.Surface = kept.srv;
                    m.Calm = calm;
                    var keptFoam = Foam(gpu);
                    ctx.CopyResource(foams[foamNow].texture, keptFoam.texture);
                    m.Foam = keptFoam.srv;
                    m.Patch = keptPatch.srv;
                    ListBubbles(gpu, fluid, open, keptFoam.srv, m);
                    if (Program.F(o, "profile", 0) > 0)
                    {
                        Profile(patches[patchNow].texture, box, s);
                        // And how high its loose particles stand there: the highest of each half metre with four of them or more over the one below
                        foreach (float beside in new[] { -4f, 0f, 2.5f })
                        {
                            string high = "";
                            for (float z = 12; z < 24; z += 0.5f)
                            {
                                var here = parts.Where(p => p.PadP > 0).Select(p => (Vector3)(box.Corner + box.X * (p.X * s.Dx) + box.Y * (p.Y * s.Dx) + box.Z * (p.Z * s.Dx) - new Vector3D(0, 60000 - Sea, 0)))
                                    .Where(p => Math.Abs(p.X - 8.75f - beside) < 0.5f && Math.Abs(p.Z - z) < 0.25f).Select(p => p.Y).OrderByDescending(y => y).ToList();
                                high += here.Count < 5 ? "      -" : $"{here[4] - Sea,7:0.00}";
                            }
                            Console.WriteLine($"      particles, {beside} m beside, from 12 m on {high}");
                        }
                    }
                    var spray = Spray();
                    m.Say = $"after {at} s: {there * cell:0} m3 in the room, by hand {its.Water:0} of {its.Total:0}; {parts.Count(p => p.PadP > 0)} particles in all, {inWall} in a wall, fastest {fastest:0.0} m/s; {fluid.WCounter.Read<int>()[0]} drops, foam and bubbles made; spray list {spray[0]}, with loose water {spray[1]}";
                    Console.WriteLine("  " + m.Say);
                    if (Program.F(o, "stages", 0) > 0) Console.WriteLine("    so far: " + Short(stepping) + "; surface: " + Short(drawing));
                    Moments.Add(m);
                }
            }
            Console.WriteLine("  each step: " + Short(stepping));
            Console.WriteLine("  its surface: " + Short(drawing));
            gpu.Field = null;
        }

        /// <summary>As HullFluid.ListBubbles: the bubbles and foam of this moment, in a list of their own.</summary>
        protected static void ListBubbles(Gpu gpu, Fluid fluid, FieldOnGpu its, ShaderResourceView foam, Moment m)
        {
            m.BubbleCount = List(gpu, fluid, its, 32768, out m.Bubbles, "bubbles and flecks of foam under water", ("2", fluid.Diffuse, foam, null));     // BUBBLES_MOST
        }

        /// <summary>As HullFluid.ListSpray: the drops, and the water itself where it flies.</summary>
        protected static void ListSpray(Gpu gpu, Fluid fluid, FieldOnGpu its, ShaderResourceView top, Moment m)
        {
            m.DropCount = List(gpu, fluid, its, 32768, out m.Drops, "drops of spray", ("0", fluid.Diffuse, null, null), ("1", fluid.Particles, top, fluid.Count.Srv));     // SPRAY_MOST
        }

        static int List(Gpu gpu, Fluid fluid, FieldOnGpu its, int most, out ShaderResourceView srv, string what, params (string source, GpuBuffer from, ShaderResourceView t1, ShaderResourceView t2)[] of)
        {
            bool was = gpu.FieldMode;
            gpu.FieldMode = true;
            var kernels = of.Select(x => x.source == "1" ? gpu.Compile("HullFluidCS.hlsl", "K_SPRAYLIST", ("SOURCE", x.source), ("PFMT", "48")) : gpu.Compile("HullFluidCS.hlsl", "K_SPRAYLIST", ("SOURCE", x.source))).ToArray();
            gpu.FieldMode = was;
            var c = gpu.Ctx.ComputeShader;
            var list = gpu.StructuredStride(36, most, null);
            using (var args = new SharpDX.Direct3D11.Buffer(gpu.Device, new BufferDescription(16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.DrawIndirectArguments, 0)))
            using (var argsUav = new UnorderedAccessView(gpu.Device, args, new UnorderedAccessViewDescription
                { Format = Format.R32_UInt, Dimension = UnorderedAccessViewDimension.Buffer, Buffer = new UnorderedAccessViewDescription.BufferResource { ElementCount = 4 } }))
            using (var read = new SharpDX.Direct3D11.Buffer(gpu.Device, new BufferDescription(16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            {
                gpu.Ctx.ClearUnorderedAccessView(argsUav, new RawInt4(0, 0, 0, 0));
                for (int i = 0; i < of.Length; i++)
                {
                    c.Set(kernels[i]);
                    c.SetConstantBuffer(0, fluid.SimCb); c.SetConstantBuffer(1, fluid.HullCb);
                    c.SetShaderResource(0, of[i].from.Srv); c.SetShaderResource(1, of[i].t1); c.SetShaderResource(2, of[i].t2); c.SetShaderResource(8, its.Swell.Srv); c.SetShaderResource(9, its.Srv); c.SetSampler(2, its.Linear);
                    c.SetUnorderedAccessView(0, list.Uav); c.SetUnorderedAccessView(1, argsUav);
                    gpu.Ctx.Dispatch(((of[i].source == "1" ? fluid.NumParticles : of[i].from.Count) + 255) / 256, 1, 1);
                    c.SetUnorderedAccessView(0, null); c.SetUnorderedAccessView(1, null);
                    c.SetShaderResource(0, null); c.SetShaderResource(1, null); c.SetShaderResource(2, null);
                }
                gpu.Ctx.CopyResource(args, read);
                gpu.Ctx.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None, out var stream);
                var n = new int[4]; stream.ReadRange(n, 0, 4); gpu.Ctx.UnmapSubresource(read, 0);
                srv = list.Srv;
                Console.WriteLine($"    {n[1]} {what}" + (n[1] > most ? $", {most} drawn" : ""));
                return Math.Min(n[1], most);
            }
        }

        protected static string Short(StageTimer t) => string.Join(", ", t.Order.Select(x => $"{x} {t.TotalMs[x] / t.Frames:0.00}")) + $": {t.Order.Sum(x => t.TotalMs[x]) / t.Frames:0.00} ms";

        /// <summary>Particles in the room, those more than a quarter of a metre deep in steel.</summary>
        int Count(Particle[] parts, HullBox box, FluidSettings s, out int inWall, out float fastest)
        {
            int n = 0;
            inWall = 0; fastest = 0;
            foreach (var p in parts)
            {
                if (p.PadP <= 0) continue;
                // The box lies along the ship, which is not turned
                var at = (Vector3)(box.Corner + box.X * (p.X * s.Dx) + box.Y * (p.Y * s.Dx) + box.Z * (p.Z * s.Dx) - new Vector3D(0, 60000 - Sea, 0));
                if (room.Open.At(at) < -0.25f) inWall++;
                if (Vector3.Min(at, room.RoomLow) == room.RoomLow && Vector3.Max(at, room.RoomHigh) == room.RoomHigh) n++;
                fastest = Math.Max(fastest, (float)Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy + p.Vz * p.Vz));
            }
            return n;
        }

        /// <summary>What the sea's shaders are told of it, the ship lying at world.</summary>
        public virtual HullConstants Constants(Moment m, WaterSnapshot water, in MatrixD world, Vector3D camera)
        {
            var box = new HullBox();
            var ship = Ship(room.Open, world);
            if (!box.LayOut(ship, room, water, world, Fine, sink) || !box.Place(ship, room, water, world)) throw new Exception("no box");
            box.Step(ship, water, world, water.WaveTimer);
            box.PlaceFoam(0);
            if (m.From != null)
            {
                // The foam map moves with the box by whole texels: the same way here as there
                ship = Sinking(world);
                if (!box.LayOutSinking(ship, water, world, Fine, box.Last)) throw new Exception("no box");
                box.PlaceSinking(ship, water, world, 0);
                box.Step(ship, water, world, water.WaveTimer);
                box.PlaceFoam(1 / rate);
                box.H.RoomPlane = Vector4.Zero;
                box.SetView(camera);
                box.H.FoamParams.X = 1;
                box.H.PatchParams = new Vector4(1, 1, 1 / rate, 0);
                return box.H;
            }
            box.SetRoom(new BurstState { Ship = ship, Room = room, Number = gone ? 0 : Volume.Flood.BurstNumber, Level = m.Level, Calm = m.Calm }, water, world, water.WaveTimer);
            if (gone) box.H.RoomPlane = Vector4.Zero;       // as HullFluid.BindView
            box.SetView(camera);
            box.H.FoamParams.X = m.Foamy;
            box.H.PatchParams = new Vector4(1, m.Patch != null ? 1 - m.Calm : 0, 1 / rate, 0);
            return box.H;
        }

        static (Texture3D texture, ShaderResourceView srv, UnorderedAccessView uav) Surface(Gpu gpu, FluidSettings s)
        {
            var t = new Texture3D(gpu.Device, new Texture3DDescription
            {
                Width = 2 * s.Nx, Height = 2 * s.Ny, Depth = 2 * s.Nz, MipLevels = 1, Format = Format.R16_Float, Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            });
            return (t, new ShaderResourceView(gpu.Device, t), new UnorderedAccessView(gpu.Device, t));
        }

        protected static (Texture2D texture, ShaderResourceView srv, UnorderedAccessView uav) Foam(Gpu gpu) => Map(gpu, HullBox.FoamN, HullBox.FoamN, Format.R16G16_Float);
        /// <summary>--profile 1: the sea's height straight out from the hole's middle and 2.5 m beside it (m): the simulation's, and as it is drawn.</summary>
        static void Profile(Texture2D patch, ClientPlugin.Render.HullBox box, FluidSettings s)
        {
            var d = patch.Description;
            var copy = d;
            copy.Usage = ResourceUsage.Staging; copy.BindFlags = BindFlags.None; copy.CpuAccessFlags = CpuAccessFlags.Read;
            var ctx = patch.Device.ImmediateContext;
            using (var t = new Texture2D(patch.Device, copy))
            {
                ctx.CopyResource(patch, t);
                var map = ctx.MapSubresource(t, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                foreach (float beside in new[] { -4f, 0f, 2.5f })
                {
                    string real = "", drawn = "";
                    for (float z = 14; z < 24; z += 0.5f)
                    {
                        Vector3D p = new Vector3D(8.75 + beside, 0, z) + new Vector3D(0, 60000 - Sea, 0) - box.Corner;
                        int x = (int)(Vector3D.Dot(p, box.X) / s.Dx * 2), y = (int)(Vector3D.Dot(p, box.Z) / s.Dx * 2);
                        if (x < 0 || y < 0 || x >= d.Width || y >= d.Height) break;
                        IntPtr at = map.DataPointer + y * map.RowPitch + x * 8;
                        float Value(int i)      // of half precision
                        {
                            int h = System.Runtime.InteropServices.Marshal.ReadInt16(at, 2 * i), e = h >> 10 & 31;
                            return (h < 0 ? -1 : 1) * (e == 0 ? (h & 1023) / 1024f / 16384 : (1 + (h & 1023) / 1024f) * (float)Math.Pow(2, e - 15));
                        }
                        real += $"{Value(3),7:0.00}"; drawn += $"{Value(0),7:0.00}";
                    }
                    Console.WriteLine($"    {beside} m beside the middle, from 14 m on (the wall is 13.75 to 16.25), each 0.5 m\n      simulated {real}\n      drawn     {drawn}");
                }
                ctx.UnmapSubresource(t, 0);
            }
        }

        protected static (Texture2D texture, ShaderResourceView srv, UnorderedAccessView uav) Patch(Gpu gpu, FluidSettings s) => Map(gpu, 2 * s.Nx, 2 * s.Nz, Format.R16G16B16A16_Float);
        protected static (Texture2D texture, ShaderResourceView srv, UnorderedAccessView uav) Map(Gpu gpu, int width, int height, Format format)
        {
            var t = new Texture2D(gpu.Device, new Texture2DDescription
            {
                Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = format, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            });
            var uav = new UnorderedAccessView(gpu.Device, t);
            gpu.Ctx.ClearUnorderedAccessView(uav, new RawVector4(0, 0, 0, 0));
            return (t, new ShaderResourceView(gpu.Device, t), uav);
        }
    }
}
