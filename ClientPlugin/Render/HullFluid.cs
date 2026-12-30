using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using ClientPlugin.Bridge;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRage.Render.Scene;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// M8: the water around one hull, a 3D fluid simulation on the GPU (Shaders/HullFluidCS.hlsl) at 20 to 30 steps a second. A
/// step is cut into two halves that go to different frames, so that no frame pays for all of it
/// (docs/milestones/m8-hull-water.md).
///
/// The hull is a volume of distances (<see cref="HullField"/>), the box goes with the ship: in it the hull stands almost
/// still and the water moves back. The ways to run it:
/// - Setting HullWater (step 5): around the ship <see cref="HullShape"/> picked, while it moves; the sea takes the water's
///   height from a patch over the box (Shaders/HullPatch.hlsli).
/// - Debug view HullWater (step 3): the ship <see cref="HullShape"/> picked, in its place in the world; the view shows on
///   the sea where the simulation has the hull.
/// - Setting HullDetail Light: no simulation at all, but waves and foam in its place that cost a small part. All other ships near the camera
///   have those too (<see cref="Fleet"/>, <see cref="LightShip"/>), made with some of the kernels here.
/// - Setting Flooding with HullWater (step 7b, D22): around the room of a holed ship the water bursts into
///   (<see cref="DryRooms.Burst"/>), before all ships that move; <see cref="BurstSurface"/> draws its surface.
///
/// Runs on the transparent stage's context, on a worker thread (<see cref="WaterRenderer"/>). It fails alone: an error
/// switches only this off for the session.
/// </summary>
public static class HullFluid
{
    private const int SimSlot = 11;                     // b11 (compute)
    internal const int HullSlot = 12;                   // b12 (compute; the sea and the debug view read it too)
    private const int SwellSlot = 8, FieldSlot = 9, LinearSlot = 2;  // t8, t9, s2 (HullField.hlsli)
    private const int PatchSlot = 5;                    // t5 (HullPatch.hlsli)
    private const int BurstSlot = 13;                   // t13 (DryRooms.hlsli), for the view from in there
    private const int FoamSlot = 6;                     // t6 (HullFoam.hlsli)
    private const int Sweeps = 8, SweepsInFirstHalf = 6, SortEvery = 4;
    private const int WhitePool = 1 << 18;

    public enum Kernel
    {
        Fill, Solid, SortCount, Scan1, Scan2, Scan3, Scatter, SortTotal, MarkTail, DeepAdvect, P2GTile, P2GLoose, Mark,
        Normalize, Divergence, SorRed, SorBlack, Gradient, Extrap, G2P, Seed, WhitePhi, WhiteNormal, Diffuse, WhiteEmit, Swell,
        PatchTop, PatchSplat, PatchHeight, PatchSmooth, PatchFill, PatchSlope, PatchBlend, FoamSplat, Foam, SprayDrops, SprayWater, BubbleList,
        RoomSplat, RoomField, RoomSmooth, RoomBlend,
        FillAround, Carry, CarryWhite, CarryPatch, PatchSteep, Ring,
        LightDraft, LightPush, LightSource, LightRows, LightColumns, LightBack, LightPatch, LightThrow, LightDrops, Count      // LightShip.cs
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
        M("K_SWELL"), M("K_TOP"), M("K_PSPLAT", Pf), M("K_PATCH"), M("K_PSMOOTH"), M("K_PSMOOTH", new ShaderMacro("FILL", 1)), M("K_PSLOPE"),
        M("K_PBLEND"), M("K_FOAMSPLAT"), M("K_FOAM"),
        M("K_SPRAYLIST", new ShaderMacro("SOURCE", 0)), M("K_SPRAYLIST", new ShaderMacro("SOURCE", 1)),
        M("K_SPRAYLIST", new ShaderMacro("SOURCE", 2)),
        M("K_ROOMSPLAT", Pf), M("K_ROOMFIELD"), M("K_ROOMSMOOTH"), M("K_ROOMBLEND"),
        M("K_FILL", Pf, new ShaderMacro("AROUND", 1)), M("K_CARRY", Pf), M("K_CARRY", new ShaderMacro("WHITE", 1)), M("K_CARRYPATCH"),
        M("K_PSMOOTH", new ShaderMacro("STEEP", 1)), M("K_RING"),
        M("K_LDRAFT"), M("K_LPUSH"), M("K_LSOURCE"), M("K_LROWS"), M("K_LCOLUMNS"), M("K_LROWS", new ShaderMacro("BACK", 1)), M("K_LPATCH"), M("K_LTHROW"), M("K_LDROPS"),
    };
    private static ShaderMacro[] M(string kernel, params ShaderMacro[] more)
    {
        var all = new ShaderMacro[more.Length + 2];
        all[0] = new ShaderMacro("HULL_FIELD", 1);
        all[1] = new ShaderMacro(kernel, 1);
        more.CopyTo(all, 2);
        return all;
    }

    private static readonly MyComputeShaders.Id[] shaders = new MyComputeShaders.Id[(int)Kernel.Count];
    internal static MyComputeShaders.Id ShaderOf(Kernel kernel) => shaders[(int)kernel];
    private static readonly bool[] made = new bool[(int)Kernel.Count];
    /// <summary>Of the simulation's kernels (0) and of the light water's (1): 0 not asked for, 1 running, 2 ready, 3 failed.</summary>
    private static readonly int[] compileState = new int[2];
    private static readonly object compiling = new object();
    internal static int StateOf(int mode) => Volatile.Read(ref compileState[mode]);

    /// <summary>Starts the compile on a thread of its own: the sea must not wait for it (about 14 s when none are shipped). Only of what is wanted.</summary>
    internal static bool Compiled(int mode)
    {
        if (StateOf(mode) == 0)
        {
            Volatile.Write(ref compileState[mode], 1);
            var thread = new Thread(() =>
            {
                try
                {
                    lock (compiling)
                        MakeKernels(mode == 1);
                    Volatile.Write(ref compileState[mode], 2);
                }
                catch (Exception e)
                {
                    Volatile.Write(ref compileState[mode], 3);
                    Log.Error(e, $"Hull water: the kernels did not compile; {(mode == 1 ? "light" : "simulated")} hull water is off for this session");
                }
            }) { IsBackground = true, Name = "WaterModShader kernels" };
            thread.Start();
        }
        return StateOf(mode) == 2;
    }

    /// <summary>What the light water needs besides its own kernels.</summary>
    private static bool ForLight(Kernel kernel) => kernel >= Kernel.LightDraft || kernel is Kernel.Swell or Kernel.PatchSlope or Kernel.PatchBlend or Kernel.FoamSplat
        or Kernel.Foam or Kernel.SprayDrops or Kernel.BubbleList;
    private static bool ForSimulation(Kernel kernel) => kernel < Kernel.LightDraft;

    private static void MakeKernels(bool forLight)
    {
        var watch = Stopwatch.StartNew();
        string fluid = ShaderSet.FlatFile("HullFluidCS.hlsl"), its = forLight ? ShaderSet.FlatFile("HullLightCS.hlsl") : null;
        string folder = ShaderSet.SourceDirectory();
        int count = 0;
        for (int i = 0; i < shaders.Length; i++)
        {
            var kernel = (Kernel)i;
            if (made[i] || !(forLight ? ForLight(kernel) : ForSimulation(kernel)))
                continue;
            string flat = kernel >= Kernel.LightDraft ? its : fluid;
            ShippedShaders.Offer(folder, flat, MyShaderProfile.cs_5_0, Macros[i]);
            shaders[i] = MyComputeShaders.Create(flat, Macros[i]);
            made[i] = true;
            count++;
        }
        HullSpray.Prepare(folder);
        HullBubbles.Prepare(folder);
        Log.Info($"Hull water: {count} kernels {(forLight ? "of the light water " : "")}ready in {watch.ElapsedMilliseconds} ms; so far {ShippedShaders.Counts}");
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SimConstants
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
    private static readonly HullBox box = new HullBox();
    private static int numCells;
    private static ISrvUavBuffer particles, sorted, counter, keyCount, keyStart, cursor, blockSum, blockStart, mom, wt, count, vel, valid,
        vel2, valid2, p, open, flag, coef, velDeep, cellV, cellN, diffuse, whiteCounter, swellMap, patchTop, patchHigh, foamSum, sprayList, bubbleList;
    private static IIndirectResourcesBuffer sprayArgs, bubbleArgs;
    private static bool sprayThere, bubblesThere;
    private static bool secondHalfPending;
    private static int step, seedsSinceSort, loosePerStep;

    private static readonly List<ISrvUavBuffer> owned = new List<ISrvUavBuffer>();

    private static ISrvUavBuffer Make(string name, int elements, int stride)
    {
        var buffer = MyManagers.Buffers.CreateSrvUav("WaterHull" + name, elements, stride);
        owned.Add(buffer);
        return buffer;
    }

    /// <param name="bandCells">rows of cells with particles in them, down from the calm level; 0: down to the floor, for a room</param>
    private static void Allocate(int nx, int ny, int nz, float dx, float rest, int bandCells)
    {
        bool room = bandCells == 0;
        numCells = nx * ny * nz;
        int sponge = HullBox.Strip(dx);
        int offV = (nx + 1) * ny * nz, offW = offV + nx * (ny + 1) * nz, faces = offW + nx * ny * (nz + 1);
        int tx = (nx + 3) / 4, ty = (ny + 3) / 4, tz = (nz + 3) / 4, tiles = tx * ty * tz, keys = tiles * 64;
        // The calm sea takes a slot for each place in a room's box, solid or not (K_FILL)
        int pool = (int)(nx * nz * (room ? (int)Math.Round(rest / dx) : bandCells) * 8 * (room ? 1.1f : 1.3f));
        loosePerStep = 8 * (ny * (nx + nz) + nx * nz / 2);
        // Finer cells hold more particles, each of less water: as many more of them would throw up drops and foam (looked at offline)
        float share = Math.Min((float)Math.Pow(dx / 0.5, 3), 1);
        k = new SimConstants
        {
            Nx = nx, Ny = ny, Nz = nz, NumParticles = pool, OffV = offV, OffW = offW, NumFaces = faces, Dx = dx, Dt = (float)stepTime.Now,
            Gravity = 9.81f, Omega = 1.7f, PPC = 8, RestY = rest / dx, NumKeys = keys, NumTiles = tiles, TilesX = tx, TilesY = ty, TilesZ = tz,
            Boundary = 3, SpongeCells = sponge, SpongeRate = 4, BandY = room ? -1e9f : rest / dx - bandCells, AccMove = new Vector4(1, 0, 0, 0), NumDiffuse = WhitePool,
            WhiteK = new Vector4(10 * share, 20 * share, 10 * share, 0.1f), WhiteTauA = new Vector4(10, 30, 0.2f, 1), WhiteTauB = new Vector4(5, 30, 0.5f, 5),
            WhiteMisc = new Vector4(8, 0.3f, 10, 0.25f), WhitePhi = new Vector4(0.2f, 0.8f, 0, 0),
        };
        AllocateFluid(pool, keys, faces);
        diffuse = Make("Diffuse", k.NumDiffuse, 32); whiteCounter = Make("WhiteCounter", 8, 4);
        swellMap = Make("Swell", nx * nz, 16);
        // The one that is drawn also keeps the wave that leaves the box, under its own rows (HullRing.hlsli). A room's burst reads it by shares of its size
        for (int i = 0; i < patches.Length; i++)
            patches[i] = i == 4 && !room ? MyManagers.RwTextures.CreateUav("WaterHullPatch" + i, Math.Max(2 * nx, HullBox.RingColumns), 2 * nz + HullBox.RingRows, Format.R16G16B16A16_Float)
                : MyManagers.RwTextures.CreateUav("WaterHullPatch" + i, 2 * nx, 2 * nz, Format.R16G16B16A16_Float);
        foamSum = Make("FoamSum", 2 * HullBox.FoamN * HullBox.FoamN, 4);
        // The map lies still in the world: what a burst or another ship left goes on in it
        if (foams[0] == null)
        {
            for (int i = 0; i < foams.Length; i++)
                foams[i] = MyManagers.RwTextures.CreateUav("WaterHullFoam" + i, HullBox.FoamN, HullBox.FoamN, Format.R16G16_Float);
            DropFoam();
        }
        sprayList = Make("SprayList", SprayMost, 36);
        sprayArgs = MyManagers.Buffers.CreateIndirectArgsBuffer("WaterHullSprayArgs", 4, 4);
        bubbleList = Make("BubbleList", BubblesMost, 36);
        bubbleArgs = MyManagers.Buffers.CreateIndirectArgsBuffer("WaterHullBubbleArgs", 4, 4);
        if (!room)
            return;
        roomSum = Make("RoomSum", 16 * numCells, 4);
        for (int i = 0; i < surfaces.Length; i++)
            surfaces[i] = new SurfaceTexture(2 * nx, 2 * ny, 2 * nz);
    }

    private static void AllocateFluid(int pool, int keys, int faces)
    {
        particles = Make("Particles", pool, 48); sorted = Make("Sorted", pool, 48); counter = Make("Counter", 8, 4);
        keyCount = Make("KeyCount", keys, 4); keyStart = Make("KeyStart", keys, 4); cursor = Make("Cursor", keys, 4);
        blockSum = Make("BlockSum", 1024, 4); blockStart = Make("BlockStart", 1024, 4);
        mom = Make("Mom", faces, 4); wt = Make("Wt", faces, 4); vel = Make("Vel", faces, 4); valid = Make("Valid", faces, 4);
        vel2 = Make("Vel2", faces, 4); valid2 = Make("Valid2", faces, 4); open = Make("Open", faces, 4); velDeep = Make("VelDeep", faces, 4);
        count = Make("Count", numCells, 4); p = Make("P", numCells, 4); flag = Make("Flag", numCells, 4); coef = Make("Coef", numCells, 16);
        cellV = Make("CellV", numCells, 16); cellN = Make("CellN", numCells, 16);
        patchTop = Make("PatchTop", k.Nx * k.Nz, 4); patchHigh = Make("PatchHigh", 8 * k.Nx * k.Nz, 4);
    }

    /// <summary>New buffers hold anything: all to 0, then the calm sea.</summary>
    private static void Start(MyRenderContext rc)
    {
        foreach (var b in owned)
            Clear(rc, b);
        foreach (var t in patches)
            rc.ClearUav(t, default(RawInt4));
        sprayThere = bubblesThere = false;
        step = seedsSinceSort = 0;
        secondHalfPending = false;
        BeginHalf(rc);
        MapSwell(rc);
        if (inRoom)
        {
            // The room is still shut in this volume: the sea starts outside it
            rc.ComputeShader.SetSrv(FieldSlot, shutTexture);
            foreach (var t in surfaces)
                rc.ClearUav(t, new RawInt4(0x3C00, 0, 0, 0));       // 1 as half a float: air
        }
        roomSteps = 0;
        if (taken.Particles == null)
        {
            Run(rc, Kernel.Fill, Groups(k.NumParticles), particles, counter);
            return;
        }
        box.TakeOver(taken.Lay);
        WriteHull(rc);
        Run(rc, Kernel.FillAround, Groups(k.NumParticles), particles, counter);
        Run(rc, Kernel.Carry, Groups(taken.Slots), particles, counter, t0: taken.Particles);
        Run(rc, Kernel.CarryWhite, Groups(WhitePool), diffuse, whiteCounter, t0: taken.Diffuse, t1: taken.WhiteCounter);
        // Both of the last two steps' heights: what is drawn goes on from there
        for (int i = 2; i < 4; i++)
            RunOver(rc, Kernel.CarryPatch, 2 * k.Nx, 2 * k.Nz, patches[i], taken.Patch);
        rc.ComputeShader.SetSrv(0, null);
        rc.ComputeShader.SetSrv(1, null);
        box.TakenOver();
        DropTaken();
        halves = 2;         // a step at once, or its spray would be gone for some frames
    }

    // ---- the water of the last box, for one that takes it over (D26)

    private struct Water
    {
        public ISrvUavBuffer Particles, Diffuse, WhiteCounter;
        public IUavTexture Patch;
        public int Slots;
        public HullBox.Lay Lay;
    }
    /// <summary>From <see cref="PrepareSinking"/> to <see cref="Start"/>, in the same frame.</summary>
    private static Water taken;

    /// <summary>Instead of <see cref="Release"/>, before the box is laid out anew.</summary>
    private static void TakeWater()
    {
        DropTaken();
        taken = new Water { Particles = particles, Diffuse = diffuse, WhiteCounter = whiteCounter, Patch = patches[patchNow], Slots = k.NumParticles, Lay = box.Last };
        owned.Remove(particles);
        owned.Remove(diffuse);
        owned.Remove(whiteCounter);
        patches[patchNow] = null;
        Free();
    }

    private static void DropTaken()
    {
        MyManagers.Buffers.Dispose(taken.Particles, taken.Diffuse, taken.WhiteCounter);
        if (taken.Patch != null)
            MyManagers.RwTextures.DisposeTex(ref taken.Patch);
        taken = default;
    }

    internal static int Groups(int n) => (n + 255) / 256;

    internal static void Run(MyRenderContext rc, Kernel kernel, int groups, ISrvUavBuffer u0, ISrvUavBuffer u1 = null, ISrvUavBuffer u2 = null,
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

    // ---- the surface of the water in a room (step 7b, D22; Shaders/HullRoom.hlsli)

    private const int ShutSlot = 10;                    // t10
    private static ISrvUavBuffer roomSum;
    /// <summary>0, 1: to smooth between; 2, 3: the last two steps' (<see cref="surfaceNow"/> is the newest); 4: this frame's.</summary>
    private static readonly SurfaceTexture[] surfaces = new SurfaceTexture[5];
    private static int surfaceNow = 2;
    private static FieldTexture shutTexture;
    private static bool inRoom;
    private static int roomSteps;                       // since the burst began

    /// <summary>A volume of distances the kernels write.</summary>
    private sealed class SurfaceTexture : ISrvBindable, IUavBindable, IDisposable
    {
        private readonly Texture3D texture;
        private readonly Vector3I size;

        public SurfaceTexture(int x, int y, int z)
        {
            size = new Vector3I(x, y, z);
            texture = new Texture3D(MyRender11.DeviceInstance, new Texture3DDescription
            {
                Width = x, Height = y, Depth = z, MipLevels = 1, Format = Format.R16_Float, Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            });
            Srv = new ShaderResourceView(MyRender11.DeviceInstance, texture);
            Uav = new UnorderedAccessView(MyRender11.DeviceInstance, texture);
        }

        public ShaderResourceView Srv { get; }
        public UnorderedAccessView Uav { get; }
        public string Name => "WaterRoomSurface";
        public SharpDX.Direct3D11.Resource Resource => texture;
        public Vector3I Size3 => size;
        public Vector2I Size => new Vector2I(size.X, size.Y);

        public void Dispose()
        {
            Srv.Dispose();
            Uav.Dispose();
            texture.Dispose();
        }
    }

    private static void RunIn(MyRenderContext rc, Kernel kernel, IUavBindable u0, ISrvBindable t0, ISrvBindable t1 = null, ISrvBindable t2 = null)
    {
        var cs = rc.ComputeShader;
        cs.SetUav(0, null); cs.SetUav(1, null); cs.SetUav(2, null);
        cs.SetSrv(0, t0); cs.SetSrv(1, t1); cs.SetSrv(2, t2); cs.SetSrv(3, null); cs.SetSrv(4, null);
        cs.SetUav(0, u0);
        cs.Set(shaders[(int)kernel]);
        rc.Dispatch((2 * k.Nx + 3) / 4, (2 * k.Ny + 3) / 4, (2 * k.Nz + 3) / 4);
    }

    /// <summary>After every step.</summary>
    private static void MakeSurface(MyRenderContext rc)
    {
        roomSteps++;
        if (burst.Number == 0) return;
        Clear(rc, roomSum);
        Run(rc, Kernel.RoomSplat, Groups(k.NumParticles), roomSum, t0: particles, t1: flag);
        RunIn(rc, Kernel.RoomField, surfaces[0], roomSum, flag);
        RunIn(rc, Kernel.RoomSmooth, surfaces[1], surfaces[0]);
        RunIn(rc, Kernel.RoomSmooth, surfaces[5 - surfaceNow], surfaces[1]);
        surfaceNow = 5 - surfaceNow;
    }

    /// <summary>Every frame, after <see cref="BlendPatch"/> and as that outside the timer's brackets.</summary>
    private static void BlendSurface(MyRenderContext rc)
    {
        BeginHalf(rc);
        RunIn(rc, Kernel.RoomBlend, surfaces[4], surfaces[5 - surfaceNow], surfaces[surfaceNow], patches[4]);
    }

    /// <summary>For <see cref="BurstSurface"/>: this frame's surface, and the room as one solid piece. False: none.</summary>
    public static bool Room(out ISrvBindable surface, out ISrvBindable shut)
    {
        surface = surfaces[4];
        shut = shutTexture;
        return RoomShown && viewBound;
    }

    private static volatile bool roomShown;
    /// <summary>The water in a room is the simulation's, in this frame once <see cref="Update"/> ran, before that in the last one.</summary>
    public static bool RoomShown => roomShown && !Failed;

    /// <summary>A room can be flooded: kernels and shaders are there.</summary>
    public static bool Usable => StateOf(0) == 2 && !failed && BurstSurface.Usable;

    // ---- the height patch the sea is drawn with (step 5)

    private const int Smooths = 2, Fills = 4;
    /// <summary>0, 1: to smooth between; 2, 3: the last two steps' patches (<see cref="patchNow"/> is the newest); 4: this frame's.</summary>
    private static readonly IUavTexture[] patches = new IUavTexture[5];
    private static int patchNow = 2;

    internal static void RunOver(MyRenderContext rc, Kernel kernel, int width, int height, IUavBindable u0, ISrvBindable t0, ISrvBindable t1 = null, ISrvBindable t2 = null)
    {
        var cs = rc.ComputeShader;
        cs.SetUav(0, null); cs.SetUav(1, null); cs.SetUav(2, null);
        cs.SetSrv(0, t0); cs.SetSrv(1, t1); cs.SetSrv(2, t2); cs.SetSrv(3, null); cs.SetSrv(4, null);
        cs.SetUav(0, u0);
        cs.Set(shaders[(int)kernel]);
        rc.Dispatch((width + 7) / 8, (height + 7) / 8, 1);
    }

    /// <summary>After every step: particles to heights and slopes.</summary>
    private static void MakePatch(MyRenderContext rc)
    {
        int w = 2 * k.Nx, h = 2 * k.Nz, at = 0;
        Clear(rc, patchHigh);
        RunOver(rc, Kernel.PatchTop, k.Nx, k.Nz, patchTop, flag, open);
        Run(rc, Kernel.PatchSplat, Groups(k.NumParticles), patchHigh, t0: particles, t1: patchTop);
        RunOver(rc, Kernel.PatchHeight, w, h, patches[0], patchHigh, patchTop);
        for (int i = 0; i < Smooths + Fills; i++, at = 1 - at)
            RunOver(rc, i < Smooths ? Kernel.PatchSmooth : Kernel.PatchFill, w, h, patches[1 - at], patches[at]);
        if (box.Sinks || inRoom && burst.Number == 0)
        {
            RunOver(rc, Kernel.PatchSteep, w, h, patches[1 - at], patches[at]);
            at = 1 - at;
        }
        bool rings = box.Sinks && box.Falls;
        RunOver(rc, Kernel.PatchSlope, w, h, patches[5 - patchNow], patches[at], patches[patchNow], rings ? patches[4] : null);
        patchNow = 5 - patchNow;
        if (rings)
            RunOver(rc, Kernel.Ring, HullBox.RingColumns, 8, patches[4], patches[patchNow], patches[5 - patchNow]);
    }

    /// <summary>Every frame. Outside the timer's brackets: some 0.01 ms.</summary>
    private static void BlendPatch(MyRenderContext rc)
    {
        box.H.PatchParams = new Vector4(MathHelper.Clamp((float)((secondHalfPending ? 1 : 0) + halves) / 2, 0, 1), inRoom ? 1 - burst.Calm : sinking ? sinkShown : strength, k.Dt, box.Lead.Speed);
        BeginHalf(rc);
        RunOver(rc, Kernel.PatchBlend, 2 * k.Nx, 2 * k.Nz, patches[4], patches[5 - patchNow], patches[patchNow]);
    }

    private static void DisposePatches()
    {
        for (int i = 0; i < patches.Length; i++)
            MyManagers.RwTextures.DisposeTex(ref patches[i]);
        for (int i = 0; i < surfaces.Length; i++)
        {
            surfaces[i]?.Dispose();
            surfaces[i] = null;
        }
        shutTexture?.Dispose();
        shutTexture = null;
    }

    // ---- the foam map in world axes (step 6)

    internal const float FoamFade = 7;           // s, as in HullFluidCS.hlsl
    internal const double FoamGone = 30;         // s without a new map: 1 % is left
    private static readonly IUavTexture[] foams = new IUavTexture[2];
    private static int foamNow;
    private static double foamSeconds;          // since the last map, of game time
    private static bool foamThere;

    /// <summary>The next map takes nothing from the one before.</summary>
    private static void DropFoam()
    {
        box.DropFoam();
        foamSeconds = 0;
        foamThere = false;
    }

    private static void DisposeFoam()
    {
        for (int i = 0; i < foams.Length; i++)
            MyManagers.RwTextures.DisposeTex(ref foams[i]);
        DropFoam();
    }

    /// <summary>After every step of a real ship: what its foam and bubbles say inside the box, and what they left outside, fading.</summary>
    private static void MakeFoam(MyRenderContext rc)
    {
        Clear(rc, foamSum);
        Run(rc, Kernel.FoamSplat, Groups(k.NumDiffuse), foamSum, t0: diffuse);
        RunOver(rc, Kernel.Foam, HullBox.FoamN, HullBox.FoamN, foams[1 - foamNow], foamSum, foams[foamNow]);
        foamNow = 1 - foamNow;
        foamThere = true;
    }

    // ---- the spray in the air (step 7; drawn by HullSpray)

    internal const int SprayMost = 32768;        // SPRAY_MOST (HullSpray.hlsli)

    /// <summary>After every step of a real ship: all that flies, in one list, and how many quads that makes.</summary>
    private static void ListSpray(MyRenderContext rc)
    {
        rc.ComputeShader.SetUav(1, null);
        rc.ClearUav(sprayArgs, default(RawInt4));
        RunSpray(rc, Kernel.SprayDrops, k.NumDiffuse, sprayList, sprayArgs, diffuse, null);
        RunSpray(rc, Kernel.SprayWater, k.NumParticles, sprayList, sprayArgs, particles, patchTop, count);
        sprayThere = true;
    }

    internal const int BubblesMost = 32768;      // BUBBLES_MOST (HullSpray.hlsli)

    /// <summary>The eye is under water or nearly so: only from there the bubbles are drawn, and listed. Set by the renderer before each update.</summary>
    public static bool EyeLow;

    /// <summary>After every step of a real ship: the bubbles in the water and the foam on it, a list of their own (step 6; drawn by HullBubbles).</summary>
    private static void ListBubbles(MyRenderContext rc)
    {
        bubblesThere = EyeLow && SprayWanted;
        if (!bubblesThere)
            return;
        rc.ComputeShader.SetUav(1, null);
        rc.ClearUav(bubbleArgs, default(RawInt4));
        RunSpray(rc, Kernel.BubbleList, k.NumDiffuse, bubbleList, bubbleArgs, diffuse, foams[foamNow]);
    }

    /// <summary>What there is to draw of them in this frame, in which sea. False: none.</summary>
    public static bool Bubbles(out ISrvBindable list, out IBuffer args, out long planetId)
    {
        list = bubbleList;
        args = bubbleArgs;
        planetId = ship?.PlanetId ?? 0;
        return (PatchShown || RoomShown) && bubblesThere && viewReady && SprayWanted;
    }

    internal static void RunSpray(MyRenderContext rc, Kernel kernel, int elements, ISrvUavBuffer list, IIndirectResourcesBuffer args, ISrvBindable t0, ISrvBindable t1, ISrvBindable t2 = null)
    {
        var cs = rc.ComputeShader;
        cs.SetUav(0, null); cs.SetUav(1, null); cs.SetUav(2, null);
        cs.SetSrv(0, t0); cs.SetSrv(1, t1); cs.SetSrv(2, t2); cs.SetSrv(3, null); cs.SetSrv(4, null);
        cs.SetUav(0, list); cs.SetUav(1, args);
        cs.Set(shaders[(int)kernel]);
        rc.Dispatch(Groups(elements), 1, 1);
    }

    /// <summary>What there is to draw in this frame, over which sea. False: nothing flies.</summary>
    public static bool Spray(out ISrvBindable list, out IBuffer args, out long planetId)
    {
        list = sprayList;
        args = sprayArgs;
        planetId = ship?.PlanetId ?? 0;
        return (PatchShown || RoomShown) && sprayThere && viewReady && SprayWanted;
    }

    /// <summary>The foam that ship left, for its light water to go on with (<see cref="LightShip"/>). False: none.</summary>
    internal static bool FoamOf(long grid, out HullBox its, out IUavTexture map, out double seconds)
    {
        its = box;
        map = foams[foamNow];
        seconds = foamSeconds;
        return !Failed && foamThere && ship != null && ship.GridId == grid && !inRoom && !sinking && map != null && foamSeconds < FoamGone;
    }

    /// <summary>The trail goes on fading between two maps and after the ship has stopped. False: nothing left of it.</summary>
    private static bool FadeFoam()
    {
        bool left = foamThere && foamSeconds < FoamGone && foams[0] != null;
        box.H.FoamParams.X = left ? (float)Math.Exp(-foamSeconds / FoamFade) : 0;
        return left;
    }

    internal static void Clear(MyRenderContext rc, ISrvUavBuffer b) => rc.ClearUav(b, default(RawInt4));

    private static void WriteConstants(MyRenderContext rc) => WriteConstants(rc, ref k);
    internal static void WriteConstants(MyRenderContext rc, ref SimConstants k)
    {
        IConstantBuffer cb = rc.GetObjectCB(Marshal.SizeOf(typeof(SimConstants)));
        var m = MyMapping.MapDiscard(rc, cb);
        m.WriteAndPosition(ref k);
        m.Unmap();
        rc.DeviceContext.ComputeShader.SetConstantBuffer(SimSlot, cb.Buffer);
    }

    private static void WriteHull(MyRenderContext rc) => WriteHull(rc, ref box.H);
    internal static void WriteHull(MyRenderContext rc, ref HullConstants h)
    {
        IConstantBuffer cb = rc.GetObjectCB(Marshal.SizeOf(typeof(HullConstants)));
        var m = MyMapping.MapDiscard(rc, cb);
        m.WriteAndPosition(ref h);
        m.Unmap();
        rc.DeviceContext.ComputeShader.SetConstantBuffer(HullSlot, cb.Buffer);
    }

    /// <summary>What every kernel of a half reads. GetObjectCB's buffers may have been written since the last half.</summary>
    private static void BeginHalf(MyRenderContext rc)
    {
        WriteHull(rc);
        WriteConstants(rc);
        rc.ComputeShader.SetSampler(LinearSlot, MySamplerStateManager.Linear);
        rc.ComputeShader.SetSrv(FieldSlot, fieldTexture);
        rc.ComputeShader.SetSrv(SwellSlot, swellMap);
        rc.ComputeShader.SetSrv(ShutSlot, inRoom ? shutTexture : null);
    }

    /// <summary>The same for a ship with light water.</summary>
    internal static void Begin(MyRenderContext rc, ref SimConstants k, ref HullConstants h, ISrvBindable field, ISrvBindable swell)
    {
        WriteHull(rc, ref h);
        WriteConstants(rc, ref k);
        rc.ComputeShader.SetSampler(LinearSlot, MySamplerStateManager.Linear);
        rc.ComputeShader.SetSrv(FieldSlot, field);
        rc.ComputeShader.SetSrv(SwellSlot, swell);
        rc.ComputeShader.SetSrv(ShutSlot, null);
    }

    private static void MapSwell(MyRenderContext rc) => MapSwell(rc, swellMap, k.Nx * k.Nz);
    internal static void MapSwell(MyRenderContext rc, ISrvUavBuffer to, int columns)
    {
        rc.ComputeShader.SetSrv(SwellSlot, null);
        Run(rc, Kernel.Swell, Groups(columns), to);
        rc.ComputeShader.SetUav(0, null);
        rc.ComputeShader.SetSrv(SwellSlot, to);
    }

    private static void FirstHalf(MyRenderContext rc)
    {
        bool sort = step % SortEvery == 0;
        k.Frame = step;
        k.LooseCount = sort ? 0 : loosePerStep * seedsSinceSort;
        k.SeedLimit = loosePerStep * (sort ? 1 : seedsSinceSort + 1);
        BeginHalf(rc);
        MapSwell(rc);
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
        box.PlaceFoam((float)foamSeconds);
        BeginHalf(rc);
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
        if (inRoom)
            MakeSurface(rc);
        MakePatch(rc);          // around a room: the sea that runs to its hole
        MakeFoam(rc);
        ListSpray(rc);
        ListBubbles(rc);
        foamSeconds = 0;
    }

    internal static void Unbind(MyRenderContext rc)
    {
        var cs = rc.ComputeShader;
        cs.Set(null);
        for (int i = 0; i < 3; i++) cs.SetUav(i, null);
        for (int i = 0; i < 5; i++) cs.SetSrv(i, null);
        cs.SetSrv(SwellSlot, null);
        cs.SetSrv(FieldSlot, null);
        cs.SetSrv(ShutSlot, null);
        rc.DeviceContext.ComputeShader.SetConstantBuffer(SimSlot, null);
        rc.DeviceContext.ComputeShader.SetConstantBuffer(HullSlot, null);
        rc.DeviceContext.ComputeShader.SetConstantBuffer(LightShip.Slot, null);
    }

    // ---- the hull's volume on the GPU

    /// <summary>A 3D texture made here: the game has no manager for them, so a new device means a new one.</summary>
    internal sealed class FieldTexture : ISrvBindable, IDisposable
    {
        public readonly HullField Field;
        public readonly SharpDX.Direct3D11.Device Device;
        private readonly Texture3D texture;

        public FieldTexture(HullField field)
        {
            Field = field;
            Device = MyRender11.DeviceInstance;
            var data = GCHandle.Alloc(field.Distance, GCHandleType.Pinned);
            try
            {
                texture = new Texture3D(Device, new Texture3DDescription
                {
                    Width = field.Size.X, Height = field.Size.Y, Depth = field.Size.Z, MipLevels = 1, Format = Format.R16_SNorm,
                    Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
                }, new[] { new SharpDX.DataBox(data.AddrOfPinnedObject(), field.Size.X * 2, field.Size.X * field.Size.Y * 2) });
            }
            finally { data.Free(); }
            Srv = new ShaderResourceView(Device, texture);
        }

        public ShaderResourceView Srv { get; }
        public string Name => "WaterHullField";
        public SharpDX.Direct3D11.Resource Resource => texture;
        public Vector3I Size3 => Field.Size;
        public Vector2I Size => new Vector2I(Field.Size.X, Field.Size.Y);

        public void Dispose()
        {
            Srv.Dispose();
            texture.Dispose();
        }
    }

    private static FieldTexture fieldTexture;

    private static void UseField(HullField field)
    {
        if (fieldTexture != null && fieldTexture.Field == field && fieldTexture.Device == MyRender11.DeviceInstance)
            return;
        var old = fieldTexture;
        fieldTexture = new FieldTexture(field);
        old?.Dispose();
    }

    /// <summary>The box's move of this step (HullBox) on top of those since the last sort.</summary>
    private static void AddMove()
    {
        Vector4 m = box.H.BoxMove, a = k.AccMove;
        k.AccMove = new Vector4(m.X * a.X - m.Y * a.Y, m.Y * a.X + m.X * a.Y, m.X * a.Z - m.Y * a.W + m.Z, m.Y * a.Z + m.X * a.W + m.W);
        k.MovePending = 1;
    }

    // ---- a real ship

    private static HullState ship;
    private static WaterSnapshot shipWater;
    private static MatrixD shipWorld;
    private static long laidOutFor;
    private static Vector3I laidOutAhead, laidOutUp;
    private static Vector3 laidOutSize;
    private static bool tooWide;
    private static HullWaterDetail laidOutDetail;

    /// <summary>
    /// The ship, its sea and where it is drawn in this frame. The place comes from the renderer's own object of the grid:
    /// the game thread may already be a tick further than what is on the screen. False: there is none.
    /// </summary>
    private static bool Find(HullState its, WaterSnapshot[] waters)
    {
        ship = its;
        return Find(its, waters, ref shipWater, ref shipWorld);
    }

    internal static bool Find(HullState ship, WaterSnapshot[] waters, ref WaterSnapshot shipWater, ref MatrixD shipWorld)
    {
        shipWater = null;
        if (ship == null)
            return false;
        foreach (var w in waters)
            if (w.PlanetId == ship.PlanetId)
                shipWater = w;
        if (shipWater == null)
            return false;
        shipWorld = ship.World;
        var drawn = MyIDTracker<MyActor>.FindByID(ship.RenderId);
        if (drawn != null && Vector3D.DistanceSquared(drawn.LastWorldMatrix.Translation, ship.World.Translation) < 50 * 50)
            shipWorld = drawn.LastWorldMatrix;
        return true;
    }

    /// <summary>The ship's own box, around it wherever it sails. False: no ship to simulate.</summary>
    /// <param name="seconds">of game time since the last frame</param>
    private static bool PrepareShip(WaterSnapshot[] waters, double seconds)
    {
        if (!Find(HullShape.Current, waters) || ship.Above)
            return false;
        var f = ship.Field;
        Vector3 size = f.Max - f.Min;
        var detail = Config.Current.HullDetail;
        bool fine = detail == HullWaterDetail.Fine;
        if (laidOutFor != ship.GridId || laidOutDetail != detail || laidOutAhead != ship.Ahead || laidOutUp != ship.Up || (size - laidOutSize).AbsMax() > 2)
        {
            tooWide = !box.LayOut(ship, shipWater, shipWorld, fine, out float length, out float beam, out float draft);
            if (!tooLarge)
                laidOutRoom = null;     // the box is the ship's now. (A room that is too large is not asked again)
            laidOutFor = ship.GridId;
            laidOutSink = 0;
            laidOutDetail = detail;
            laidOutAhead = ship.Ahead;
            laidOutUp = ship.Up;
            laidOutSize = size;
            Release();
            Log.Info(tooWide ? $"Hull water: a hull of {length:F0} x {beam:F0} m is too wide to simulate"
                : $"Hull water: hull {length:F0} x {beam:F0} m, {draft:F1} m deep; box {box.Nx} x {box.Ny} x {box.Nz} cells of {box.Dx} m");
        }
        if (tooWide)
            return false;
        box.Run(ship, (float)seconds);
        return box.Place(ship, shipWater, shipWorld);
    }

    // ---- a ship that goes under (step 7c, D26)

    private const double SinkSpeed = 10;        // m/s, as BurstSpeed: 25 steps a second (looked at offline)
    private static bool sinking;
    private static int laidOutSink;
    /// <summary>How much of its water shows, and how much of a room's did in the last frame. From the one to the other without a jump.</summary>
    private static float sinkShown, roomLast;

    /// <summary>The same for a ship the sea closes over: a box that lies still around all of it. False: none does.</summary>
    private static bool PrepareSinking(WaterSnapshot[] waters, double seconds)
    {
        var its = HullShape.Current;
        if (its == null || its.Sinks <= 0 || !Config.Current.HullWater || !Find(its, waters))
            return false;
        var detail = Config.Current.HullDetail;
        bool fine = detail == HullWaterDetail.Fine;
        if (laidOutSink != ship.SinkNumber || laidOutDetail != detail)
        {
            laidOutSink = ship.SinkNumber;
            laidOutDetail = detail;
            laidOutFor = 0;
            if (!tooLarge)
                laidOutRoom = null;     // as in PrepareShip
            // A hold of hers, or of the half that broke off, was blown open and the sea still runs in: the same water goes on in the new box
            bool goesOn = particles?.Buffer != null && !particles.Buffer.IsDisposed && shutTexture != null && !starting && roomSteps > 0 && roomLast > 0.05f && ship.SinksBy(box.Last.Middle, box.Last.Reach);
            sinkShown = goesOn ? roomLast : 0;      // it may come late, with her deck under the calm sea already: that does not jump back then
            if (goesOn)
                TakeWater();
            else
                Release();
            tooWide = !box.LayOutSinking(ship, shipWater, shipWorld, fine, goesOn ? taken.Lay : (HullBox.Lay?)null, ship.Fell);
            if (tooWide)
                DropTaken();
            Log.Info(tooWide ? "Hull water: too large a ship to simulate how it goes under"
                : $"Hull water: a ship {(ship.Fell ? "falls into the sea" : "goes under")}; box {box.Nx} x {box.Ny} x {box.Nz} cells of {box.Dx} m" + (goesOn ? ", with the water that ran into her hold" : ""));
        }
        float change = 4 * (float)seconds;
        sinkShown += MathHelper.Clamp(ship.Sinks - sinkShown, -change, change);
        if (tooWide)
            return false;
        box.PlaceSinking(ship, shipWater, shipWorld, (float)seconds);
        strength = 0;
        moving = false;
        return true;
    }

    // ---- a room that floods (step 7b, D22)

    private static BurstState burst;
    private static HullField laidOutRoom;
    private static bool tooLarge;

    /// <summary>The same for the room of <see cref="DryRooms.Burst"/>. False: there is none, or it is too large and only its level rises.</summary>
    private static bool PrepareRoom(WaterSnapshot[] waters)
    {
        burst = DryRooms.Burst;
        if (burst == null || !Config.Current.Flooding || !Config.Current.HullWater)
            return false;
        if (!Find(burst.Ship, waters))
            return false;
        var detail = Config.Current.HullDetail;
        bool fine = detail == HullWaterDetail.Fine;
        if (laidOutRoom != burst.Room.Shut || laidOutDetail != detail)
        {
            laidOutRoom = burst.Room.Shut;
            laidOutDetail = detail;
            laidOutFor = laidOutSink = 0;
            Release();
            tooLarge = !box.LayOut(ship, burst.Room, shipWater, shipWorld, fine, burst.Floats);
            Vector3 size = burst.Room.RoomHigh - burst.Room.RoomLow;
            Log.Info($"Hull water: a room of {size.X:F0} x {size.Y:F0} x {size.Z:F0} m " + (tooLarge ? "is too large to simulate: its water only rises"
                : $"floods; box {box.Nx} x {box.Ny} x {box.Nz} cells of {box.Dx} m"));
        }
        if (tooLarge || !box.Place(ship, burst.Room, shipWater, shipWorld, burst.Number == 0))
            return false;
        strength = 0;
        moving = false;
        roomLast = (1 - burst.Calm) * box.RealSea;
        return true;
    }

    private static void MoveShip(long now)
    {
        box.Step(ship, shipWater, shipWorld, shipWater.WaveTimerAt(now), k.Dt);
        AddMove();
    }

    /// <summary>
    /// Whether the ship makes waves: only one that moves, so that a ship at rest costs nothing. The waves come and go
    /// softly, and go on for a while when it stops.
    /// </summary>
    private static bool MakesWaves(double seconds)
    {
        Vector3D v = ship.Velocity;
        float speed = (float)(v - box.Y * Vector3D.Dot(v, box.Y)).Length();
        moving = speed > (moving ? 1.5f : 2.5f) || moving && box.Lead.Running;
        strength = MathHelper.Clamp(strength + (float)seconds * (moving ? 1 : -0.25f), 0, 1);
        return moving || strength > 0;
    }
    /// <summary>How fast the hull goes through the water at the end that swings most when it turns (m/s).</summary>
    private static double SpeedInBox() => Math.Max(ship.Velocity.Length(), box.Lead.OverWater) + Math.Abs(Vector3D.Dot(ship.Spin, box.Y)) * 0.5 * box.Nx * box.Dx;

    private static bool moving;
    private static float strength;
    private static long lastFrame, restingSince;
    private static double pace = 1;             // game seconds in a second

    /// <summary>No waves to simulate: the next ones start from a calm sea, and after half a minute the memory is given back.</summary>
    private static void Rest(long now)
    {
        starting = true;
        halves = 0;
        strength = 0;
        box.Lead = default;
        box.DropMove();
        if (restingSince == 0)
            restingSince = now;
        else if (now - restingSince > 30 * Stopwatch.Frequency)
            ReleaseAll();
    }

    /// <summary>The camera is where a ship's waves may wash over it: whether it is under water is for each pixel to say.</summary>
    public static bool MayWash(Vector3D camera, double heightOverSea) => heightOverSea > -3 && heightOverSea < 2 && (PatchShown && box.Holds(camera) || Fleet.MayWash(camera));

    /// <summary>The highest these waves can reach over the sea (m), for culling. The box ends there.</summary>
    public static double Reach => PatchShown ? 4 : Fleet.Reach;
    private static volatile bool patchShown;
    private static bool foamShown;
    private static bool PatchShown => patchShown && !Failed;
    /// <summary>The sea is drawn with a ship's own waves and foam.</summary>
    public static bool FoamOnSea => PatchShown && !inRoom && Config.Current.Enabled;

    // ---- the sea's shaders: the patch (step 5) and the debug view (step 3)

    /// <summary>viewBound: the simulated ship is in what is bound now, and not only the <see cref="Fleet"/>.</summary>
    private static bool viewReady, viewBound, anyBound;

    /// <summary>For the sea's vertex and pixel stage and the underwater pass. The box where the ship is drawn in this frame, and behind it the <see cref="Fleet"/>.</summary>
    public static void BindView(MyRenderContext rc, Vector3D camera)
    {
        bool its = viewReady && !Failed, fleet = Fleet.Shown;
        if (!its && !fleet)
            return;
        var shown = default(HullConstants);
        if (its)
        {
            box.SetView(camera, 1.5f * k.Dt);
            shown = box.ForSea(RoomShown);
        }
        IConstantBuffer cb = rc.GetObjectCB(Marshal.SizeOf(typeof(HullConstants)) + Fleet.ConstantsSize);
        var m = MyMapping.MapDiscard(rc, cb);
        m.WriteAndPosition(ref shown);
        Fleet.Write(ref m, camera);
        m.Unmap();
        rc.DeviceContext.PixelShader.SetConstantBuffer(HullSlot, cb.Buffer);
        rc.DeviceContext.VertexShader.SetConstantBuffer(HullSlot, cb.Buffer);
        anyBound = true;
        if (fleet)
            Fleet.Bind(rc);
        if (!its)
            return;
        if (patchShown)
        {
            rc.VertexShader.SetSrv(PatchSlot, patches[4]);
            rc.PixelShader.SetSrv(PatchSlot, patches[4]);
        }
        if (foamShown)
            rc.PixelShader.SetSrv(FoamSlot, foams[foamNow]);
        if (Config.Current.DebugView == WaterDebugView.HullWater)
        {
            rc.PixelShader.SetSrv(SwellSlot, swellMap);
            rc.PixelShader.SetSrv(FieldSlot, fieldTexture);
        }
        viewBound = true;
    }

    /// <summary>For the water around the eye, after <see cref="BindView"/>: that eye may be in the room, under its simulated water.</summary>
    public static void BindBurst(MyRenderContext rc)
    {
        if (viewBound && RoomShown)
            rc.PixelShader.SetSrv(BurstSlot, surfaces[4]);
    }

    /// <summary>A ship that fell into the sea makes waves beyond the box in this frame (HullRing.hlsli), after <see cref="BindView"/>.</summary>
    public static bool Rings => viewBound && patchShown && box.RingReach > 0;

    /// <summary>Where on the screen a ship's waves and foam are in this frame (pixels), after <see cref="BindView"/>.</summary>
    public static Vector4 OnScreen(Vector3D camera, ref Matrix viewProj, Vector2 screen)
    {
        Vector4 rect = SeaParts.None;
        if (viewBound)
            box.Cover(ref rect, patchShown, foamShown, roomShown, camera, ref viewProj, screen);
        Fleet.Cover(ref rect, camera, ref viewProj, screen);
        return rect;
    }

    public static void UnbindView(MyRenderContext rc)
    {
        if (!anyBound)
            return;
        anyBound = viewBound = false;
        Fleet.Unbind(rc);
        rc.DeviceContext.PixelShader.SetConstantBuffer(HullSlot, null);
        rc.DeviceContext.VertexShader.SetConstantBuffer(HullSlot, null);
        rc.VertexShader.SetSrv(PatchSlot, null);
        rc.PixelShader.SetSrv(PatchSlot, null);
        rc.PixelShader.SetSrv(FoamSlot, null);
        rc.PixelShader.SetSrv(SwellSlot, null);
        rc.PixelShader.SetSrv(FieldSlot, null);
        rc.PixelShader.SetSrv(BurstSlot, null);
    }

    // ---- once per frame

    private static bool failed;
    private static long lastStamp;
    private static HullBox.StepTime stepTime;
    private static double halves;       // halves due
    private const double BurstSpeed = 15;       // m/s: water that shoots into a room wants all the steps there are

    public static bool Failed => failed || StateOf(0) == 3;

    /// <summary>A new session gets a fresh chance; the kernels stay compiled.</summary>
    public static void ResetForSession()
    {
        failed = false;
        patchShown = roomShown = false;
        laidOutRoom = null;
        burst = null;
        strength = 0;
        lastStamp = 0;
        laidOutFor = laidOutSink = 0;
        DropFoam();
    }

    /// <summary>The buffers for this layout and the hull's volume.</summary>
    private static void Ready(HullField field)
    {
        if (diffuse != null && (diffuse.Buffer == null || diffuse.Buffer.IsDisposed))
        {
            Forget();                           // a new device: the game has already thrown all of them away
            DisposePatches();
            DisposeFoam();
        }
        if (diffuse != null && k.Nx == box.Nx && k.Ny == box.Ny && k.Nz == box.Nz && k.Dx == box.Dx && inRoom == (shutTexture != null))
        {
            UseField(field);
            return;
        }
        Release();
        UseField(field);
        CheckConstantSizes();
        Allocate(box.Nx, box.Ny, box.Nz, box.Dx, box.Rest, inRoom ? 0 : Math.Max(4, (int)Math.Round((taken.Particles != null ? HullBox.TakenDeep : 2.5f) / box.Dx)));
        if (inRoom)
            shutTexture = new FieldTexture(burst.Room.Shut);
        starting = true;
        halves = 0;
        lastStamp = 0;
        box.DropMove();
        Log.Info($"Hull water: {k.Nx} x {k.Ny} x {k.Nz} cells of {k.Dx} m, {k.NumParticles} particle slots, {Megabytes()} MB");
    }

    private static bool starting;
    internal static bool SprayWanted => Config.Current.HullSpray && CostSweep.Override?.HullSpray != false;

    /// <summary>No sea in view in this frame: nothing ran (D12), so the last frame's waves are not where the ship is now.</summary>
    public static void Skip() => viewReady = patchShown = foamShown = roomShown = false;

    /// <summary>Runs what is due. Binds and unbinds only the compute stage.</summary>
    public static void Update(MyRenderContext rc, WaterSnapshot[] waters)
    {
        viewReady = patchShown = foamShown = roomShown = false;
        bool view = Config.Current.DebugView == WaterDebugView.HullWater;       // it shows what the simulation uses
        if (Failed)
            return;
        if (!view && !(Config.Current.SimulatesShips && CostSweep.Override?.HullWater != false))
        {
            ReleaseAll();
            laidOutFor = laidOutSink = 0;
            laidOutRoom = null;
            return;
        }
        try
        {
            if (!Compiled(0))
                return;
            long now = Stopwatch.GetTimestamp();
            double since = lastFrame == 0 ? 0 : (now - lastFrame) / (double)Stopwatch.Frequency;
            double passed = Math.Min(since, 0.1) * pace;
            inRoom = !view && PrepareRoom(waters);
            if (!inRoom && burst == null)
                laidOutRoom = null;
            sinking = !inRoom && !view && PrepareSinking(waters, passed);
            bool there = inRoom || sinking || PrepareShip(waters, passed);
            if (there)
                pace = shipWater.TicksPerSecond / 60;
            lastFrame = now;
            foamSeconds += since * pace;
            if (!there || !inRoom && !sinking && !MakesWaves(passed) && !view)
            {
                Rest(now);
                box.H.PatchParams = Vector4.Zero;
                viewReady = foamShown = FadeFoam();     // the trail outlives the waves
                return;
            }
            restingSince = 0;
            Ready(ship.Field);
            if (inRoom)
                box.SetRoom(burst, shipWater, shipWorld, shipWater.WaveTimerAt(now));
            double seconds = lastStamp == 0 ? 0 : (now - lastStamp) / (double)Stopwatch.Frequency;
            lastStamp = now;
            if (seconds > 0.5)
                box.DropMove();                 // out of view for a while: the box's move since then is dropped (D12)
            seconds *= shipWater.TicksPerSecond / 60;     // game time: slower with the simulation, still while paused
            stepTime.SetSpeed(inRoom ? BurstSpeed : sinking ? box.Falls ? Math.Max(SinkSpeed, Math.Abs(Vector3D.Dot(ship.Velocity, box.Y))) : SinkSpeed : SpeedInBox(), box.Dx, sinking && box.Falls);
            stepTime.Add(seconds);
            if (starting)
            {
                stepTime.Reset();
                k.Dt = (float)stepTime.Now;
                MoveShip(now);
                k.MovePending = 0;
                k.AccMove = new Vector4(1, 0, 0, 0);
                Start(rc);
                starting = false;
            }
            // Two halves at most are owed, never a pile of steps: a slow frame rate makes fewer and longer ones (StepTime).
            halves = Math.Min(halves + seconds * 2 / stepTime.Usual, 2);
            for (; halves >= 1; halves--)
            {
                bool second = secondHalfPending;
                if (!second)
                {
                    stepTime.Next();
                    k.Dt = (float)stepTime.Now;
                    MoveShip(now);
                }
                GpuTimer.HullBegin(rc, second);
                if (second)
                    SecondHalf(rc);
                else
                    FirstHalf(rc);
                GpuTimer.HullEnd(rc, second);
                secondHalfPending = !second;
            }
            // The debug view compares the plain sea with the simulation's swell
            // Once the room is gone, the sea shows all of its water
            roomShown = inRoom && roomSteps > 0 && burst.Number != 0;
            patchShown = !view && (inRoom ? roomSteps > 0 : sinking || strength > 0);
            if (patchShown)
                BlendPatch(rc);
            if (roomShown)
                BlendSurface(rc);
            if (!patchShown)
                box.H.PatchParams = Vector4.Zero;
            foamShown = !view && FadeFoam();
            if (!foamShown)
                box.H.FoamParams = Vector4.Zero;
            Unbind(rc);
            viewReady = true;
        }
        catch (Exception e)
        {
            failed = true;
            viewReady = patchShown = foamShown = roomShown = false;
            try { Unbind(rc); } catch { }
            Log.Error(e, "Hull water failed; switched off for this session (the sea stays)");
            try { DropTaken(); } catch { }
        }
    }

    private static IReadBuffer readBack;
    private static bool readPending;
    private static readonly int[] counts = new int[16];

    /// <summary>
    /// With GpuTiming, render thread, every few seconds: how much water there is, so that a cost is never read off a box
    /// that has run dry. Copied now, read at the next call: seconds later, so nothing waits. "" without news.
    /// </summary>
    public static string TakeCounts()
    {
        if (Failed || diffuse?.Buffer == null)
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

    /// <summary>The foam too: nothing of it is left to see, or nobody wants it.</summary>
    private static void ReleaseAll()
    {
        Release();
        DropTaken();
        if (foams[0] != null)
            DisposeFoam();
    }

    private static void Release()
    {
        if (diffuse != null)
            Free();
    }

    private static void Free()
    {
        MyManagers.Buffers.Dispose(owned.ToArray());
        MyManagers.Buffers.Dispose(sprayArgs, bubbleArgs);
        sprayThere = bubblesThere = false;
        DisposePatches();
        Forget();
        strength = 0;
        moving = false;
        fieldTexture?.Dispose();
        fieldTexture = null;
        Log.Info("Hull water: off, its memory is free again");
    }

    /// <summary>None of them is there any more.</summary>
    private static void Forget()
    {
        owned.Clear();
        particles = diffuse = whiteCounter = null;
    }

    private static int Megabytes()
    {
        long bytes = 0;
        foreach (var b in owned)
            bytes += b.Description.SizeInBytes;
        return (int)(bytes >> 20);
    }

    /// <summary>GetObjectCB has one buffer per size: two of ours with the same size would overwrite each other.</summary>
    internal static void CheckConstantSizes()
    {
        foreach (int own in new[] { Marshal.SizeOf(typeof(SimConstants)), Marshal.SizeOf(typeof(HullConstants)), Marshal.SizeOf(typeof(HullConstants)) + Fleet.ConstantsSize, Marshal.SizeOf(typeof(LightConstants)) })
        {
            if (own == WaterRenderer.GlobalsSize || own == WaterRenderer.InstancesSize || own == WaterLights.CbSize)
                throw new InvalidOperationException($"a constant buffer of {own} bytes is already in use");
        }
    }
}
