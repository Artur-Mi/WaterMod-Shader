using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX.Direct3D;
using SharpDX.Mathematics.Interop;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// M8: the water around one hull, a 3D fluid simulation on the GPU (Shaders/HullFluidCS.hlsl) at 30 steps a second. A
/// step is cut into two halves that go to different frames, so that no frame pays for all of it
/// (docs/milestones/m8-hull-water.md).
///
/// Step 1, the probe: the hull is the prototype's 20 m boat at 10 m/s, in a box that is nowhere in the world, and nothing
/// is drawn. It only shows what the simulation costs inside the game (setting HullWaterProbe).
///
/// Runs on the transparent stage's context, on a worker thread (<see cref="WaterRenderer"/>). It fails alone: an error
/// switches only this off for the session.
/// </summary>
public static class HullFluid
{
    private const int SimSlot = 11, HullSlot = 12;      // b11, b12 (compute stage only)
    private const double StepSeconds = 1.0 / 30;
    private const int Sweeps = 10, SweepsInFirstHalf = 4, SortEvery = 4;
    private const int WhitePool = 1 << 18;

    public enum Kernel
    {
        Fill, Solid, SortCount, Scan1, Scan2, Scan3, Scatter, SortTotal, MarkTail, DeepAdvect, P2GTile, P2GLoose, Mark,
        Normalize, Divergence, SorRed, SorBlack, Gradient, Extrap, G2P, Seed, WhitePhi, WhiteNormal, Diffuse, WhiteEmit, Count
    }

    private static readonly ShaderMacro Pf = new ShaderMacro("PFMT", 48), Surf = new ShaderMacro("SURFQ", 1);
    private static readonly ShaderMacro[][] Macros =
    {
        M("K_FILL", Pf), M("K_SOLID"), M("K_SORTCOUNT", Pf), M("K_SCAN1"), M("K_SCAN2"), M("K_SCAN3"), M("K_SCATTER", Pf),
        M("K_SORTTOTAL"), M("K_MARKTAIL", Pf), M("K_DEEPADVECT"), M("K_P2G_TILE", Pf, new ShaderMacro("APRON", 1)),
        M("K_P2G", Pf, new ShaderMacro("LOOSE", 1)), M("K_FLUIDMARK", new ShaderMacro("ROOF", 1)),
        M("K_NORMALIZE", new ShaderMacro("BAND", 1)), M("K_DIVERGENCE", new ShaderMacro("PACKED", 1), Surf),
        M("K_SORP", new ShaderMacro("PARITY", 0)), M("K_SORP", new ShaderMacro("PARITY", 1)), M("K_GRADIENT", Surf),
        M("K_EXTRAP"), M("K_G2P", Pf), M("K_SEED", Pf), M("K_WHITEPHI"), M("K_WHITENORMAL"), M("K_DIFFUSE"), M("K_WHITEEMIT"),
    };
    private static ShaderMacro[] M(string kernel, params ShaderMacro[] more)
    {
        var all = new ShaderMacro[more.Length + 1];
        all[0] = new ShaderMacro(kernel, 1);
        more.CopyTo(all, 1);
        return all;
    }

    private static readonly MyComputeShaders.Id[] shaders = new MyComputeShaders.Id[(int)Kernel.Count];
    private static volatile int compileState;           // 0 not asked for, 1 running, 2 ready, 3 failed

    /// <summary>Starts the compile on a thread of its own: the sea must not wait for it (about 14 s the first time).</summary>
    private static bool Compiled()
    {
        if (compileState == 0)
        {
            compileState = 1;
            var thread = new Thread(() =>
            {
                try
                {
                    var watch = Stopwatch.StartNew();
                    string flat = ShaderSet.FlatFile("HullFluidCS.hlsl");
                    for (int i = 0; i < shaders.Length; i++)
                        shaders[i] = MyComputeShaders.Create(flat, Macros[i]);
                    Log.Info($"Hull water: {shaders.Length} kernels ready in {watch.ElapsedMilliseconds} ms");
                    compileState = 2;
                }
                catch (Exception e)
                {
                    compileState = 3;
                    Log.Error(e, "Hull water: the kernels did not compile; hull water is off for this session");
                }
            }) { IsBackground = true, Name = "WaterModShader kernels" };
            thread.Start();
        }
        return compileState == 2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SimConstants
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
        public Vector4 AccMove;
        public int NumDiffuse, Pad0, Pad1, Pad2;
        public Vector4 WhiteK, WhiteTauA, WhiteTauB, WhiteMisc, WhitePhi;
    }

    private static SimConstants k;
    private static int numCells;
    private static ISrvUavBuffer particles, sorted, counter, keyCount, keyStart, cursor, blockSum, blockStart, mom, wt, count, vel, valid,
        vel2, valid2, p, open, flag, coef, velDeep, cellV, cellN, diffuse, whiteCounter;
    private static readonly Vector4[] hull = new Vector4[36];   // the Hull buffer of HullFluidCS.hlsl
    private static bool secondHalfPending;
    private static int step, seedsSinceSort, loosePerStep;

    private static ISrvUavBuffer Make(string name, int elements, int stride) => MyManagers.Buffers.CreateSrvUav("WaterHull" + name, elements, stride);

    private static void Allocate(int nx, int ny, int nz, float dx, float rest, int bandCells)
    {
        numCells = nx * ny * nz;
        int offV = (nx + 1) * ny * nz, offW = offV + nx * (ny + 1) * nz, faces = offW + nx * ny * (nz + 1);
        int tx = (nx + 3) / 4, ty = (ny + 3) / 4, tz = (nz + 3) / 4, tiles = tx * ty * tz, keys = tiles * 64;
        int pool = (int)(nx * nz * bandCells * 8 * 1.3f);
        loosePerStep = 8 * (ny * (nx + nz) + nx * nz / 2);
        k = new SimConstants
        {
            Nx = nx, Ny = ny, Nz = nz, NumParticles = pool, OffV = offV, OffW = offW, NumFaces = faces, Dx = dx, Dt = (float)StepSeconds,
            Gravity = 9.81f, Omega = 1.7f, PPC = 8, RestY = rest / dx, NumKeys = keys, NumTiles = tiles, TilesX = tx, TilesY = ty, TilesZ = tz,
            Boundary = 3, SpongeCells = 6, SpongeRate = 4, BandY = rest / dx - bandCells, AccMove = new Vector4(1, 0, 0, 0), NumDiffuse = WhitePool,
            WhiteK = new Vector4(10, 20, 10, 0.1f), WhiteTauA = new Vector4(10, 30, 0.2f, 1), WhiteTauB = new Vector4(5, 30, 0.5f, 5),
            WhiteMisc = new Vector4(8, 0.3f, 10, 0.25f), WhitePhi = new Vector4(0.2f, 0.8f, 0, 0),
        };
        particles = Make("Particles", pool, 48); sorted = Make("Sorted", pool, 48); counter = Make("Counter", 8, 4);
        keyCount = Make("KeyCount", keys, 4); keyStart = Make("KeyStart", keys, 4); cursor = Make("Cursor", keys, 4);
        blockSum = Make("BlockSum", 1024, 4); blockStart = Make("BlockStart", 1024, 4);
        mom = Make("Mom", faces, 4); wt = Make("Wt", faces, 4); vel = Make("Vel", faces, 4); valid = Make("Valid", faces, 4);
        vel2 = Make("Vel2", faces, 4); valid2 = Make("Valid2", faces, 4); open = Make("Open", faces, 4); velDeep = Make("VelDeep", faces, 4);
        count = Make("Count", numCells, 4); p = Make("P", numCells, 4); flag = Make("Flag", numCells, 4); coef = Make("Coef", numCells, 16);
        cellV = Make("CellV", numCells, 16); cellN = Make("CellN", numCells, 16);
        diffuse = Make("Diffuse", WhitePool, 32); whiteCounter = Make("WhiteCounter", 8, 4);
    }

    /// <summary>New buffers hold anything: all to 0, then the calm sea.</summary>
    private static void Start(MyRenderContext rc)
    {
        foreach (var b in All())
            Clear(rc, b);
        step = seedsSinceSort = 0;
        secondHalfPending = false;
        travelled = 0;
        WriteHull(rc);
        WriteConstants(rc);
        Run(rc, Kernel.Fill, Groups(k.NumParticles), particles, counter);
    }

    private static ISrvUavBuffer[] All() => new[]
    {
        particles, sorted, counter, keyCount, keyStart, cursor, blockSum, blockStart, mom, wt, count, vel, valid, vel2, valid2, p, open,
        flag, coef, velDeep, cellV, cellN, diffuse, whiteCounter,
    };

    private static int Groups(int n) => (n + 255) / 256;

    private static void Run(MyRenderContext rc, Kernel kernel, int groups, ISrvUavBuffer u0, ISrvUavBuffer u1 = null, ISrvUavBuffer u2 = null,
        ISrvUavBuffer t0 = null, ISrvUavBuffer t1 = null, ISrvUavBuffer t2 = null, ISrvUavBuffer t3 = null, ISrvUavBuffer t4 = null)
    {
        var cs = rc.ComputeShader;
        // Outputs first off, then inputs on, then outputs on: a buffer written by the last kernel is read by this one.
        cs.SetUav(0, null); cs.SetUav(1, null); cs.SetUav(2, null);
        cs.SetSrv(0, t0); cs.SetSrv(1, t1); cs.SetSrv(2, t2); cs.SetSrv(3, t3); cs.SetSrv(4, t4);
        cs.SetUav(0, u0); cs.SetUav(1, u1); cs.SetUav(2, u2);
        cs.Set(shaders[(int)kernel]);
        rc.Dispatch(groups, 1, 1);
    }

    private static void Clear(MyRenderContext rc, ISrvUavBuffer b) => rc.ClearUav(b, default(RawInt4));

    private static void WriteConstants(MyRenderContext rc)
    {
        IConstantBuffer cb = rc.GetObjectCB(Marshal.SizeOf(typeof(SimConstants)));
        var m = MyMapping.MapDiscard(rc, cb);
        m.WriteAndPosition(ref k);
        m.Unmap();
        rc.DeviceContext.ComputeShader.SetConstantBuffer(SimSlot, cb.Buffer);
    }

    private static void WriteHull(MyRenderContext rc)
    {
        IConstantBuffer cb = rc.GetObjectCB(hull.Length * 16);
        var m = MyMapping.MapDiscard(rc, cb);
        m.WriteAndPosition(hull, hull.Length);
        m.Unmap();
        rc.DeviceContext.ComputeShader.SetConstantBuffer(HullSlot, cb.Buffer);
    }

    private static void FirstHalf(MyRenderContext rc)
    {
        bool sort = step % SortEvery == 0;
        MoveBox();
        k.Frame = step;
        k.LooseCount = sort ? 0 : loosePerStep * seedsSinceSort;
        k.SeedLimit = loosePerStep * (sort ? 1 : seedsSinceSort + 1);
        WriteHull(rc);
        WriteConstants(rc);
        Run(rc, Kernel.Solid, Groups(k.NumFaces), open);
        if (sort)
        {
            Clear(rc, keyCount);
            Clear(rc, cursor);
            Run(rc, Kernel.SortCount, Groups(k.NumParticles), keyCount, counter, t0: particles);
            Run(rc, Kernel.Scan1, (k.NumKeys + 1023) / 1024, keyStart, blockSum, t0: keyCount);
            Run(rc, Kernel.Scan2, 1, blockStart, t0: blockSum);
            Run(rc, Kernel.Scan3, Groups(k.NumKeys), keyStart, t0: blockStart);
            Run(rc, Kernel.Scatter, Groups(k.NumParticles), cursor, sorted, t0: particles, t1: keyStart);
            Run(rc, Kernel.SortTotal, 1, counter, t0: keyStart, t1: keyCount);
            Run(rc, Kernel.MarkTail, Groups(k.NumParticles), counter, sorted);
            var swap = particles; particles = sorted; sorted = swap;
            k.MovePending = 0;
            k.AccMove = new Vector4(1, 0, 0, 0);
            seedsSinceSort = 0;
            WriteConstants(rc);
        }
        step++;
        Run(rc, Kernel.DeepAdvect, Groups(k.NumFaces), velDeep, t0: vel);
        Clear(rc, mom); Clear(rc, wt); Clear(rc, count);
        Run(rc, Kernel.P2GTile, k.NumTiles, mom, wt, count, particles, keyStart, counter);
        if (k.LooseCount > 0)
            Run(rc, Kernel.P2GLoose, Groups(k.LooseCount), mom, wt, count, particles, counter);
        Run(rc, Kernel.Mark, Groups(numCells), flag, t0: count, t1: open);
        Run(rc, Kernel.Normalize, Groups(k.NumFaces), vel, valid, null, mom, wt, open, velDeep);
        Run(rc, Kernel.Divergence, Groups(numCells), coef, p, null, vel, flag, open, count);
        Solve(rc, SweepsInFirstHalf);
    }

    private static void Solve(MyRenderContext rc, int sweeps)
    {
        int half = Groups((k.Nx + 1) / 2 * k.Ny * k.Nz);
        for (int i = 0; i < sweeps; i++)
        {
            Run(rc, Kernel.SorRed, half, p, t0: coef);
            Run(rc, Kernel.SorBlack, half, p, t0: coef);
        }
    }

    private static void SecondHalf(MyRenderContext rc)
    {
        // The constants of the first half again: GetObjectCB's buffers may have been written since.
        WriteHull(rc);
        WriteConstants(rc);
        Solve(rc, Sweeps - SweepsInFirstHalf);
        Run(rc, Kernel.Gradient, Groups(k.NumFaces), vel, valid, null, p, flag, open);
        Run(rc, Kernel.Extrap, Groups(k.NumFaces), vel2, valid2, null, vel, valid);
        Run(rc, Kernel.Extrap, Groups(k.NumFaces), vel, valid, null, vel2, valid2);
        Run(rc, Kernel.G2P, Groups(k.NumParticles), particles, counter, t0: vel);
        Run(rc, Kernel.Seed, Groups(numCells), counter, particles, null, count, vel);
        seedsSinceSort++;
        Run(rc, Kernel.WhitePhi, Groups(numCells), cellV, null, null, count, flag, vel, open);
        Run(rc, Kernel.WhiteNormal, Groups(numCells), cellN, t0: cellV);
        Run(rc, Kernel.Diffuse, Groups(WhitePool), diffuse, whiteCounter, null, cellV, vel, open);
        Run(rc, Kernel.WhiteEmit, Groups(numCells), diffuse, whiteCounter, null, cellV, cellN, vel, count, open);
    }

    private static void Unbind(MyRenderContext rc)
    {
        var cs = rc.ComputeShader;
        cs.Set(null);
        for (int i = 0; i < 3; i++) cs.SetUav(i, null);
        for (int i = 0; i < 5; i++) cs.SetSrv(i, null);
        rc.DeviceContext.ComputeShader.SetConstantBuffer(SimSlot, null);
        rc.DeviceContext.ComputeShader.SetConstantBuffer(HullSlot, null);
    }

    // ---- the probe's hull: the prototype's boat (Hull.Blocky), 25 m from the box's back, driven along +x

    private const float ProbeLength = 20, ProbeBeam = 7.5f, ProbeDraft = 1.5f, ProbeHeight = 5, ProbeBow = 2.5f, ProbeSpeed = 10;
    private const float ProbeBehind = 25, ProbeSide = 12, Depth = 6, CellSize = 0.5f;
    private const int BandCells = 6;
    private static double travelled;     // s since the start, for the run-up

    private static void PlaceProbeHull()
    {
        Array.Clear(hull, 0, hull.Length);
        float x0 = -ProbeLength / 2, x1 = ProbeLength / 2, y0 = -ProbeDraft, y1 = ProbeHeight - ProbeDraft, z1 = ProbeBeam / 2;
        hull[0] = new Vector4(ProbeBehind + ProbeLength / 2, Depth, ProbeSide + ProbeBeam / 2, 0);
        hull[2] = new Vector4(IntBits(3), 0, 0, 0);
        Prim(0, x0, x1 - ProbeBow, y0, y1, z1, 0);
        Prim(1, x1 - ProbeBow, x1, y0 + ProbeBow, y1, z1, 0);
        Prim(2, x1 - ProbeBow, x1, y0, y0 + ProbeBow, z1, 1);
        hull[35] = new Vector4(1, 0, 0, 0);
    }

    private static void Prim(int i, float x0, float x1, float y0, float y1, float z, float wedge)
    {
        hull[3 + i] = new Vector4((x0 + x1) / 2, (y0 + y1) / 2, 0, wedge);
        hull[3 + 16 + i] = new Vector4((x1 - x0) / 2, (y1 - y0) / 2, z, 0);
    }

    private static float IntBits(int v) => BitConverter.ToSingle(BitConverter.GetBytes(v), 0);

    /// <summary>The box follows the hull: in it the hull stands still and the water moves back.</summary>
    private static void MoveBox()
    {
        travelled += StepSeconds;
        float a = Math.Min((float)travelled / 1.5f, 1);
        float speed = ProbeSpeed * a * a * (3 - 2 * a);
        float move = (float)(-speed * StepSeconds / CellSize);
        hull[1] = new Vector4(speed, 0, 0, 0);
        hull[35] = new Vector4(1, 0, move, 0);
        k.MovePending = 1;
        k.AccMove = new Vector4(1, 0, k.AccMove.Z + move, 0);
    }

    // ---- once per frame

    private static bool failed;
    private static long lastStamp;
    private static double halves;       // halves due

    public static bool Failed => failed || compileState == 3;

    /// <summary>A new session gets a fresh chance; the kernels stay compiled.</summary>
    public static void ResetForSession()
    {
        failed = false;
        lastStamp = 0;
    }

    /// <summary>Runs what is due. Binds and unbinds only the compute stage.</summary>
    public static void Update(MyRenderContext rc)
    {
        if (Failed)
            return;
        if (!Config.Current.HullWaterProbe)
        {
            Release();
            return;
        }
        try
        {
            if (!Compiled())
                return;
            bool started = false;
            if (particles == null || particles.Buffer == null || particles.Buffer.IsDisposed)
            {
                CheckConstantSizes();
                PlaceProbeHull();
                Allocate(110, 20, 63, CellSize, Depth, BandCells);
                Start(rc);
                started = true;
                lastStamp = 0;
                Log.Info($"Hull water probe: {k.Nx} x {k.Ny} x {k.Nz} cells of {CellSize} m, {k.NumParticles} particle slots, {Megabytes()} MB");
            }
            long now = Stopwatch.GetTimestamp();
            double seconds = lastStamp == 0 ? 0 : (now - lastStamp) / (double)Stopwatch.Frequency;
            lastStamp = now;
            // Two halves at most are owed: a slow frame rate makes slow water, never a pile of steps.
            halves = started ? 0 : Math.Min(halves + seconds * 2 / StepSeconds, 2);
            for (; halves >= 1; halves--)
            {
                bool second = secondHalfPending;
                GpuTimer.HullBegin(rc, second);
                if (second)
                    SecondHalf(rc);
                else
                    FirstHalf(rc);
                GpuTimer.HullEnd(rc, second);
                secondHalfPending = !second;
            }
            Unbind(rc);
        }
        catch (Exception e)
        {
            failed = true;
            try { Unbind(rc); } catch { }
            Log.Error(e, "Hull water failed; switched off for this session (the sea stays)");
        }
    }

    private static IReadBuffer readBack;
    private static bool readPending;
    private static readonly int[] counts = new int[16];

    /// <summary>
    /// The probe only, render thread, every few seconds: how much water there is, so that a cost is never read off a box
    /// that has run dry. Copied now, read at the next call: seconds later, so nothing waits. "" without news.
    /// </summary>
    public static string TakeCounts()
    {
        if (Failed || !Config.Current.HullWaterProbe || particles?.Buffer == null)
        {
            readPending = false;
            return "";
        }
        var rc = MyRender11.RC;
        string text = "";
        if (readBack?.Buffer == null || readBack.Buffer.IsDisposed)
        {
            readBack = MyManagers.Buffers.CreateRead("WaterHullRead", 16, 4);
            readPending = false;
        }
        if (readPending)
        {
            var m = MyMapping.MapRead(rc, readBack);
            m.ReadAndPosition(counts, counts.Length);
            m.Unmap();
            text = $"{counts[0]} particles alive after the last sort, {counts[1]} refilled since, {counts[8]} drops, foam and bubbles made";
        }
        var all = new SharpDX.Direct3D11.ResourceRegion(0, 0, 0, 32, 1, 1);
        rc.CopySubresourceRegion(counter, 0, all, readBack, 0);
        rc.CopySubresourceRegion(whiteCounter, 0, all, readBack, 0, 32);
        readPending = true;
        return text;
    }

    private static void Release()
    {
        if (particles == null)
            return;
        MyManagers.Buffers.Dispose(All());
        particles = null;
        Log.Info("Hull water probe: off, its memory is free again");
    }

    private static int Megabytes()
    {
        long bytes = 0;
        foreach (var b in All())
            bytes += b.Description.SizeInBytes;
        return (int)(bytes >> 20);
    }

    /// <summary>GetObjectCB has one buffer per size: two of ours with the same size would overwrite each other.</summary>
    private static void CheckConstantSizes()
    {
        foreach (int own in new[] { Marshal.SizeOf(typeof(SimConstants)), hull.Length * 16 })
        {
            if (own == WaterRenderer.GlobalsSize || own == WaterRenderer.InstancesSize || own == WaterLights.CbSize)
                throw new InvalidOperationException($"a constant buffer of {own} bytes is already in use");
        }
    }
}
