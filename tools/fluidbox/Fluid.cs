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
        public float PPC, DensityFix;
        public int NumKeys, NumTiles;
        public int TilesX, TilesY, TilesZ, Pad0;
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
        public float DensityFix;
        public int PPC = 8;
        public P2GMode P2G = P2GMode.Tile;
        public int SortEvery = 8;        // Tile: sort the particles every N steps
    }

    /// <summary>APIC water in a closed box (P2). One Step = one 60 Hz simulation step on the GPU.</summary>
    public sealed class Fluid
    {
        public readonly FluidSettings S;
        readonly Gpu gpu;
        public readonly int NumCells, NumFaces, NumParticles;
        readonly int offV, offW;
        readonly Buffer cb;
        SimConstants k;

        public GpuBuffer Particles, Sorted;
        public readonly GpuBuffer KeyCount, KeyStart, BlockSum, BlockStart, Cursor;
        public readonly int NumKeys, NumTiles;
        int stepCount;
        public readonly GpuBuffer Mom, Wt, Count, Vel, Valid, Vel2, Valid2, Div, P, P2;
        readonly ComputeShader csP2G, csNormalize, csDivergence, csResidual, csJacobi, csSorRed, csSorBlack, csGradient,
            csExtrap, csG2P, csSortCount, csScan1, csScan2, csScan3, csScatter, csP2GTile;

        public Fluid(Gpu gpu, FluidSettings s, Particle[] particles)
        {
            this.gpu = gpu;
            S = s;
            NumCells = s.Nx * s.Ny * s.Nz;
            offV = (s.Nx + 1) * s.Ny * s.Nz;
            offW = offV + s.Nx * (s.Ny + 1) * s.Nz;
            NumFaces = offW + s.Nx * s.Ny * (s.Nz + 1);
            NumParticles = particles.Length;

            Particles = gpu.Structured(NumParticles, particles);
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

            cb = gpu.Constants<SimConstants>();
            k = new SimConstants
            {
                Nx = s.Nx, Ny = s.Ny, Nz = s.Nz, NumParticles = NumParticles,
                OffU = 0, OffV = offV, OffW = offW, NumFaces = NumFaces,
                Dx = s.Dx, Dt = s.Dt, Gravity = s.Gravity, Omega = s.Omega,
                PPC = s.PPC, DensityFix = s.DensityFix,
                NumKeys = NumKeys, NumTiles = NumTiles, TilesX = tx, TilesY = ty, TilesZ = tz,
            };
            gpu.SetConstants(cb, ref k);
        }

        static int Groups(int n) => (n + 255) / 256;

        public void Step(StageTimer t = null)
        {
            var none = new GpuBuffer[0];
            t?.Begin();

            if (S.P2G == P2GMode.Tile && stepCount % Math.Max(1, S.SortEvery) == 0)
            {
                KeyCount.Clear();
                Cursor.Clear();
                gpu.Run(csSortCount, cb, Groups(NumParticles), new[] { Particles }, new[] { KeyCount });
                gpu.Run(csScan1, cb, (NumKeys + 1023) / 1024, new[] { KeyCount }, new[] { KeyStart, BlockSum });
                gpu.Run(csScan2, cb, 1, new[] { BlockSum }, new[] { BlockStart });
                gpu.Run(csScan3, cb, Groups(NumKeys), new[] { BlockStart }, new[] { KeyStart });
                gpu.Run(csScatter, cb, Groups(NumParticles), new[] { Particles, KeyStart }, new[] { Cursor, Sorted });
                (Particles, Sorted) = (Sorted, Particles);
                t?.Mark("sort");
            }
            stepCount++;

            Mom.Clear();
            Wt.Clear();
            Count.Clear();
            if (S.P2G == P2GMode.Tile)
                gpu.Run(csP2GTile, cb, NumTiles, new[] { Particles, KeyStart }, new[] { Mom, Wt, Count });
            else
                gpu.Run(csP2G, cb, Groups(NumParticles), new[] { Particles }, new[] { Mom, Wt, Count });
            t?.Mark("p2g");

            gpu.Run(csNormalize, cb, Groups(NumFaces), new[] { Mom, Wt }, new[] { Vel, Valid });
            gpu.Run(csDivergence, cb, Groups(NumCells), new[] { Vel, Count }, new[] { Div, P });
            t?.Mark("grid+div");

            var p = P;
            if (S.Solver == Solver.Jacobi)
            {
                var q = P2;
                for (int i = 0; i < S.Iterations; i++)
                {
                    gpu.Run(csJacobi, cb, Groups(NumCells), new[] { Div, Count, p }, new[] { q });
                    (p, q) = (q, p);
                }
            }
            else
            {
                for (int i = 0; i < S.Iterations; i++)
                {
                    gpu.Run(csSorRed, cb, Groups(NumCells), new[] { Div, Count }, new[] { P });
                    gpu.Run(csSorBlack, cb, Groups(NumCells), new[] { Div, Count }, new[] { P });
                }
            }
            t?.Mark("pressure");

            gpu.Run(csGradient, cb, Groups(NumFaces), new[] { p, Count }, new[] { Vel, Valid });
            gpu.Run(csExtrap, cb, Groups(NumFaces), new[] { Vel, Valid }, new[] { Vel2, Valid2 });
            gpu.Run(csExtrap, cb, Groups(NumFaces), new[] { Vel2, Valid2 }, new[] { Vel, Valid });
            t?.Mark("grad+extrap");

            gpu.Run(csG2P, cb, Groups(NumParticles), new[] { Vel }, new[] { Particles });
            t?.Mark("g2p");
            t?.End();

            // Jacobi with an odd count ends in P2: keep the warm start in P.
            if (S.Solver == Solver.Jacobi && !ReferenceEquals(p, P))
                gpu.Ctx.CopyResource(p.Buffer, P.Buffer);
        }

        /// <summary>Divergence left after the last step's solve, per cell (1/s); air cells 0.</summary>
        public float[] Residual()
        {
            gpu.Run(csResidual, cb, Groups(NumCells), new[] { Vel, Count }, new[] { Div });
            return Div.Read<float>();
        }

        public int CellIndex(int i, int j, int kk) => i + S.Nx * (j + S.Ny * kk);
    }
}
