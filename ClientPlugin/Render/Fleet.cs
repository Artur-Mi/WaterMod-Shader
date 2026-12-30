using System;
using System.Diagnostics;
using ClientPlugin.Bridge;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// The ships with light water (<see cref="LightShip"/>; docs/milestones/contact.md, C10): all that <see cref="HullShape.Others"/> follows, and with
/// HullDetail Light or Simple the first one, too. Each has waves and foam of its own, in one layer of two stacks of pictures; the sea adds them up
/// (Shaders/Fleet.hlsli).
///
/// Runs right before <see cref="HullFluid"/>, on the same thread and context, and borrows its kernels. It fails alone: an error switches only this off for the
/// session.
/// </summary>
public static class Fleet
{
    public const int Most = 8;                              // FLEET_MOST (HullField.hlsli)
    internal const int Parts = 6;                           // Vector4 of each
    /// <summary>Behind HullConstants in b12, for the sea only.</summary>
    internal const int ConstantsSize = 16 * (1 + Parts * Most);
    // Past the 32 places the game's own state cache knows, so they are bound on the device's context (docs/architecture.md)
    private const int PatchesSlot = 32, FoamsSlot = 33;     // t32, t33
    private const int StepsInAFrame = 2;                    // 0.7 ms each in the game (GTX 1050 Ti)
    private const double KeepFor = 30;                      // s without a ship: then the memory is given back

    /// <summary>One picture for each ship.</summary>
    internal sealed class Stack : IDisposable
    {
        public readonly SharpDX.Direct3D11.Device Device = MyRender11.DeviceInstance;
        public readonly ShaderResourceView Srv;
        private readonly Texture2D texture;

        public Stack(int size, Format format)
        {
            texture = new Texture2D(Device, new Texture2DDescription
            {
                Width = size, Height = size, ArraySize = Most, MipLevels = 1, Format = format, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            });
            Srv = new ShaderResourceView(Device, texture);
        }

        public void Put(MyRenderContext rc, IUavTexture from, int layer, int width, int height) =>
            rc.DeviceContext.CopySubresourceRegion(from.Resource, 0, new ResourceRegion(0, 0, 0, width, height, 1), texture, layer);

        public void Dispose()
        {
            Srv.Dispose();
            texture.Dispose();
        }
    }

    private static readonly LightShip[] ships = Make();
    private static LightShip[] Make()
    {
        var all = new LightShip[Most];
        for (int i = 0; i < Most; i++) all[i] = new LightShip(i);
        return all;
    }

    private static LightShip.Shared shared;
    private static Stack patches, foams;
    private static bool failed;
    private static long lastFrame, idleSince;
    private static volatile bool shown;
    private static int shownMost;               // layers to look at
    private static int steps;
    private static bool marked;                 // the sea of the last frame was drawn, with all that is seen of them

    public static bool Failed => failed || HullFluid.StateOf(1) == 3;
    /// <summary>There is something of it in the sea of this frame.</summary>
    public static bool Shown => shown && !Failed;

    /// <summary>For how many ships; 0: off.</summary>
    private static int Wanted()
    {
        var config = Config.Current;
        if (!config.HullWater || CostSweep.Override?.HullWater == false || config.DebugView == WaterDebugView.HullWater)
            return 0;
        return Math.Min((int)config.OtherShips + (config.SimulatesShips ? 0 : 1), Most);
    }

    public static void ResetForSession()
    {
        failed = shown = false;
        lastFrame = 0;
        foreach (var its in ships) its.Forget();
    }

    /// <summary>No sea in view in this frame.</summary>
    public static void Skip() => shown = false;

    /// <summary>Follows the ships and runs the steps that are due. Binds and unbinds only the compute stage.</summary>
    public static void Update(MyRenderContext rc, WaterSnapshot[] waters, Vector3D camera)
    {
        shown = false;
        if (Failed)
            return;
        int wanted = Wanted();
        if (wanted == 0)
        {
            ReleaseAll();
            return;
        }
        try
        {
            // In this order: a ship that is no longer the first one is among the others before that changes
            var first = HullShape.Current;
            var others = HullShape.Others;
            bool light = !Config.Current.SimulatesShips;
            foreach (var its in ships)
            {
                its.There = false;
                its.Unseen = marked && !its.Seen;
                its.Seen = false;
            }
            marked = false;
            if (light && first != null && !first.Above)
                Enlist(rc, first, ref wanted);
            foreach (var other in others)
                if (first == null || other.GridId != first.GridId)
                    Enlist(rc, other, ref wanted);

            long now = Stopwatch.GetTimestamp();
            double since = lastFrame == 0 ? 0 : (now - lastFrame) / (double)Stopwatch.Frequency;
            lastFrame = now;
            bool any = false;
            foreach (var its in ships)
            {
                long id = its.GridId;
                if (id == 0)
                    continue;
                any = true;
                // The first ship may have been one of these until now: its waves here run out while the simulated ones rise
                bool leaves = !light && first != null && first.GridId == id;
                its.Next(leaves ? first : StateOf(id, first, others, light), leaves, waters, since, camera);
            }
            if (!any)
            {
                if (idleSince == 0) idleSince = now;
                else if (now - idleSince > KeepFor * Stopwatch.Frequency) ReleaseAll();
                return;
            }
            idleSince = 0;
            if (!HullFluid.Compiled(1) || !Ready())
                return;

            GpuTimer.FleetBegin(rc);
            int ran = 0;
            for (; ran < StepsInAFrame; ran++)
            {
                LightShip next = null;
                foreach (var its in ships)
                    if (its.Due >= 1 && (next == null || its.Due > next.Due)) next = its;
                if (next == null)
                    break;
                next.Step(rc, shared, now);
            }
            steps += ran;
            shownMost = 0;
            foreach (var its in ships)
            {
                if (its.GridId == 0)
                    continue;
                its.Show(rc, shared, patches, foams);
                if (its.Waves || its.Foam) shownMost = its.Layer + 1;
            }
            GpuTimer.FleetEnd(rc);
            HullFluid.Unbind(rc);
            shown = shownMost > 0;
        }
        catch (Exception e)
        {
            failed = true;
            shown = false;
            try { HullFluid.Unbind(rc); } catch { }
            Log.Error(e, "The water of the other ships failed; switched off for this session (the sea stays)");
        }
    }

    private static HullState StateOf(long id, HullState first, HullState[] others, bool light)
    {
        if (light && first != null && first.GridId == id && !first.Above)
            return first;
        foreach (var other in others)
            if (other.GridId == id) return other;
        return null;
    }

    /// <summary>Sees to it that this ship has a place.</summary>
    private static void Enlist(MyRenderContext rc, HullState ship, ref int wanted)
    {
        if (wanted-- <= 0)
            return;
        LightShip free = null, old = null;
        foreach (var its in ships)
        {
            if (its.GridId == ship.GridId)
            {
                its.There = true;
                return;
            }
            if (its.GridId == 0) free ??= its;
            else if (!its.There && !its.Waves) old ??= its;     // only foam that fades
        }
        free ??= old;
        if (free == null)
            return;
        free.Take(rc, ship);
        free.There = true;
    }

    private static bool Ready()
    {
        if (shared != null && (shared.Draft.Buffer == null || shared.Draft.Buffer.IsDisposed || patches.Device != MyRender11.DeviceInstance))
        {
            shared = null;                      // a new device: the game has already thrown its buffers away
            DisposeStacks();
        }
        if (shared != null)
            return true;
        HullFluid.CheckConstantSizes();
        const int n = LightLay.N * LightLay.N;
        var its = new LightShip.Shared
        {
            Draft = MyManagers.Buffers.CreateSrvUav("WaterLightDraft", n, 4),
            Push = MyManagers.Buffers.CreateSrvUav("WaterLightPush", n, 16),
            Bow = MyManagers.Buffers.CreateSrvUav("WaterLightBow", 6, 4),
            Lines = MyManagers.Buffers.CreateSrvUav("WaterLightLines", n, 8),
            FoamSum = MyManagers.Buffers.CreateSrvUav("WaterLightFoamSum", 2 * HullBox.FoamN * HullBox.FoamN, 4),
            Raw = MyManagers.RwTextures.CreateUav("WaterLightRaw", LightShip.PatchMost, LightShip.PatchMost, Format.R16G16B16A16_Float),
            Drawn = MyManagers.RwTextures.CreateUav("WaterLightDrawn", LightShip.PatchMost, LightShip.PatchMost, Format.R16G16B16A16_Float),
        };
        patches = new Stack(LightShip.PatchMost, Format.R16G16B16A16_Float);
        foams = new Stack(HullBox.FoamN, Format.R16G16_Float);
        shared = its;
        foreach (var ship in ships) ship.ShowAgain();
        return true;
    }

    private static void DisposeStacks()
    {
        patches?.Dispose();
        foams?.Dispose();
        patches = foams = null;
    }

    private static void ReleaseAll()
    {
        shown = false;
        lastFrame = idleSince = 0;
        if (shared == null)
        {
            foreach (var its in ships)
                if (its.GridId != 0 || its.HasMemory) its.Release();
            return;
        }
        foreach (var its in ships) its.Release();
        MyManagers.Buffers.Dispose(shared.Draft, shared.Push, shared.Bow, shared.Lines, shared.FoamSum);
        MyManagers.RwTextures.DisposeTex(ref shared.Raw);
        MyManagers.RwTextures.DisposeTex(ref shared.Drawn);
        shared = null;
        DisposeStacks();
        Log.Info("Hull water: no light ships any more, their memory is free again");
    }

    // ---- what is drawn of them

    /// <summary>What the sea's shaders find behind the simulated ship's constants.</summary>
    internal static void Write(ref MyMapping m, Vector3D camera)
    {
        var head = new Vector4(Shown ? shownMost : 0, 0, 0, 0);
        m.WriteAndPosition(ref head);
        for (int i = 0; i < head.X; i++)
            ships[i].Write(ref m, camera);
    }

    /// <summary>For the vertex and the pixel stage, with b12 (<see cref="HullFluid.BindView"/>).</summary>
    internal static void Bind(MyRenderContext rc)
    {
        rc.DeviceContext.VertexShader.SetShaderResource(PatchesSlot, patches.Srv);
        rc.DeviceContext.PixelShader.SetShaderResource(PatchesSlot, patches.Srv);
        rc.DeviceContext.PixelShader.SetShaderResource(FoamsSlot, foams.Srv);
    }

    internal static void Unbind(MyRenderContext rc)
    {
        rc.DeviceContext.VertexShader.SetShaderResource(PatchesSlot, null);
        rc.DeviceContext.PixelShader.SetShaderResource(PatchesSlot, null);
        rc.DeviceContext.PixelShader.SetShaderResource(FoamsSlot, null);
    }

    /// <summary>Marks the pixels their waves and foam can be on, after <see cref="Write"/>.</summary>
    public static void Mark(SeaParts parts, Vector3D camera, ref Matrix viewProj, Vector2 screen)
    {
        if (!Shown)
            return;
        foreach (var its in ships)
            if (its.Waves || its.Foam) its.Seen |= its.Box.Mark(parts, its.Waves, its.Foam, false, camera, ref viewProj, screen);
        marked = true;
    }

    /// <summary>How high their waves can reach over the sea (m), for culling.</summary>
    public static double Reach => Shown ? 4 : 0;

    /// <summary>As <see cref="HullFluid.MayWash"/>.</summary>
    public static bool MayWash(Vector3D camera)
    {
        if (!Shown)
            return false;
        foreach (var its in ships)
            if (its.Waves && its.Box.Holds(camera)) return true;
        return false;
    }

    /// <summary>Any thread: the sea is drawn with waves and foam of this ship, made here.</summary>
    public static bool FoamAt(long grid)
    {
        if (!Shown || !Config.Current.Enabled)
            return false;
        foreach (var its in ships)
            if (its.GridId == grid) return its.Waves;
        return false;
    }

    /// <summary>Drops (or bubbles, below) of some ship fly over that sea in this frame.</summary>
    public static bool AnyDrops(bool below, long planet)
    {
        if (Shown)
            foreach (var its in ships)
                if (its.Drops(below, planet, out _, out _)) return true;
        return false;
    }

    /// <summary>All of those, with the shaders the caller has set. Leaves the last ship's constants in b12.</summary>
    internal static void DrawDrops(MyRenderContext rc, bool below, long planet, Vector3D camera, int listSlot)
    {
        if (!Shown)
            return;
        foreach (var its in ships)
        {
            if (!its.Drops(below, planet, out var list, out var args))
                continue;
            its.BindBox(rc, camera);
            rc.VertexShader.SetSrv(listSlot, list);
            rc.DeviceContext.DrawInstancedIndirect(args.Buffer, 0);
        }
    }

    /// <summary>Since the last call: steps. And how many ships make waves now.</summary>
    internal static string TakeCounts(out int ran)
    {
        ran = steps;
        steps = 0;
        int waves = 0;
        foreach (var its in ships)
            if (its.Waves) waves++;
        return $"{waves} ships";
    }
}
