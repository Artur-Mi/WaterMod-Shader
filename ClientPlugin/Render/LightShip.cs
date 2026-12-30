using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;
using Kernel = ClientPlugin.Render.HullFluid.Kernel;

namespace ClientPlugin.Render;

/// <summary>
/// The waves, foam and spray of one ship without the simulation (docs/milestones/contact.md, C7 and C10). Its kernels (Shaders/HullLightCS.hlsl) fill a
/// height patch and a pool of drops as the simulation would; all that is drawn from them is the same code. There is no water in it that could burst into a
/// room or close over a ship. A whole step runs in one frame: it costs less than half of one of the simulation's.
///
/// One of the ships of the <see cref="Fleet"/>, which says when it steps and shows what it makes. Its buffers are as large as the largest box needs, so
/// another ship can have them. Render side: no allocation but for a new ship.
/// </summary>
internal sealed class LightShip
{
    public const int Slot = 13;                 // b13 (compute)
    /// <summary>Texels of a height patch each way at most: FLEET_PATCH (Fleet.hlsli).</summary>
    public const int PatchMost = 256;
    private const int Pool = 1 << 17;           // drops; half as many ran out after 3 s and took the wake's foam with them
    private const double Near = 60;             // m from the camera: from there on half as many steps do, and no spray (Cheap)
    // s a step. The waves are exact for any (HullLightCS.hlsl), and the foam as much: only how smoothly it follows the ship depends on it
    private const double Often = 1.0 / 30, Simple = 1.0 / 20, Seldom = 1.0 / 15, OutOfView = 1.0 / 10;

    /// <summary>What all of them write in between, one after the other.</summary>
    public sealed class Shared
    {
        public ISrvUavBuffer Draft, Push, Bow, Lines, FoamSum;
        public IUavTexture Raw, Drawn;
    }

    /// <summary>Which layer of the fleet's pictures is its.</summary>
    public readonly int Layer;
    /// <summary>The ship it is for; 0: free. The game thread reads it, too.</summary>
    public long GridId { get => System.Threading.Volatile.Read(ref gridId); private set => System.Threading.Volatile.Write(ref gridId, value); }
    private long gridId;
    public readonly HullBox Box = new HullBox { Light = true };
    /// <summary>In this frame: it makes waves; there is foam of it; how many steps are due.</summary>
    public volatile bool Waves;
    public bool Foam;
    public double Due;
    /// <summary>Set by the fleet: it was among the ships of this frame.</summary>
    public bool There;
    /// <summary>Set by the fleet: some of it is on the screen, as far as this frame's sea has been drawn; and none was in the last frame.</summary>
    public bool Seen, Unseen;
    /// <summary>The variant for HullDetail Simple and for ships further off: fewer steps, and no spray or bubbles. The foam map still has their white.</summary>
    private bool cheap;

    private readonly LightLay lay = new LightLay();
    private HullBox.StepTime stepTime;
    private HullFluid.SimConstants k;
    private HullState ship;
    private WaterSnapshot water;
    private MatrixD world;
    private HullFluid.FieldTexture field;
    private readonly List<ISrvUavBuffer> owned = new List<ISrvUavBuffer>();
    private ISrvUavBuffer diffuse, whiteCounter, swell, heights, waves, churn, churnBefore, sprayList, bubbleList;
    private IIndirectResourcesBuffer sprayArgs, bubbleArgs;
    private IUavTexture before, now, foam, foamBefore;
    private bool starting, moving, stepped, sprayThere, bubblesThere, foamThere, foamNew, tooWide;
    private float strength;
    private double foamSeconds, pace = 1;
    private int step;
    private Vector3I laidOutAhead, laidOutUp;
    private Vector3 laidOutSize;

    public LightShip(int layer) => Layer = layer;

    /// <summary>Its buffers are there, and the device they are on.</summary>
    public bool HasMemory => diffuse != null;
    public long PlanetId => ship?.PlanetId ?? 0;
    /// <summary>It is another ship's from here on.</summary>
    public void Take(MyRenderContext rc, HullState its)
    {
        Forget();
        GridId = its.GridId;
        // The ship was the simulated one until now: its foam goes on fading where it is
        if (!HullFluid.FoamOf(its.GridId, out HullBox from, out IUavTexture map, out double seconds) || !Ready())
            return;
        Box.TakeFoam(from);
        rc.CopyResource(map, foam);
        foamSeconds = seconds;
        foamThere = foamNew = true;
    }

    /// <summary>The slot is free again; its buffers stay for the next one.</summary>
    public void Forget()
    {
        GridId = 0;
        ship = null;
        water = null;
        Calm();
        Box.DropFoam();
        Foam = foamThere = foamNew = false;
        foamSeconds = 0;
        laidOutSize = Vector3.Zero;
        laidOutAhead = laidOutUp = Vector3I.Zero;
        tooWide = false;
    }

    /// <summary>No waves: the next ones start from a calm sea.</summary>
    private void Calm()
    {
        Waves = stepped = moving = sprayThere = bubblesThere = false;
        starting = true;
        strength = 0;
        Due = 0;
        Box.Lead = default;
        Box.DropMove();
    }

    /// <summary>Once a frame, before the steps: where the ship is now, and whether it makes waves.</summary>
    /// <param name="state">null: it is none of those that are followed any more</param>
    /// <param name="leaves">another water has taken over: this one runs out</param>
    /// <param name="since">s since the last frame, of the clock</param>
    public void Next(HullState state, bool leaves, WaterSnapshot[] waters, double since, Vector3D camera)
    {
        Waves = false;
        ship = state;
        bool there = HullFluid.Find(state, waters, ref water, ref world);
        if (there)
            pace = water.TicksPerSecond / 60;
        foamSeconds += since * pace;
        float passed = (float)(Math.Min(since, 0.1) * pace);
        if (!there || state.Above || !Place(passed) || !MakesWaves(passed, leaves))
        {
            Calm();
            return;
        }
        if (since > 0.5)
            Box.DropMove();                     // out of view for a while (D12)
        double seconds = since * pace;
        bool simple = Config.Current.HullDetail == HullWaterDetail.Simple;
        double off = Vector3D.Distance(world.Translation, camera) - Reach;
        bool far = off > (cheap && !simple ? Near - 5 : Near);         // not to and fro at the border
        cheap = simple || far;
        stepTime.SetEvery(Unseen ? OutOfView : far ? Seldom : simple ? Simple : Often);
        stepTime.Add(seconds);
        Due += Math.Min(seconds, 0.5) / stepTime.Usual;
        Waves = stepped;
    }

    private double Reach => 0.5 * Math.Max(Box.Nx, Box.Nz) * Box.Dx;

    private bool Place(float seconds)
    {
        Vector3 size = ship.Field.Max - ship.Field.Min;
        if (laidOutAhead != ship.Ahead || laidOutUp != ship.Up || (size - laidOutSize).AbsMax() > 2)
        {
            laidOutAhead = ship.Ahead;
            laidOutUp = ship.Up;
            laidOutSize = size;
            tooWide = !Box.LayOutLight(ship, water, world, out float length, out float beam, out float draft);
            starting = true;
            stepped = false;
            Log.Info(tooWide ? $"Hull water: a hull of {length:F0} x {beam:F0} m is too wide for light water"
                : $"Hull water: light, hull {length:F0} x {beam:F0} m, {draft:F1} m deep; box {Box.Nx} x {Box.Nz} cells of {Box.Dx} m");
        }
        if (tooWide)
            return false;
        Box.Run(ship, seconds);
        return Box.Place(ship, water, world);
    }

    /// <summary>As HullFluid.MakesWaves.</summary>
    private bool MakesWaves(float seconds, bool leaves)
    {
        Vector3D v = ship.Velocity;
        float speed = (float)(v - Box.Y * Vector3D.Dot(v, Box.Y)).Length();
        moving = !leaves && ship.Sinks <= 0 && (speed > (moving ? 1.5f : 2.5f) || moving && Box.Lead.Running);     // it knows only ships that float
        strength = MathHelper.Clamp(strength + seconds * (moving ? 1 : leaves ? -1 : -0.25f), 0, 1);
        return moving || strength > 0;
    }

    /// <summary>One step of its water.</summary>
    /// <param name="timer">the clock (Stopwatch) of this frame</param>
    public void Step(MyRenderContext rc, Shared by, long timer)
    {
        if (!Ready())
            return;
        if (field == null || field.Field != ship.Field || field.Device != MyRender11.DeviceInstance)
        {
            var old = field;
            field = new HullFluid.FieldTexture(ship.Field);
            old?.Dispose();
        }
        if (starting)
        {
            stepTime.Reset();
            Constants();
            Box.DropMove();
            lay.Start();
            Move(timer);
            foreach (var b in owned)
                HullFluid.Clear(rc, b);
            rc.ClearUav(before, default(RawInt4));
            rc.ClearUav(now, default(RawInt4));
            step = 0;
            starting = false;
        }
        stepTime.Next();
        k.Dt = (float)stepTime.Now;
        Move(timer);
        Box.PlaceFoam((float)foamSeconds);
        k.Frame = step++;
        Run(rc, by);
        foamSeconds = 0;
        foamThere = foamNew = stepped = Waves = true;
        Due = Math.Min(Due - 1, 0.999);         // never a pile of steps: fewer and longer ones
    }

    private void Move(long timer)
    {
        double waveTimer = water.WaveTimerAt(timer);
        Box.Step(ship, water, world, waveTimer, k.Dt);
        lay.Step(Box.H.BoxMove, k.Dx, Box.Float(ship, water, world, waveTimer), 1, k.Dt);
    }

    /// <summary>As HullFluid.Allocate has them for the simulation, with no particles.</summary>
    private void Constants()
    {
        int nx = Box.Nx, ny = Box.Ny, nz = Box.Nz;
        float dx = Box.Dx, share = Math.Min((float)Math.Pow(dx / 0.5, 3), 1);
        k = new HullFluid.SimConstants
        {
            Nx = nx, Ny = ny, Nz = nz, Dx = dx, Dt = (float)stepTime.Now, Gravity = 9.81f, Omega = 1.7f, PPC = 8, RestY = Box.Rest / dx, Boundary = 3,
            SpongeCells = HullBox.Strip(dx), SpongeRate = 4, BandY = Box.Rest / dx - Math.Max(4, (int)Math.Round(2.5f / dx)), AccMove = new Vector4(1, 0, 0, 0), NumDiffuse = Pool,
            WhiteK = new Vector4(10 * share, 20 * share, 10 * share, 0.1f), WhiteTauA = new Vector4(10, 30, 0.2f, 1), WhiteTauB = new Vector4(5, 30, 0.5f, 5),
            WhiteMisc = new Vector4(8, 0.3f, 10, 0.25f), WhitePhi = new Vector4(0.2f, 0.8f, 0, 0),
        };
    }

    private void Run(MyRenderContext rc, Shared by)
    {
        const int n = LightLay.N, groups = n / 8;
        HullFluid.Begin(rc, ref k, ref Box.H, field, swell);
        IConstantBuffer cb = rc.GetObjectCB(Marshal.SizeOf(typeof(LightConstants)));
        var m = MyMapping.MapDiscard(rc, cb);
        m.WriteAndPosition(ref lay.K);
        m.Unmap();
        rc.DeviceContext.ComputeShader.SetConstantBuffer(Slot, cb.Buffer);

        // The waves: where the hull pushes, what that raises and lowers, and all of them moved on
        HullFluid.MapSwell(rc, swell, k.Nx * k.Nz);
        Run(rc, Kernel.LightDraft, groups, groups, by.Draft);
        HullFluid.Clear(rc, by.Bow);
        Run(rc, Kernel.LightPush, groups, groups, by.Push, by.Bow, by.Draft);
        Run(rc, Kernel.LightSource, groups, groups, by.Lines, null, by.Push, heights, churn, by.Bow);
        Run(rc, Kernel.LightRows, n, 1, by.Lines);
        Run(rc, Kernel.LightColumns, n / 2, 1, by.Lines, waves);
        Run(rc, Kernel.LightBack, n, 1, heights, null, by.Lines);

        // The drops
        (churn, churnBefore) = (churnBefore, churn);
        HullFluid.Clear(rc, churn);
        Run(rc, Kernel.LightDrops, HullFluid.Groups(Pool), 1, diffuse, churn, heights, churnBefore, by.Bow);
        Run(rc, Kernel.LightThrow, groups, groups, diffuse, whiteCounter, heights, by.Push);

        // What is drawn of it all
        HullFluid.RunOver(rc, Kernel.LightPatch, 2 * k.Nx, 2 * k.Nz, by.Raw, heights);
        (before, now) = (now, before);
        HullFluid.RunOver(rc, Kernel.PatchSlope, 2 * k.Nx, 2 * k.Nz, now, by.Raw, before);
        HullFluid.Clear(rc, by.FoamSum);
        HullFluid.Run(rc, Kernel.FoamSplat, HullFluid.Groups(Pool), by.FoamSum, t0: diffuse);
        (foam, foamBefore) = (foamBefore, foam);
        HullFluid.RunOver(rc, Kernel.Foam, HullBox.FoamN, HullBox.FoamN, foam, by.FoamSum, foamBefore);
        bool wanted = HullFluid.SprayWanted && !cheap;
        sprayThere = wanted;
        if (wanted)
        {
            rc.ComputeShader.SetUav(1, null);
            rc.ClearUav(sprayArgs, default(RawInt4));
            HullFluid.RunSpray(rc, Kernel.SprayDrops, Pool, sprayList, sprayArgs, diffuse, null);
        }
        bubblesThere = wanted && HullFluid.EyeLow;
        if (bubblesThere)
        {
            rc.ComputeShader.SetUav(1, null);
            rc.ClearUav(bubbleArgs, default(RawInt4));
            HullFluid.RunSpray(rc, Kernel.BubbleList, Pool, bubbleList, bubbleArgs, diffuse, foam);
        }
    }

    private static void Run(MyRenderContext rc, Kernel kernel, int x, int y, ISrvUavBuffer u0, ISrvUavBuffer u1 = null,
        ISrvUavBuffer t0 = null, ISrvUavBuffer t1 = null, ISrvUavBuffer t2 = null, ISrvUavBuffer t3 = null)
    {
        var cs = rc.ComputeShader;
        cs.SetUav(0, null); cs.SetUav(1, null); cs.SetUav(2, null);
        cs.SetSrv(0, t0); cs.SetSrv(1, t1); cs.SetSrv(2, t2); cs.SetSrv(3, t3); cs.SetSrv(4, null);
        cs.SetUav(0, u0); cs.SetUav(1, u1);
        cs.Set(HullFluid.ShaderOf(kernel));
        rc.Dispatch(x, y, 1);
    }

    /// <summary>After the steps: this frame's waves, between the last two steps, and new foam, into the fleet's pictures.</summary>
    public void Show(MyRenderContext rc, Shared by, Fleet.Stack patches, Fleet.Stack foams)
    {
        if (Waves)
        {
            Box.H.PatchParams = new Vector4((float)MathHelper.Clamp(Due, 0, 1), strength, k.Dt, Box.Lead.Speed);
            HullFluid.Begin(rc, ref k, ref Box.H, null, null);
            HullFluid.RunOver(rc, Kernel.PatchBlend, 2 * k.Nx, 2 * k.Nz, by.Drawn, before, now);
            rc.ComputeShader.SetUav(0, null);
            patches.Put(rc, by.Drawn, Layer, 2 * k.Nx, 2 * k.Nz);
        }
        else
            Box.H.PatchParams = Vector4.Zero;
        // The trail outlives the waves
        Foam = foamThere && foamSeconds < HullFluid.FoamGone;
        Box.H.FoamParams.X = Foam ? (float)Math.Exp(-foamSeconds / HullFluid.FoamFade) : 0;
        if (foamNew && Foam)
        {
            rc.ComputeShader.SetUav(0, null);
            foams.Put(rc, foam, Layer, HullBox.FoamN, HullBox.FoamN);
            foamNew = false;
        }
        if (!Foam)
            foamThere = false;
        if (!There && !Waves && !Foam)
            Forget();
    }

    /// <summary>The pictures are new ones: they have nothing of its foam yet.</summary>
    public void ShowAgain() => foamNew = foamThere;

    /// <summary>For Fleet.hlsli.</summary>
    public void Write(ref MyMapping m, Vector3D camera)
    {
        Vector4 none = Vector4.Zero;
        if (!Waves && !Foam)
        {
            for (int i = 0; i < Fleet.Parts; i++) m.WriteAndPosition(ref none);
            return;
        }
        SetView(camera);
        var box = new Vector4(2 / Box.Dx, 2 * Box.Nx, 2 * Box.Nz, Waves ? 1 : 0);
        var map = new Vector4(Box.H.FoamParams.X, Box.H.FoamParams.Y, Box.H.FoamParams.Z, Box.FoamTexel);
        m.WriteAndPosition(ref Box.H.BoxAxisX);
        m.WriteAndPosition(ref Box.H.BoxAxisZ);
        m.WriteAndPosition(ref box);
        m.WriteAndPosition(ref Box.H.FoamAxisU);
        m.WriteAndPosition(ref Box.H.FoamAxisV);
        m.WriteAndPosition(ref map);
    }

    // The sea shows the time between the last two steps: a step behind
    private void SetView(Vector3D camera) => Box.SetView(camera, k.Dt);

    /// <summary>What there is to draw of its drops, or of its bubbles, over that sea. False: none.</summary>
    public bool Drops(bool below, long planet, out ISrvBindable list, out IBuffer args)
    {
        list = below ? bubbleList : sprayList;
        args = below ? bubbleArgs : sprayArgs;
        return Waves && (below ? bubblesThere : sprayThere) && HullFluid.SprayWanted && !cheap && PlanetId == planet;
    }

    /// <summary>Its box for the shaders of its drops, in the place of the sea's constants.</summary>
    public void BindBox(MyRenderContext rc, Vector3D camera)
    {
        SetView(camera);
        IConstantBuffer cb = rc.GetObjectCB(Marshal.SizeOf(typeof(HullConstants)));
        var m = MyMapping.MapDiscard(rc, cb);
        var shown = Box.ForSea(false);
        m.WriteAndPosition(ref shown);
        m.Unmap();
        rc.DeviceContext.VertexShader.SetConstantBuffer(HullFluid.HullSlot, cb.Buffer);
        rc.DeviceContext.PixelShader.SetConstantBuffer(HullFluid.HullSlot, cb.Buffer);
    }

    // ---- its memory: 11 MB

    private ISrvUavBuffer Make(string name, int elements, int stride)
    {
        var buffer = MyManagers.Buffers.CreateSrvUav("WaterLight" + name + Layer, elements, stride);
        owned.Add(buffer);
        return buffer;
    }

    private static IUavTexture MakeTexture(string name, int size, Format format) => MyManagers.RwTextures.CreateUav(name, size, size, format);

    /// <summary>Makes them when they are not there, or were on another device. The foam of a new one is none.</summary>
    private bool Ready()
    {
        if (diffuse != null && (diffuse.Buffer == null || diffuse.Buffer.IsDisposed))
        {
            owned.Clear();                      // a new device: the game has already thrown all of them away
            diffuse = null;
            DisposeTextures();
        }
        if (diffuse != null)
            return true;
        const int n = LightLay.N * LightLay.N;
        diffuse = Make("Diffuse", Pool, 32);
        whiteCounter = Make("WhiteCounter", 8, 4);
        swell = Make("Swell", PatchMost / 2 * (PatchMost / 2), 16);
        heights = Make("Heights", n, 4);
        waves = Make("Waves", n, 16);
        churn = Make("Churn", n, 4);
        churnBefore = Make("ChurnBefore", n, 4);
        sprayList = Make("SprayList", HullFluid.SprayMost, 36);
        bubbleList = Make("BubbleList", HullFluid.BubblesMost, 36);
        sprayArgs = MyManagers.Buffers.CreateIndirectArgsBuffer("WaterLightSprayArgs" + Layer, 4, 4);
        bubbleArgs = MyManagers.Buffers.CreateIndirectArgsBuffer("WaterLightBubbleArgs" + Layer, 4, 4);
        before = MakeTexture("WaterLightPatchA" + Layer, PatchMost, Format.R16G16B16A16_Float);
        now = MakeTexture("WaterLightPatchB" + Layer, PatchMost, Format.R16G16B16A16_Float);
        foam = MakeTexture("WaterLightFoamA" + Layer, HullBox.FoamN, Format.R16G16_Float);
        foamBefore = MakeTexture("WaterLightFoamB" + Layer, HullBox.FoamN, Format.R16G16_Float);
        starting = true;
        stepped = foamThere = false;
        Box.DropFoam();
        return true;
    }

    private void DisposeTextures()
    {
        MyManagers.RwTextures.DisposeTex(ref before);
        MyManagers.RwTextures.DisposeTex(ref now);
        MyManagers.RwTextures.DisposeTex(ref foam);
        MyManagers.RwTextures.DisposeTex(ref foamBefore);
        field?.Dispose();
        field = null;
    }

    public void Release()
    {
        Forget();
        if (diffuse == null)
            return;
        MyManagers.Buffers.Dispose(owned.ToArray());
        MyManagers.Buffers.Dispose(sprayArgs, bubbleArgs);
        owned.Clear();
        diffuse = null;
        DisposeTextures();
    }
}
