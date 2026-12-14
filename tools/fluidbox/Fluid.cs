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
        public float SpongeRate, Pad0;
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
        public readonly GpuBuffer Mom, Wt, Count, Vel, Valid, Vel2, Valid2, Div, P, P2, Open, SolidVel, Flag;
        public readonly Hull Hull;
        readonly Buffer hullCb;
        readonly ComputeShader csP2G, csNormalize, csDivergence, csResidual, csJacobi, csSorRed, csSorBlack, csGradient,
            csExtrap, csG2P, csSortCount, csScan1, csScan2, csScan3, csScatter, csP2GTile, csSolid, csMark, csSortTotal, csMarkTail, csTransform, csSeed;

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
            Particles = gpu.Structured(NumParticles, pool);
            Counter = gpu.Structured(4, new[] { particles.Length, 0, 0, 0 });
            Sorted = gpu.Structured<Particle>(NumParticles);
            int tx = (s.Nx + 3) / 4, ty = (s.Ny + 3) / 4, tz = (s.Nz + 3) / 4;
            NumTiles = tx * ty * tz;
            NumKeys = NumTiles * 64;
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
            SolidVel = gpu.Structured<float>(NumFaces);
            Flag = gpu.Structured<int>(NumCells);

            const string f = "Fluid.hlsl";
            csP2G = gpu.Compile(f, "K_P2G");
            csNormalize = gpu.Compile(f, "K_NORMALIZE");
            csDivergence = gpu.Compile(f, "K_DIVERGENCE");
            csResidual = gpu.Compile(f, "K_DIVERGENCE", ("RESIDUAL", "1"));
            csJacobi = gpu.Compile(f, "K_JACOBI");
            csSorRed = gpu.Compile(f, "K_SOR", ("PARITY", "0"));
            csSorBlack = gpu.Compile(f, "K_SOR", ("PARITY", "1"));
            csGradient = gpu.Compile(f, "K_GRADIENT");
            csExtrap = gpu.Compile(f, "K_EXTRAP");
            csG2P = gpu.Compile(f, "K_G2P");
            csSortCount = gpu.Compile(f, "K_SORTCOUNT");
            csScan1 = gpu.Compile(f, "K_SCAN1");
            csScan2 = gpu.Compile(f, "K_SCAN2");
            csScan3 = gpu.Compile(f, "K_SCAN3");
            csScatter = gpu.Compile(f, "K_SCATTER");
            csP2GTile = gpu.Compile(f, "K_P2G_TILE");
            csSolid = gpu.Compile(f, "K_SOLID");
            csMark = gpu.Compile(f, "K_FLUIDMARK");
            csSortTotal = gpu.Compile(f, "K_SORTTOTAL");
            csMarkTail = gpu.Compile(f, "K_MARKTAIL");
            csTransform = gpu.Compile(f, "K_TRANSFORM");
            csSeed = gpu.Compile(f, "K_SEED");
            hullCb = gpu.ConstantsBytes(Hull.ConstantFloats * 4);

            cb = gpu.Constants<SimConstants>();
            k = new SimConstants
            {
                Nx = s.Nx, Ny = s.Ny, Nz = s.Nz, NumParticles = NumParticles,
                OffU = 0, OffV = offV, OffW = offW, NumFaces = NumFaces,
                Dx = s.Dx, Dt = s.Dt, Gravity = s.Gravity, Omega = s.Omega,
                PPC = s.PPC, RestY = s.RestLevel / s.Dx,
                NumKeys = NumKeys, NumTiles = NumTiles, TilesX = tx, TilesY = ty, TilesZ = tz,
                Boundary = s.Boundary, SpongeCells = s.SpongeCells, SpongeRate = s.SpongeRate,
            };
            gpu.SetConstants(cb, ref k);
        }

        static int Groups(int n) => (n + 255) / 256;

        void Run(ComputeShader cs, int groups, GpuBuffer[] srvs, GpuBuffer[] uavs) => gpu.Run(cs, cb, groups, srvs, uavs, hullCb);

        /// <summary>One step. The hull's state (position, velocity) is what it is at the end of the step: the caller
        /// moves it first.</summary>
        public void Step(StageTimer t = null)
        {
            t?.Begin();
            k.Frame = stepCount;
            gpu.SetConstants(cb, ref k);
            gpu.Ctx.UpdateSubresource(Hull.Constants(), hullCb);
            if (Hull.Moved)
            {
                Run(csTransform, Groups(NumParticles), new GpuBuffer[0], new[] { Particles, Counter });
                t?.Mark("move box");
            }
            Run(csSolid, Groups(NumFaces), new GpuBuffer[0], new[] { Open, SolidVel });
            t?.Mark("solid");

            if (S.P2G == P2GMode.Tile && (S.Boundary != 0 || stepCount % Math.Max(1, S.SortEvery) == 0))
            {
                KeyCount.Clear();
                Cursor.Clear();
                Run(csSortCount, Groups(NumParticles), new[] { Particles }, new[] { KeyCount });
                Run(csScan1, (NumKeys + 1023) / 1024, new[] { KeyCount }, new[] { KeyStart, BlockSum });
                Run(csScan2, 1, new[] { BlockSum }, new[] { BlockStart });
                Run(csScan3, Groups(NumKeys), new[] { BlockStart }, new[] { KeyStart });
                Run(csScatter, Groups(NumParticles), new[] { Particles, KeyStart }, new[] { Cursor, Sorted });
                Run(csSortTotal, 1, new[] { KeyStart, KeyCount }, new[] { Counter });
                Run(csMarkTail, Groups(NumParticles), new GpuBuffer[0], new[] { Counter, Sorted });
                (Particles, Sorted) = (Sorted, Particles);
                t?.Mark("sort");
            }
            stepCount++;

            Mom.Clear();
            Wt.Clear();
            Count.Clear();
            if (S.P2G == P2GMode.Tile)
                Run(csP2GTile, NumTiles, new[] { Particles, KeyStart }, new[] { Mom, Wt, Count });
            else
                Run(csP2G, Groups(NumParticles), new[] { Particles }, new[] { Mom, Wt, Count });
            Run(csMark, Groups(NumCells), new[] { Count, Open }, new[] { Flag });
            t?.Mark("p2g");

            Run(csNormalize, Groups(NumFaces), new[] { Mom, Wt, Open, SolidVel }, new[] { Vel, Valid });
            Run(csDivergence, Groups(NumCells), new[] { Vel, Flag, Open, SolidVel }, new[] { Div, P });
            t?.Mark("grid+div");

            var p = P;
            if (S.Solver == Solver.Jacobi)
            {
                var q = P2;
                for (int i = 0; i < S.Iterations; i++)
                {
                    Run(csJacobi, Groups(NumCells), new[] { Div, Flag, Open, p }, new[] { q });
                    (p, q) = (q, p);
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

            Run(csGradient, Groups(NumFaces), new[] { p, Flag, Open, SolidVel }, new[] { Vel, Valid });
            Run(csExtrap, Groups(NumFaces), new[] { Vel, Valid }, new[] { Vel2, Valid2 });
            Run(csExtrap, Groups(NumFaces), new[] { Vel2, Valid2 }, new[] { Vel, Valid });
            t?.Mark("grad+extrap");

            Run(csG2P, Groups(NumParticles), new[] { Vel }, new[] { Particles, Counter });
            t?.Mark("g2p");
            if (S.Boundary != 0)
            {
                Run(csSeed, Groups(NumCells), new[] { Count }, new[] { Counter, Particles });
                t?.Mark("refill");
            }
            t?.End();

            // Jacobi with an odd count ends in P2: keep the warm start in P.
            if (S.Solver == Solver.Jacobi && !ReferenceEquals(p, P))
                gpu.Ctx.CopyResource(p.Buffer, P.Buffer);
        }

        /// <summary>Divergence left after the last step's solve, per cell (1/s); air cells 0.</summary>
        public float[] Residual()
        {
            Run(csResidual, Groups(NumCells), new[] { Vel, Flag, Open, SolidVel }, new[] { Div });
            return Div.Read<float>();
        }

        public int CellIndex(int i, int j, int kk) => i + S.Nx * (j + S.Ny * kk);
    }
}
