using System;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace FluidBox
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Particle
    {
        public float X, Y, Z, PadP;
        public float Vx, Vy, Vz, PadV;
        public float Cxx, Cxy, Cxz, PadCx;
        public float Cyx, Cyy, Cyz, PadCy;
        public float Czx, Czy, Czz, PadCz;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SimConstants
    {
        public int Nx, Ny, Nz, NumParticles;
        public int OffU, OffV, OffW, NumFaces;
        public float Dx, Dt, Gravity, Omega;
        public float PPC, RestY;
        public int NumKeys, NumTiles;
        public int TilesX, TilesY, TilesZ, Frame;
        public int Boundary, SpongeCells;
        public float SpongeRate, BandY;
        public int MovePending, CullAbove, LooseCount, SeedLimit;
        public float AccCos, AccSin, AccTx, AccTz;
        // P5: white water.
        public int NumDiffuse, WPad0, WPad1, WPad2;
        public float KTa, KWc, KDet, Spread;
        public float TaMin, TaMax, WcMin, WcMax;
        public float KMin, KMax, LifeMin, LifeMax;
        public float SprayDrag, BubbleRise, BubbleDrag, Ageing;
        public float PhiSpray, PhiBubble, PhiPad0, PhiPad1;
    }

    public enum Solver { Jacobi, Sor }

    /// <summary>How particles go to the grid: one global atomic per particle and face, or tiles summed in group-shared
    /// memory after a counting sort by tile.</summary>
    public enum P2GMode { Atomic, Tile }

    public sealed class FluidSettings
    {
        public int Nx = 120, Ny = 14, Nz = 56;
        public float Dx = 0.5f;
        public float Dt = 1f / 60;
        public float Gravity = 9.81f;
        public Solver Solver = Solver.Sor;
        public int Iterations = 20;      // Jacobi iterations, or SOR red+black sweeps
        public float Omega = 1.7f;
        public float DensityFix;         // unused since P3 (the density fix is removed)
        public int PPC = 8;
        public P2GMode P2G = P2GMode.Tile;
        public int SortEvery = 8;        // Tile: sort the particles every N steps (every step when a side is open)
        // P4: open boundaries. Bit 1: the four sides are open sea; bit 2: the floor is open (deep, calm water below).
        public int Boundary;
        public float RestLevel;          // the calm sea's level (m from the floor)
        public int SpongeCells = 6;      // the band along open sides that is damped and refilled
        public float SpongeRate = 4;     // 1/s at the edge
        public float PoolScale = 1;      // the particle pool's size over the particles seeded at the start
        // P6, cost cuts (defaults: as before P6, except the exact ones: the fused move, the static hull's faces and
        // the packed pressure, which give the same water).
        public int ParticleBytes = 80;   // 80, or 48 (the APIC matrix in half floats)
        public int BandCells;            // narrow band: particles only down to this many cells under the calm level (0: full depth, -1: too, with the band's kernels)
        public int OpenSortEvery = 1;    // open sides: sort every N steps (the tile windows follow the box between sorts)
        public int Apron;                // tile window margin in x and z (cells), for particles drifting between sorts
        public int CullAbove;            // the sort keeps at most this many particles per cell (0: no cull)
        public bool FuseMove = true;     // apply the box move in the sort or grid to particles, not in a pass of its own
        public bool PackedPressure = true;   // pressure from per-cell packed coefficients, red-black on half the threads
        public bool HullRoof;             // empty cells right under the hull, away from open air, are water (K_FLUIDMARK ROOF)
        public bool SurfaceLevel;         // the air next to the water gets its pressure from the top cell's fill (K_DIVERGENCE SURFQ)
        // P5: white water (secondary particles after Ihmsen et al. 2012). Rates are new secondary particles per water
        // particle and second; the clamps are Ihmsen's tau_min, tau_max.
        public bool White;
        public int WhitePool = 1 << 18;  // the ring pool (a power of two)
        // Set on the boat at 10 m/s from the potentials' percentiles (P5, progress log).
        public float KTa = 10, KWc = 20, KDet = 10, Spread = 0.1f;
        public float TaMin = 10, TaMax = 30, WcMin = 0.2f, WcMax = 1;
        public float KMin = 5, KMax = 30, LifeMin = 0.5f, LifeMax = 5;
        public float SprayVt = 8, BubbleRise = 0.3f, BubbleDrag = 10, Ageing = 0.25f;   // spray's terminal speed (m/s)
        public float PhiSpray = 0.2f, PhiBubble = 0.8f;
    }

    /// <summary>APIC water in a closed box (P2), with a moving hull (P3). One Step = one 60 Hz simulation step on the GPU.</summary>
    public sealed class Fluid
    {
        public readonly FluidSettings S;
        readonly Gpu gpu;
        public readonly int NumCells, NumFaces, NumParticles;
        readonly int offV, offW;
        readonly Buffer cb;
        SimConstants k;

        public GpuBuffer Particles, Sorted, Counter;
        public readonly GpuBuffer KeyCount, KeyStart, BlockSum, BlockStart, Cursor;
        public readonly int NumKeys, NumTiles;
        int stepCount;
        public readonly GpuBuffer Mom, Wt, Count, Vel, Valid, Vel2, Valid2, Div, P, P2, Open, Flag, Coef, VelDeep;
        // P5: white water. CellV: cell velocity and water fraction; CellN: surface normal; Diffuse: the secondary
        // particles (ring pool, 32 bytes each); WCounter: [0] emitted so far, [1] died leaving, [2] died in the hull;
        // Pot: the potentials per cell, written when WantPot is set (statistics).
        public readonly GpuBuffer CellV, CellN, Diffuse, WCounter, Pot;
        public bool WantPot;
        public readonly Hull Hull;
        readonly Buffer hullCb;
        readonly ComputeShader csP2G, csP2GLoose, csNormalize, csDivergence, csResidual, csJacobi, csSorRed, csSorBlack,
            csSorPRed, csSorPBlack, csGradient, csExtrap, csG2P, csSortCount, csScan1, csScan2, csScan3, csScatter,
            csP2GTile, csSolid, csMark, csSortTotal, csMarkTail, csTransform, csSeed, csDeepAdvect,
            csWhitePhi, csWhiteNormal, csWhiteEmit, csWhiteEmitPot, csDiffuse;

        // P6: the hull's pose when K_SOLID last ran (its faces only change when it moves in the box); the box's moves
        // since the last sort, composed (x' = R x + t, cells); refills since the last sort.
        int solidPrims = -1;
        float solidX = float.NaN, solidY, solidZ, solidYaw;
        double accCos = 1, accSin, accTx, accTz;
        int seedsSinceSort;
        readonly int loosePerStep;

        public Fluid(Gpu gpu, FluidSettings s, Particle[] particles, Hull hull = null)
        {
            this.gpu = gpu;
            S = s;
            Hull = hull ?? new Hull();
            NumCells = s.Nx * s.Ny * s.Nz;
            offV = (s.Nx + 1) * s.Ny * s.Nz;
            offW = offV + s.Nx * (s.Ny + 1) * s.Nz;
            NumFaces = offW + s.Nx * s.Ny * (s.Nz + 1);
            // The pool: the seeded particles (alive, Pos.w = 1), then dead slots for the refill to use.
            NumParticles = (int)Math.Ceiling(particles.Length * Math.Max(1, s.PoolScale));
            var pool = new Particle[NumParticles];
            for (int i = 0; i < particles.Length; i++) { pool[i] = particles[i]; pool[i].PadP = 1; }
            if (s.ParticleBytes != 80 && s.ParticleBytes != 48) throw new Exception("--pbytes is 80 or 48");
            var packed = PackParticles(pool, s.ParticleBytes);
            Particles = gpu.StructuredStride(s.ParticleBytes, NumParticles, packed);
            Counter = gpu.Structured(8, new[] { particles.Length, 0, 0, 0, 0, 0, 0, 0 });
            Sorted = gpu.StructuredStride(s.ParticleBytes, NumParticles, null);
            int tx = (s.Nx + 3) / 4, ty = (s.Ny + 3) / 4, tz = (s.Nz + 3) / 4;
            NumTiles = tx * ty * tz;
            NumKeys = NumTiles * 64;
            // The sort's prefix sum has two levels of 1024: with more keys the water silently vanished (P7)
            if (NumKeys > 1024 * 1024) throw new Exception($"the box has {NumKeys} sort keys, the sort takes 1048576: make the box smaller or the cells larger");
            KeyCount = gpu.Structured<int>(NumKeys);
            KeyStart = gpu.Structured<int>(NumKeys);
            Cursor = gpu.Structured<int>(NumKeys);
            BlockSum = gpu.Structured<int>(1024);
            BlockStart = gpu.Structured<int>(1024);
            Mom = gpu.Structured<int>(NumFaces);
            Wt = gpu.Structured<int>(NumFaces);
            Count = gpu.Structured<int>(NumCells);
            Vel = gpu.Structured<float>(NumFaces);
            Valid = gpu.Structured<int>(NumFaces);
            Vel2 = gpu.Structured<float>(NumFaces);
            Valid2 = gpu.Structured<int>(NumFaces);
            Div = gpu.Structured<float>(NumCells);
            P = gpu.Structured<float>(NumCells);
            P2 = gpu.Structured<float>(NumCells);
            Open = gpu.Structured<float>(NumFaces);
            Flag = gpu.Structured<int>(NumCells);
            Coef = gpu.StructuredStride(16, NumCells, null);
            VelDeep = gpu.Structured<float>(NumFaces);

            const string f = "HullFluidCS.hlsl";
            var pf = ("PFMT", s.ParticleBytes.ToString());
            var ap = ("APRON", s.Apron.ToString());
            csP2G = gpu.Compile(f, "K_P2G", pf);
            csP2GLoose = gpu.Compile(f, "K_P2G", pf, ("LOOSE", "1"));
            csNormalize = s.BandCells != 0 ? gpu.Compile(f, "K_NORMALIZE", ("BAND", "1")) : gpu.Compile(f, "K_NORMALIZE");
            if (s.SurfaceLevel && !s.PackedPressure) throw new Exception("--surf needs --packedp 1");
            csDivergence = s.SurfaceLevel ? gpu.Compile(f, "K_DIVERGENCE", ("PACKED", "1"), ("SURFQ", "1"))
                : s.PackedPressure ? gpu.Compile(f, "K_DIVERGENCE", ("PACKED", "1")) : gpu.Compile(f, "K_DIVERGENCE");
            csResidual = gpu.Compile(f, "K_DIVERGENCE", ("RESIDUAL", "1"));
            csJacobi = gpu.Compile(f, "K_JACOBI");
            csSorRed = gpu.Compile(f, "K_SOR", ("PARITY", "0"));
            csSorBlack = gpu.Compile(f, "K_SOR", ("PARITY", "1"));
            csSorPRed = gpu.Compile(f, "K_SORP", ("PARITY", "0"));
            csSorPBlack = gpu.Compile(f, "K_SORP", ("PARITY", "1"));
            csGradient = s.SurfaceLevel ? gpu.Compile(f, "K_GRADIENT", ("SURFQ", "1")) : gpu.Compile(f, "K_GRADIENT");
            csExtrap = gpu.Compile(f, "K_EXTRAP");
            csG2P = gpu.Compile(f, "K_G2P", pf);
            csSortCount = gpu.Compile(f, "K_SORTCOUNT", pf);
            csScan1 = gpu.Compile(f, "K_SCAN1");
            csScan2 = gpu.Compile(f, "K_SCAN2");
            csScan3 = gpu.Compile(f, "K_SCAN3");
            csScatter = gpu.Compile(f, "K_SCATTER", pf);
            csP2GTile = gpu.Compile(f, "K_P2G_TILE", pf, ap);
            csSolid = gpu.Compile(f, "K_SOLID");
            csMark = s.HullRoof ? gpu.Compile(f, "K_FLUIDMARK", ("ROOF", "1")) : gpu.Compile(f, "K_FLUIDMARK");
            csSortTotal = gpu.Compile(f, "K_SORTTOTAL");
            csMarkTail = gpu.Compile(f, "K_MARKTAIL", pf);
            csTransform = gpu.Compile(f, "K_TRANSFORM", pf);
            csSeed = gpu.Compile(f, "K_SEED", pf);
            csDeepAdvect = gpu.Compile(f, "K_DEEPADVECT");
            hullCb = gpu.ConstantsBytes(Hull.Field != null ? Marshal.SizeOf(typeof(ClientPlugin.Render.HullConstants)) : Hull.ConstantFloats * 4);
            if (s.White)
            {
                if ((s.WhitePool & (s.WhitePool - 1)) != 0) throw new Exception("--whitepool must be a power of two");
                CellV = gpu.StructuredStride(16, NumCells, null);
                CellN = gpu.StructuredStride(16, NumCells, null);
                Pot = gpu.StructuredStride(16, NumCells, null);
                Diffuse = gpu.StructuredStride(32, s.WhitePool, null);
                WCounter = gpu.Structured<int>(8);
                csWhitePhi = gpu.Compile(f, "K_WHITEPHI");
                csWhiteNormal = gpu.Compile(f, "K_WHITENORMAL");
                csWhiteEmit = gpu.Compile(f, "K_WHITEEMIT");
                csWhiteEmitPot = gpu.Compile(f, "K_WHITEEMIT", ("POT", "1"));
                csDiffuse = gpu.Compile(f, "K_DIFFUSE");
            }

            // Refills per step can be at most about a layer of cells along the sides (the box moves under a cell a
            // step) and a part of the band's bottom row: the atomic pass for them is sized from that, with room.
            loosePerStep = s.PPC * (s.Ny * (s.Nx + s.Nz) + s.Nx * s.Nz / 2);

            cb = gpu.Constants<SimConstants>();
            k = new SimConstants
            {
                Nx = s.Nx, Ny = s.Ny, Nz = s.Nz, NumParticles = NumParticles,
                OffU = 0, OffV = offV, OffW = offW, NumFaces = NumFaces,
                Dx = s.Dx, Dt = s.Dt, Gravity = s.Gravity, Omega = s.Omega,
                PPC = s.PPC, RestY = s.RestLevel / s.Dx,
                NumKeys = NumKeys, NumTiles = NumTiles, TilesX = tx, TilesY = ty, TilesZ = tz,
                Boundary = s.Boundary, SpongeCells = s.SpongeCells, SpongeRate = s.SpongeRate,
                BandY = BandBottom > 0 ? BandBottom : -1e9f,
                CullAbove = s.CullAbove, SeedLimit = int.MaxValue,
                AccCos = 1,
                NumDiffuse = s.White ? s.WhitePool : 0,
                KTa = s.KTa, KWc = s.KWc, KDet = s.KDet, Spread = s.Spread,
                TaMin = s.TaMin, TaMax = s.TaMax, WcMin = s.WcMin, WcMax = s.WcMax,
                KMin = s.KMin, KMax = s.KMax, LifeMin = s.LifeMin, LifeMax = s.LifeMax,
                SprayDrag = s.SprayVt, BubbleRise = s.BubbleRise, BubbleDrag = s.BubbleDrag, Ageing = s.Ageing,
                PhiSpray = s.PhiSpray, PhiBubble = s.PhiBubble,
            };
            gpu.SetConstants(cb, ref k);
        }

        /// <summary>The narrow band's bottom row (cells), or 0 when particles fill the whole depth.</summary>
        public int BandBottom => S.BandCells > 0 ? Math.Max(0, (int)Math.Round(S.RestLevel / S.Dx) - S.BandCells) : 0;

        static int Groups(int n) => (n + 255) / 256;

        void Run(ComputeShader cs, int groups, GpuBuffer[] srvs, GpuBuffer[] uavs) => gpu.Run(cs, cb, groups, srvs, uavs, hullCb);

        public Buffer SimCb => cb;
        public Buffer HullCb => hullCb;
        /// <summary>For a kernel outside a step.</summary>
        public void SendConstants()
        {
            gpu.Ctx.UpdateSubresource(Hull.Constants(), hullCb);
            SetK();
        }

        void SetK() => gpu.SetConstants(cb, ref k);

        /// <summary>A step of the light water (LightWater.cs) in place of this one's: its number and the constants.</summary>
        public void CountStep() { k.Frame = stepCount++; k.MovePending = 0; SendConstants(); }

        /// <summary>One step. The hull's state (position, velocity) is what it is at the end of the step: the caller
        /// moves it first.</summary>
        public void Step(StageTimer t = null)
        {
            t?.Begin();
            bool openSides = S.Boundary != 0;
            bool sort = S.P2G == P2GMode.Tile &&
                        stepCount % Math.Max(1, openSides ? S.OpenSortEvery : S.SortEvery) == 0;
            if (Hull.Moved)
            {
                // Compose this step's move into the moves since the last sort: x'' = R1 (R0 x + t0) + t1.
                double c1 = Hull.MoveCos, s1 = Hull.MoveSin;
                double nc = c1 * accCos - s1 * accSin, ns = s1 * accCos + c1 * accSin;
                double ntx = c1 * accTx - s1 * accTz + Hull.MoveTx, ntz = s1 * accTx + c1 * accTz + Hull.MoveTz;
                accCos = nc; accSin = ns; accTx = ntx; accTz = ntz;
            }
            k.Frame = stepCount;
            k.MovePending = Hull.Moved && S.FuseMove ? 1 : 0;
            k.AccCos = (float)accCos; k.AccSin = (float)accSin; k.AccTx = (float)accTx; k.AccTz = (float)accTz;
            k.LooseCount = sort ? 0 : loosePerStep * seedsSinceSort;
            bool everyStep = S.P2G == P2GMode.Tile && Math.Max(1, openSides ? S.OpenSortEvery : S.SortEvery) == 1;
            k.SeedLimit = everyStep ? int.MaxValue : loosePerStep * (sort ? 1 : seedsSinceSort + 1);
            gpu.Ctx.UpdateSubresource(Hull.Constants(), hullCb);
            if (Hull.Moved && !S.FuseMove)
            {
                k.MovePending = 1;
                SetK();
                Run(csTransform, Groups(NumParticles), new GpuBuffer[0], new[] { Particles, Counter });
                k.MovePending = 0;
                t?.Mark("move box");
            }
            SetK();
            if (Hull.Riding || float.IsNaN(solidX) || Hull.Prims.Count != solidPrims || Hull.X != solidX || Hull.Y != solidY || Hull.Z != solidZ || Hull.Yaw != solidYaw)
            {
                Run(csSolid, Groups(NumFaces), new GpuBuffer[0], new[] { Open });
                solidPrims = Hull.Prims.Count;      // a plate of it may break out
                solidX = Hull.X; solidY = Hull.Y; solidZ = Hull.Z; solidYaw = Hull.Yaw;
                t?.Mark("solid");
            }

            if (sort)
            {
                KeyCount.Clear();
                Cursor.Clear();
                Run(csSortCount, Groups(NumParticles), new[] { Particles }, new[] { KeyCount, Counter });
                Run(csScan1, (NumKeys + 1023) / 1024, new[] { KeyCount }, new[] { KeyStart, BlockSum });
                Run(csScan2, 1, new[] { BlockSum }, new[] { BlockStart });
                Run(csScan3, Groups(NumKeys), new[] { BlockStart }, new[] { KeyStart });
                Run(csScatter, Groups(NumParticles), new[] { Particles, KeyStart }, new[] { Cursor, Sorted });
                Run(csSortTotal, 1, new[] { KeyStart, KeyCount }, new[] { Counter });
                Run(csMarkTail, Groups(NumParticles), new GpuBuffer[0], new[] { Counter, Sorted });
                (Particles, Sorted) = (Sorted, Particles);
                // The particles are in the new box now, and the tile windows start again from the sort.
                k.MovePending = 0;
                accCos = 1; accSin = accTx = accTz = 0;
                k.AccCos = 1; k.AccSin = k.AccTx = k.AccTz = 0;
                seedsSinceSort = 0;
                SetK();
                t?.Mark("sort");
            }
            stepCount++;

            if (S.BandCells != 0)
            {
                // Before Vel is overwritten: the grid's own velocity under the band, carried into this step.
                Run(csDeepAdvect, Groups(NumFaces), new[] { Vel }, new[] { VelDeep });
                t?.Mark("deep grid");
            }

            Mom.Clear();
            Wt.Clear();
            Count.Clear();
            if (S.P2G == P2GMode.Tile)
            {
                Run(csP2GTile, NumTiles, new[] { Particles, KeyStart, Counter }, new[] { Mom, Wt, Count });
                if (k.LooseCount > 0)
                    Run(csP2GLoose, Groups(k.LooseCount), new[] { Particles, Counter }, new[] { Mom, Wt, Count });
            }
            else
                Run(csP2G, Groups(NumParticles), new[] { Particles }, new[] { Mom, Wt, Count });
            Run(csMark, Groups(NumCells), new[] { Count, Open }, new[] { Flag });
            t?.Mark("p2g");

            Run(csNormalize, Groups(NumFaces), S.BandCells != 0 ? new[] { Mom, Wt, Open, VelDeep } : new[] { Mom, Wt, Open },
                new[] { Vel, Valid });
            Run(csDivergence, Groups(NumCells), S.SurfaceLevel ? new[] { Vel, Flag, Open, Count } : new[] { Vel, Flag, Open }, new[] { S.PackedPressure ? Coef : Div, P });
            t?.Mark("grid+div");

            var p = P;
            if (S.Solver == Solver.Jacobi)
            {
                if (S.PackedPressure) throw new Exception("Jacobi needs --packedp 0");
                var q = P2;
                for (int i = 0; i < S.Iterations; i++)
                {
                    Run(csJacobi, Groups(NumCells), new[] { Div, Flag, Open, p }, new[] { q });
                    (p, q) = (q, p);
                }
            }
            else if (S.PackedPressure)
            {
                int half = Groups((S.Nx + 1) / 2 * S.Ny * S.Nz);
                for (int i = 0; i < S.Iterations; i++)
                {
                    Run(csSorPRed, half, new[] { Coef }, new[] { P });
                    Run(csSorPBlack, half, new[] { Coef }, new[] { P });
                }
            }
            else
            {
                for (int i = 0; i < S.Iterations; i++)
                {
                    Run(csSorRed, Groups(NumCells), new[] { Div, Flag, Open }, new[] { P });
                    Run(csSorBlack, Groups(NumCells), new[] { Div, Flag, Open }, new[] { P });
                }
            }
            t?.Mark("pressure");

            Run(csGradient, Groups(NumFaces), new[] { p, Flag, Open }, new[] { Vel, Valid });
            Run(csExtrap, Groups(NumFaces), new[] { Vel, Valid }, new[] { Vel2, Valid2 });
            Run(csExtrap, Groups(NumFaces), new[] { Vel2, Valid2 }, new[] { Vel, Valid });
            t?.Mark("grad+extrap");

            Run(csG2P, Groups(NumParticles), new[] { Vel }, new[] { Particles, Counter });
            t?.Mark("g2p");
            if (S.Boundary != 0 || S.BandCells > 0)
            {
                Run(csSeed, Groups(NumCells), new[] { Count, Vel }, new[] { Counter, Particles });
                seedsSinceSort++;
                t?.Mark("refill");
            }
            if (S.White)
            {
                // P5: white water on this step's grid. The secondary particles move before the new ones are added.
                Run(csWhitePhi, Groups(NumCells), new[] { Count, Flag, Vel, Open }, new[] { CellV });
                Run(csWhiteNormal, Groups(NumCells), new[] { CellV }, new[] { CellN });
                t?.Mark("white cells");
                Run(csDiffuse, Groups(S.WhitePool), new[] { CellV, Vel, Open }, new[] { Diffuse, WCounter });
                t?.Mark("white move");
                if (WantPot)
                    Run(csWhiteEmitPot, Groups(NumCells), new[] { CellV, CellN, Vel, Count, Open }, new[] { Diffuse, WCounter, Pot });
                else
                    Run(csWhiteEmit, Groups(NumCells), new[] { CellV, CellN, Vel, Count, Open }, new[] { Diffuse, WCounter });
                t?.Mark("white emit");
            }
            t?.End();

            // Jacobi with an odd count ends in P2: keep the warm start in P.
            if (S.Solver == Solver.Jacobi && !ReferenceEquals(p, P))
                gpu.Ctx.CopyResource(p.Buffer, P.Buffer);
        }

        /// <summary>Divergence left after the last step's solve, per cell (1/s); air cells 0.</summary>
        public float[] Residual()
        {
            Run(csResidual, Groups(NumCells), new[] { Vel, Flag, Open }, new[] { Div });
            return Div.Read<float>();
        }

        public int CellIndex(int i, int j, int kk) => i + S.Nx * (j + S.Ny * kk);

        /// <summary>The particle pool, unpacked from its stored format.</summary>
        public Particle[] ReadParticles()
        {
            if (S.ParticleBytes == 80) return Particles.Read<Particle>();
            var w = Particles.Read<uint>();
            var o = new Particle[NumParticles];
            for (int i = 0; i < NumParticles; i++)
            {
                int b = i * 12;
                o[i].X = F(w[b]); o[i].Y = F(w[b + 1]); o[i].Z = F(w[b + 2]); o[i].PadP = F(w[b + 3]);
                o[i].Vx = F(w[b + 4]); o[i].Vy = F(w[b + 5]); o[i].Vz = F(w[b + 6]);
                o[i].Cxx = Half(w[b + 7]); o[i].Cxy = Half(w[b + 7] >> 16);
                o[i].Cxz = Half(w[b + 8]); o[i].Cyx = Half(w[b + 8] >> 16);
                o[i].Cyy = Half(w[b + 9]); o[i].Cyz = Half(w[b + 9] >> 16);
                o[i].Czx = Half(w[b + 10]); o[i].Czy = Half(w[b + 10] >> 16);
                o[i].Czz = Half(w[b + 11]);
            }
            return o;
        }

        static float F(uint u) => BitConverter.ToSingle(BitConverter.GetBytes(u), 0);
        static uint U(float f) => BitConverter.ToUInt32(BitConverter.GetBytes(f), 0);

        static float Half(uint h)
        {
            h &= 0xffff;
            int sign = (h & 0x8000) != 0 ? -1 : 1;
            int e = (int)((h >> 10) & 31), m = (int)(h & 1023);
            if (e == 0) return sign * m * (float)Math.Pow(2, -24);
            if (e == 31) return m == 0 ? sign * float.PositiveInfinity : float.NaN;
            return sign * (1 + m / 1024f) * (float)Math.Pow(2, e - 15);
        }

        /// <summary>The particles in the stored format (48 bytes: the APIC matrix in half floats; seeded at rest, so the
        /// matrix must be 0 here).</summary>
        static Array PackParticles(Particle[] p, int bytes)
        {
            if (bytes == 80) return p;
            var w = new uint[p.Length * 12];
            for (int i = 0; i < p.Length; i++)
            {
                var q = p[i];
                if (q.Cxx != 0 || q.Cxy != 0 || q.Cxz != 0 || q.Cyx != 0 || q.Cyy != 0 || q.Cyz != 0 || q.Czx != 0 || q.Czy != 0 || q.Czz != 0)
                    throw new Exception("48-byte particles are seeded with no affine part");
                int b = i * 12;
                w[b] = U(q.X); w[b + 1] = U(q.Y); w[b + 2] = U(q.Z); w[b + 3] = U(q.PadP);
                w[b + 4] = U(q.Vx); w[b + 5] = U(q.Vy); w[b + 6] = U(q.Vz);
            }
            return w;
        }
    }
}
