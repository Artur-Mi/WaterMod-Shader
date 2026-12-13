using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>The settings <see cref="DynamicWaves"/> uses each frame (M8), read from the config by the caller.</summary>
public struct DynamicWavesSettings
{
    public float WakeStrength;
    public float SplashStrength;
    public float InteractionFoam;
    public float FoamLife;
}

/// <summary>
/// M8: dynamic waves (wakes, bow waves, splash rings, interaction foam), docs/milestones/m8-water-interaction.md.
/// Three camera-following, world-anchored height-field cascades (0.25, 1 and 4 m texels, 256 x 256 each) are stepped on
/// the GPU by Shaders/DynWavesCS.hlsl at a fixed 60 Hz, pushed by the contacts <see cref="WaterContacts"/> publishes.
/// The water shaders read the display textures at t5-t7 (Shaders/DynamicWaves.hlsli) with the constants from
/// <see cref="WriteConstants"/>.
///
/// Range (M8 fix): each contact pushes its own cascade (the "own" layer) and, as a copy with the same volume, a second
/// simulation in every coarser cascade (the "inherited" layer). A cascade's display adds its inherited layer only where
/// the next finer cascade has faded out, so a wave made in a fine cascade carries on in the coarser ones past the fine
/// window instead of dying at its edge. Five simulations in all: 0 own, 1 own, 1 inherited, 2 own, 2 inherited.
///
/// The map: a gnomonic projection of the sea sphere onto the plane tangent at an anchor point, in metres. The anchor is
/// the camera's foot point when the simulation starts, and moves there again (with a remap of the cascades) when the
/// foot point gets more than <see cref="AnchorReach"/> from it. Each cascade's window is centred on whole texels near the
/// foot point and moves in whole texels, on a torus, so nothing is resampled while the camera moves.
///
/// Render thread only, no allocation per frame. The first error switches only this feature off for the session.
/// Written during planning and compile-checked against the game's assemblies.
/// </summary>
public static class DynamicWaves
{
    public const int Size = 256;                    // DYN_N in DynWavesCS.hlsl
    public const int Cascades = 3;                  // DYN_CASCADES in DynamicWaves.hlsli
    public const int MaxContactsPerCascade = 512;   // DYN_MAX_CONTACTS, per layer (was 128: a frigate lost 199, M8 fix)
    /// <summary>Float4s <see cref="WriteConstants"/> writes: DynParams, DynAxisX, DynAxisY, DynCascadeA[3], DynCascadeB[3].</summary>
    public const int ConstantVectors = 9;
    /// <summary>Above or below the mean sea by more than this (m), the simulation stops and is cleared.</summary>
    public const double MaxCameraHeight = 1500;

    public static readonly double[] TexelSize = { 0.25, 1.0, 4.0 };
    // The simulations (layers): their cascade, whether they hold the coarser copies, and their damping (1/s: the waves'
    // height decays as e^(-damping t)). M8 fix (hull push): 0.05 everywhere; before, the step's iWave damping form also
    // pulled every height back to 0, a spring that made all waves longer than a few texels swing at one period (1.4 s
    // on the 1 m cascade at its 0.15), which flattened wakes into a strip behind the hull.
    private const int Layers = 5;
    private static readonly int[] LayerCascade = { 0, 1, 1, 2, 2 };
    private static readonly float[] Damping = { 0.05f, 0.05f, 0.05f, 0.05f, 0.05f };
    private static readonly int[] OwnLayer = { 0, 1, 3 };
    private static readonly int[] InheritedLayer = { -1, 2, 4 };
    private const double StepSeconds = 1.0 / 60.0;
    private const int MaxStepsPerFrame = 4;
    private const int RecentreTexels = 8;
    private const float FadeEnd = 104f;     // texels from the window centre where a cascade is gone (the sponge starts at 112)
    private const float FadeWidth = 24f;
    private const float MaxHeight = 2.5f;   // m
    private const double AnchorReach = 2000; // m of map distance before the frame is re-anchored
    private const float FoamDiffusion = 0.3f; // m^2/s
    // Breaking crests: foam per second per unit of slope over BreakingSlope, the slope taken on the waves as shown (M8
    // step F0, FD16). Keep tools/dynwaves/sim.py (BREAKING_SLOPE, BREAKING_FOAM) in step.
    private const float BreakingFoam = 0.5f, BreakingSlope = 0.3f, FoamMax = 4f;
    // M8 step F0: the foam moves. Its momentum slows down over FlowLife (s) and is pushed by the waves' slope; it moves
    // at most 0.9 texel per step (the step samples within one texel). sim.py: FLOW_LIFE, ORBITAL.
    private const double FlowLife = 3.0;
    private const float FoamMinWidth = 1.5f;  // texels: a thrown foam blob is at least this wide (DynWavesCS.hlsl)
    private const float Viscosity = 0.001f;
    // Pushes before WakeStrength and SplashStrength (tuned offline with tools/dynwaves, M8 D5): a character falling in at
    // 8 m/s makes rings of ~0.5 m at 2 m (M8 fix: VerticalPush was 0.7, judged on pictures drawn 3x tall, and gave 0.05 m
    // at 2 m). Hulls push by the water they displace (M8 fix, hull push): PressurePush of it as a pressure head, the
    // part of its waves each cascade runs well (PressureBand texels: DYN_BAND in DynWavesCS.hlsl) in the hull's own
    // cascade and the longer bands in the coarser ones, weakened by up to BandGuard where a band moves near the top speed
    // of its cascade's waves (TopSpeed x sqrt(texel)). Keep tools/dynwaves/sim.py and scenes.py in step when changing them.
    private const float HorizontalPush = 1.0f, VerticalPush = 2.1f, PressurePush = 0.5f;
    private const float PressureBand = 9f;
    private const float BandGuard = 0.6f, BandGuardWidth = 0.2f;
    private const double TopSpeed = 5.48;
    private const float MaxHorizontalSpeed = 30f, MaxVerticalSpeed = 20f;
    private const int SimSlot = 11;          // b11, cbuffer DynSim
    private const int FlowSlot = 2;          // t2 / u1 (compute): the foam's momentum (M8 step F0)
    private const int FirstDisplaySlot = 5;  // t5-t7

    /// <summary>Set by ShaderSet: DynWavesCS.hlsl compiled with DYN_MODE_STEP, DYN_MODE_DISPLAY and DYN_MODE_REMAP.</summary>
    public static readonly MyComputeShaders.Id[] Shaders = { MyComputeShaders.Id.NULL, MyComputeShaders.Id.NULL, MyComputeShaders.Id.NULL };
    private const int ModeStep = 0, ModeDisplay = 1, ModeRemap = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Int4
    {
        public int X, Y, Z, W;
        public Int4(int x, int y, int z, int w) { X = x; Y = y; Z = z; W = w; }
    }

    // Matches cbuffer DynSim in DynWavesCS.hlsl field for field (10 float4), followed by the contacts.
    [StructLayout(LayoutKind.Sequential)]
    private struct SimHeader
    {
        public Int4 Origin;
        public Vector4 Step;
        public Vector4 CascadeP;
        public Vector4 FoamP;
        public Vector4 Misc;
        public Vector4 Remap0;
        public Vector4 Remap1;
        public Int4 RemapOrigin;
        public Vector4 Finer;
        public Vector4 FlowP;
    }

    private const int ContactVectors = 3; // (x, y, r, p), (ax, ay, vz, foam), (tx, ty, off, rf) (M8 step F0)
    private static readonly int SimCbSize = Marshal.SizeOf(typeof(SimHeader)) + MaxContactsPerCascade * ContactVectors * 16; // 24736 bytes

    private static bool failed;
    private static bool active;
    /// <summary>True when the display textures hold this frame's waves (the shaders sample them).</summary>
    public static bool ActiveThisFrame { get; private set; }
    public static bool Failed => failed;

    private static readonly IUavTexture[] stateA = new IUavTexture[Layers];
    private static readonly IUavTexture[] stateB = new IUavTexture[Layers];
    private static readonly IUavTexture[] flowA = new IUavTexture[Layers]; // M8 step F0: the foam's momentum, beside the state
    private static readonly IUavTexture[] flowB = new IUavTexture[Layers];
    private static readonly IUavTexture[] display = new IUavTexture[Cascades];
    private static readonly int[] latest = new int[Layers]; // 0: stateA holds the latest step, 1: stateB
    private static SharpDX.Direct3D11.Resource deviceMarker;

    private static long planetId;
    private static Vector3D center;
    private static double radius;
    private static Vector3D anchor, axisE, axisN;
    private static readonly Vector2I[] origin = new Vector2I[Cascades];
    private static readonly Vector2I[] prevOrigin = new Vector2I[Cascades];
    private static readonly Vector2D[] footTexel = new Vector2D[Cascades];
    private static Vector3 axisX, axisY; // map metres per metre of world offset at the camera's foot point
    private static double accumulator;
    private static long lastStamp;
    private static float displayAlpha;
    private static long lastContactLog;

    private static readonly Vector4[][] contacts =
    {
        new Vector4[MaxContactsPerCascade * ContactVectors], new Vector4[MaxContactsPerCascade * ContactVectors],
        new Vector4[MaxContactsPerCascade * ContactVectors], new Vector4[MaxContactsPerCascade * ContactVectors],
        new Vector4[MaxContactsPerCascade * ContactVectors],
    };
    private static readonly int[] contactCount = new int[Layers];

    /// <summary>
    /// Render thread, once per frame before the surface pass, inside its GPU timing bracket. water: the handled sea the
    /// camera is nearest to; null or enabled false stops the simulation (the textures are kept).
    /// </summary>
    public static void Update(MyRenderContext rc, WaterSnapshot water, Vector3D cameraPos, bool enabled, ref DynamicWavesSettings settings)
    {
        ActiveThisFrame = false;
        if (failed)
            return;
        try
        {
            UpdateInternal(rc, water, cameraPos, enabled, ref settings);
        }
        catch (Exception e)
        {
            failed = true;
            active = false;
            ActiveThisFrame = false;
            try { UnbindCompute(rc); } catch { }
            Log.Error(e, "Dynamic waves failed; switched off for this session (the sea stays)");
        }
    }

    private static void UpdateInternal(MyRenderContext rc, WaterSnapshot water, Vector3D cameraPos, bool enabled, ref DynamicWavesSettings settings)
    {
        if (!enabled || water == null)
        {
            active = false;
            return;
        }
        for (int i = 0; i < Shaders.Length; i++)
        {
            if (Shaders[i] == MyComputeShaders.Id.NULL || (SharpDX.Direct3D11.ComputeShader)Shaders[i] == null)
            {
                failed = true;
                Log.Warn("Dynamic waves: the compute shaders did not compile; dynamic waves are off for this session");
                return;
            }
        }

        Vector3D rel = cameraPos - water.Center;
        double dist = rel.Length();
        if (dist < 1 || Math.Abs(dist - water.Radius) > MaxCameraHeight)
        {
            active = false;
            return;
        }
        Vector3D footDir = rel / dist;

        EnsureTextures();
        if (!active || water.PlanetId != planetId || stateA[0].Resource != deviceMarker)
            Activate(rc, water, footDir);

        Vector2D footMap = Map(footDir);
        if (footMap.Length() > AnchorReach)
        {
            Reanchor(rc, footDir);
            footMap = Map(footDir);
        }
        MapAxes(footDir, out axisX, out axisY);

        // Fixed 60 Hz steps on the simulation clock: they follow the simulation speed and stop on pause.
        long now = Stopwatch.GetTimestamp();
        double dt = lastStamp == 0 ? 0 : (now - lastStamp) / (double)Stopwatch.Frequency;
        lastStamp = now;
        accumulator += Math.Min(Math.Max(dt, 0), 0.1) * water.TicksPerSecond / 60.0;
        int steps = Math.Min((int)Math.Floor(accumulator / StepSeconds), MaxStepsPerFrame);
        accumulator = Math.Min(accumulator - steps * StepSeconds, StepSeconds * 0.999);
        displayAlpha = (float)(accumulator / StepSeconds);

        for (int c = 0; c < Cascades; c++)
        {
            footTexel[c] = footMap / TexelSize[c];
            prevOrigin[c] = origin[c];
            if (steps > 0 && (Math.Abs(footTexel[c].X - origin[c].X) > RecentreTexels || Math.Abs(footTexel[c].Y - origin[c].Y) > RecentreTexels))
                origin[c] = new Vector2I((int)Math.Round(footTexel[c].X), (int)Math.Round(footTexel[c].Y));
        }

        BuildContacts(WaterContacts.Current, now, ref settings);

        for (int l = 0; l < Layers; l++)
        {
            int c = LayerCascade[l];
            for (int k = 0; k < steps; k++)
                Dispatch(rc, l, ModeStep, k == 0 ? prevOrigin[c] : origin[c], ref settings);
        }
        for (int c = 0; c < Cascades; c++)
        {
            prevOrigin[c] = origin[c];
            Dispatch(rc, OwnLayer[c], ModeDisplay, origin[c], ref settings);
        }
        UnbindCompute(rc);
        ActiveThisFrame = true;
    }

    private static void EnsureTextures()
    {
        if (stateA[0] != null)
            return;
        for (int l = 0; l < Layers; l++)
        {
            stateA[l] = MyManagers.RwTextures.CreateUav("WaterDynState" + l + "A", Size, Size, Format.R32G32B32A32_Float);
            stateB[l] = MyManagers.RwTextures.CreateUav("WaterDynState" + l + "B", Size, Size, Format.R32G32B32A32_Float);
            flowA[l] = MyManagers.RwTextures.CreateUav("WaterDynFlow" + l + "A", Size, Size, Format.R16G16B16A16_Float);
            flowB[l] = MyManagers.RwTextures.CreateUav("WaterDynFlow" + l + "B", Size, Size, Format.R16G16B16A16_Float);
        }
        for (int c = 0; c < Cascades; c++)
            display[c] = MyManagers.RwTextures.CreateUav("WaterDynDisplay" + c, Size, Size, Format.R16G16B16A16_Float);
    }

    /// <summary>Starts clean, anchored at the camera's foot point (a new sea, a device reset, or after a pause in use).</summary>
    private static void Activate(MyRenderContext rc, WaterSnapshot water, Vector3D footDir)
    {
        planetId = water.PlanetId;
        center = water.Center;
        radius = water.Radius;
        anchor = footDir;
        BuildAxes(anchor, out axisE, out axisN);
        var zero = default(RawColor4);
        for (int l = 0; l < Layers; l++)
        {
            rc.ClearRtv(stateA[l], zero);
            rc.ClearRtv(stateB[l], zero);
            rc.ClearRtv(flowA[l], zero);
            rc.ClearRtv(flowB[l], zero);
            latest[l] = 0;
        }
        for (int c = 0; c < Cascades; c++)
        {
            rc.ClearRtv(display[c], zero);
            origin[c] = prevOrigin[c] = Vector2I.Zero;
        }
        accumulator = 0;
        lastStamp = 0;
        deviceMarker = stateA[0].Resource;
        active = true;
        Log.Info($"Dynamic waves: started on planet {planetId}");
    }

    /// <summary>An east/north pair of tangent axes at anchor a.</summary>
    private static void BuildAxes(Vector3D a, out Vector3D e, out Vector3D n)
    {
        Vector3D helper = Math.Abs(a.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0);
        e = Vector3D.Normalize(Vector3D.Cross(helper, a));
        n = Vector3D.Cross(a, e);
    }

    /// <summary>Gnomonic map of a unit direction from the planet centre, in metres on the plane tangent at the anchor.</summary>
    private static Vector2D Map(Vector3D dir) => MapWith(anchor, axisE, axisN, dir);

    private static Vector2D MapWith(Vector3D a, Vector3D e, Vector3D n, Vector3D dir)
    {
        double da = Vector3D.Dot(dir, a);
        return new Vector2D(radius * Vector3D.Dot(dir, e) / da, radius * Vector3D.Dot(dir, n) / da);
    }

    /// <summary>The direction at map point (x, y) of the current frame.</summary>
    private static Vector3D Unmap(double x, double y) => Vector3D.Normalize(anchor + axisE * (x / radius) + axisN * (y / radius));

    /// <summary>
    /// Derivative of the map at the foot point, per metre of world offset: x(p) = R (d.E)/(d.A) with d = (p - C)/|p - C|
    /// gives dx/dp = (I - d d^T)(E (d.A) - A (d.E)) / (d.A)^2 at |p - C| = R (the sea's surface). Radial offsets map to 0.
    /// </summary>
    private static void MapAxes(Vector3D d, out Vector3 x, out Vector3 y)
    {
        double da = Vector3D.Dot(d, anchor);
        Vector3D ex = (axisE * da - anchor * Vector3D.Dot(d, axisE)) / (da * da);
        Vector3D ey = (axisN * da - anchor * Vector3D.Dot(d, axisN)) / (da * da);
        ex -= d * Vector3D.Dot(d, ex);
        ey -= d * Vector3D.Dot(d, ey);
        x = (Vector3)ex;
        y = (Vector3)ey;
    }

    /// <summary>
    /// Moves the anchor to the foot point and carries every cascade over: each new world texel takes the old state at the
    /// same place (bilinear), through the old map of the new map, linear over the window (finite differences, h = 10 m).
    /// </summary>
    private static void Reanchor(MyRenderContext rc, Vector3D footDir)
    {
        Vector3D oldA = anchor, oldE = axisE, oldN = axisN;
        anchor = footDir;
        BuildAxes(anchor, out axisE, out axisN);
        const double h = 10;
        Vector2D o0 = MapWith(oldA, oldE, oldN, Unmap(0, 0));
        Vector2D ox = (MapWith(oldA, oldE, oldN, Unmap(h, 0)) - MapWith(oldA, oldE, oldN, Unmap(-h, 0))) / (2 * h);
        Vector2D oy = (MapWith(oldA, oldE, oldN, Unmap(0, h)) - MapWith(oldA, oldE, oldN, Unmap(0, -h))) / (2 * h);
        var none = new DynamicWavesSettings();
        for (int c = 0; c < Cascades; c++)
        {
            double dx = TexelSize[c];
            remap0 = new Vector4((float)ox.X, (float)oy.X, (float)(o0.X / dx), 0f);
            remap1 = new Vector4((float)ox.Y, (float)oy.Y, (float)(o0.Y / dx), 0f);
            remapOrigin = origin[c];
            origin[c] = prevOrigin[c] = Vector2I.Zero; // the foot point is the new anchor
            Dispatch(rc, OwnLayer[c], ModeRemap, origin[c], ref none);
            if (InheritedLayer[c] >= 0)
                Dispatch(rc, InheritedLayer[c], ModeRemap, origin[c], ref none);
        }
        UnbindCompute(rc);
        Log.Info("Dynamic waves: re-anchored at the camera");
    }

    private static Vector4 remap0, remap1;
    private static Vector2I remapOrigin;

    /// <summary>
    /// Routes each contact to the own layer of the cascade that fits its size (radius below 1.5 m: 0.25 m texels; below
    /// 6 m: 1 m; else 4 m) and to the inherited layer of every coarser cascade (M8 fix), each where it is inside that
    /// cascade's window. A copy is wider (at least 2.5 texels); its pushes are scaled so it moves the same water: the
    /// vertical push by own radius / copy radius, the horizontal one and the foam by its square. Positions are moved on
    /// by their velocity to this frame's time (at most 50 ms). The pushes are weighted by Submerged here.
    /// A hull's piece (M8 fix, hull push) has no dipole; the water it displaces goes into the own layer as a pressure
    /// head, and the longer waves of it into the own layer of each coarser cascade as a wider contact of its own (the
    /// shader takes each contact's pressure less the same spread PressureBand texels wider, so the bands add up).
    /// M8 step F0: a hull piece's foam is thrown out (Throw, mapped like the velocity) and centred FoamOffset m along the
    /// throw, FoamRadius wide; at least FoamMinWidth texels in each layer, a copy's foam scaled to the same amount.
    /// </summary>
    private static void BuildContacts(ContactFrame frame, long now, ref DynamicWavesSettings settings)
    {
        for (int l = 0; l < Layers; l++)
            contactCount[l] = 0;
        if (frame == null || frame.Count == 0 || frame.PlanetId != planetId)
            return;
        double age = MathHelper.Clamp((now - frame.Timestamp) / (double)Stopwatch.Frequency, 0.0, 0.05);
        int dropped = 0;
        for (int i = 0; i < frame.Count; i++)
        {
            WaterContact k = frame.Contacts[i];
            Vector3D d = k.Position + (Vector3D)k.Velocity * age - center;
            double len = d.Length();
            if (len < 1)
                continue;
            d /= len;
            if (Vector3D.Dot(d, anchor) < 0.5)
                continue;
            Vector2D m = Map(d);

            Vector2 u = new Vector2(Vector3.Dot(axisX, k.Velocity), Vector3.Dot(axisY, k.Velocity));
            float speed = u.Length();
            if (speed > MaxHorizontalSpeed)
                u *= MaxHorizontalSpeed / speed;
            float w = MathHelper.Clamp(k.VerticalRel, -MaxVerticalSpeed, MaxVerticalSpeed);
            float s = k.Submerged;
            Vector2 dipole = k.Hull ? Vector2.Zero : u * (HorizontalPush * settings.WakeStrength * s);
            float vertical = VerticalPush * settings.SplashStrength * w * Math.Abs(w) * s;
            float foam = k.Foam * settings.InteractionFoam * s;
            float head = k.Displaced * PressurePush * settings.WakeStrength; // m^3, spread over each contact's area below
            Vector2 thrown = new Vector2(Vector3.Dot(axisX, k.Throw), Vector3.Dot(axisY, k.Throw));

            int first = k.Radius < 1.5f ? 0 : k.Radius < 6f ? 1 : 2;
            float rOwn = Math.Max(k.Radius, (float)(2.5 * TexelSize[first]));
            float rBand = rOwn;
            for (int c = first; c < Cascades; c++)
            {
                if (c > first)
                    rBand = (float)Math.Sqrt(rBand * rBand + PressureBand * PressureBand * TexelSize[c - 1] * TexelSize[c - 1]);
                double lx = m.X / TexelSize[c] - origin[c].X;
                double ly = m.Y / TexelSize[c] - origin[c].Y;
                if (Math.Max(Math.Abs(lx), Math.Abs(ly)) >= Size / 2)
                    continue;
                var at = new Vector2((float)(m.X - origin[c].X * TexelSize[c]), (float)(m.Y - origin[c].Y * TexelSize[c]));
                if (c == first)
                {
                    float pressure = head / (MathHelper.Pi * rOwn * rOwn / 2);
                    var thrownOwn = k.FoamRadius <= 0 ? NoThrow : new Vector4(thrown, k.FoamOffset, FoamWidth(k.FoamRadius, first));
                    if (!AddContact(OwnLayer[c], at, rOwn, pressure, dipole, vertical / rOwn, foam, thrownOwn))
                        dropped++;
                    continue;
                }
                if (s > 0)
                {
                    float r = Math.Max(k.Radius, (float)(2.5 * TexelSize[c]));
                    float scale = rOwn / r;
                    float foamScale = scale * scale;
                    var thrownCopy = NoThrow;
                    if (k.FoamRadius > 0)
                    {
                        // as much foam in all: its blob is at least FoamMinWidth texels of this cascade
                        float rf = FoamWidth(k.FoamRadius, c);
                        foamScale = Sq(FoamWidth(k.FoamRadius, first) / rf);
                        thrownCopy = new Vector4(thrown, k.FoamOffset, rf);
                    }
                    if (!AddContact(InheritedLayer[c], at, r, 0f, dipole * (scale * scale), vertical / r * scale, foam * foamScale, thrownCopy))
                        dropped++;
                }
                if (head > 0)
                {
                    float guard = 1 - BandGuard * (float)Math.Exp(-Sq((speed / (TopSpeed * Math.Sqrt(TexelSize[c])) - 1) / BandGuardWidth));
                    float pressure = head * guard / (MathHelper.Pi * rBand * rBand / 2);
                    if (!AddContact(OwnLayer[c], at, rBand, pressure, Vector2.Zero, 0f, 0f, NoThrow))
                        dropped++;
                }
            }
        }
        if (dropped > 0 && now - lastContactLog > Stopwatch.Frequency * 10)
        {
            lastContactLog = now;
            Log.Warn($"Dynamic waves: {dropped} contacts over the limit of {MaxContactsPerCascade} per layer were left out");
        }
    }

    private static double Sq(double v) => v * v;
    private static float Sq(float v) => v * v;

    /// <summary>The third float4 of a contact whose foam is at its centre, as wide as it, and not thrown.</summary>
    private static readonly Vector4 NoThrow = new Vector4(0f, 0f, 0f, -1f);

    /// <summary>A thrown foam blob's radius in a cascade: at least FoamMinWidth texels.</summary>
    private static float FoamWidth(float radius, int cascade) => Math.Max(radius, (float)(FoamMinWidth * TexelSize[cascade]));

    /// <summary>
    /// One contact into a layer's list: (x, y, r, pressure head), (dipole push, vertical push, foam) and (throw, foam
    /// offset, foam radius).
    /// </summary>
    private static bool AddContact(int layer, Vector2 at, float r, float pressure, Vector2 dipole, float vertical, float foam, Vector4 thrown)
    {
        if (contactCount[layer] >= MaxContactsPerCascade)
            return false;
        int n = contactCount[layer]++;
        var list = contacts[layer];
        list[n * ContactVectors] = new Vector4(at.X, at.Y, r, pressure);
        list[n * ContactVectors + 1] = new Vector4(dipole.X, dipole.Y, vertical, foam);
        list[n * ContactVectors + 2] = thrown;
        return true;
    }

    /// <summary>
    /// One dispatch of a layer: a step, a remap, or (with the cascade's own layer) the cascade's display, which adds the
    /// inherited layer where the next finer cascade has faded out.
    /// </summary>
    private static void Dispatch(MyRenderContext rc, int layer, int mode, Vector2I previous, ref DynamicWavesSettings settings)
    {
        int c = LayerCascade[layer];
        double dx = TexelSize[c];
        int inherited = mode == ModeDisplay ? InheritedLayer[c] : -1;
        Vector4 finer = Vector4.Zero;
        if (inherited >= 0)
        {
            double dxF = TexelSize[c - 1];
            finer = new Vector4((float)(origin[c].X * dx - origin[c - 1].X * dxF), (float)(origin[c].Y * dx - origin[c - 1].Y * dxF),
                (float)(1 / dxF), FadeEnd);
        }
        float life = Math.Max(settings.FoamLife, 1f);
        var header = new SimHeader
        {
            Origin = new Int4(origin[c].X, origin[c].Y, previous.X, previous.Y),
            Step = new Vector4((float)StepSeconds, (float)(9.81 * StepSeconds * StepSeconds / dx), (float)(Damping[layer] * StepSeconds), Viscosity),
            CascadeP = new Vector4((float)dx, (float)(1 / dx), (float)Math.Exp(-StepSeconds / life),
                (float)Math.Min(FoamDiffusion * StepSeconds / (dx * dx), 0.2)),
            FoamP = new Vector4(BreakingFoam * settings.InteractionFoam, BreakingSlope, FoamMax, MaxHeight),
            Misc = new Vector4(displayAlpha, mode == ModeStep ? contactCount[layer] : 0, inherited >= 0 ? 1f : 0f, 1f / FadeWidth),
            Remap0 = remap0,
            Remap1 = remap1,
            RemapOrigin = new Int4(remapOrigin.X, remapOrigin.Y, 0, 0),
            Finer = finer,
            FlowP = new Vector4((float)Math.Exp(-StepSeconds / FlowLife), (float)(0.9 * dx / StepSeconds),
                (float)(9.81 * StepSeconds / (2 * dx)), 0f),
        };
        IConstantBuffer cb = rc.GetObjectCB(SimCbSize);
        var mapping = MyMapping.MapDiscard(rc, cb);
        mapping.WriteAndPosition(ref header);
        mapping.WriteAndPosition(contacts[layer], MaxContactsPerCascade * ContactVectors, 0);
        mapping.Unmap();

        IUavTexture source = latest[layer] == 0 ? stateA[layer] : stateB[layer];
        IUavTexture target = mode == ModeDisplay ? display[c] : (latest[layer] == 0 ? stateB[layer] : stateA[layer]);
        // The foam's momentum (M8 step F0) ping-pongs with the state; the display does not read it.
        bool flow = mode != ModeDisplay;
        IUavTexture flowSource = latest[layer] == 0 ? flowA[layer] : flowB[layer];
        IUavTexture flowTarget = latest[layer] == 0 ? flowB[layer] : flowA[layer];
        rc.ComputeShader.SetUav(0, null);
        rc.ComputeShader.SetUav(1, null);
        rc.ComputeShader.SetSrv(0, source);
        rc.ComputeShader.SetSrv(1, inherited >= 0 ? (latest[inherited] == 0 ? stateA[inherited] : stateB[inherited]) : null);
        rc.ComputeShader.SetSrv(FlowSlot, flow ? flowSource : null);
        rc.ComputeShader.SetUav(0, target);
        if (flow)
            rc.ComputeShader.SetUav(1, flowTarget);
        rc.DeviceContext.ComputeShader.SetConstantBuffer(SimSlot, cb.Buffer);
        rc.ComputeShader.Set(Shaders[mode]);
        rc.Dispatch(Size / 16, Size / 16, 1);
        if (mode != ModeDisplay)
            latest[layer] ^= 1;
    }

    private static void UnbindCompute(MyRenderContext rc)
    {
        rc.ComputeShader.Set(null);
        rc.ComputeShader.SetUav(0, null);
        rc.ComputeShader.SetUav(1, null);
        rc.ComputeShader.SetSrv(0, null);
        rc.ComputeShader.SetSrv(1, null);
        rc.ComputeShader.SetSrv(FlowSlot, null);
        rc.DeviceContext.ComputeShader.SetConstantBuffer(SimSlot, null);
    }

    /// <summary>
    /// The M8 constants of WaterGlobals (b8), from DynParams to DynCascadeB[2], at dst[offset..offset + 9). Written every
    /// frame, also when the waves are off (then DynParams.x is 0 and nothing is sampled). richFoam: FoamStyle Rich.
    /// </summary>
    public static void WriteConstants(Vector4[] dst, int offset, bool richFoam)
    {
        bool on = ActiveThisFrame;
        dst[offset] = new Vector4(on ? 1f : 0f, 1f, richFoam ? 1f : 0f, 0f);
        dst[offset + 1] = new Vector4(on ? axisX : Vector3.Zero, 0f);
        dst[offset + 2] = new Vector4(on ? axisY : Vector3.Zero, 0f);
        for (int c = 0; c < Cascades; c++)
        {
            float perMetre = (float)(1 / TexelSize[c]);
            if (on)
            {
                Vector2D f = footTexel[c];
                Vector2I o = origin[c];
                double sx = ((o.X % Size) + Size) % Size + (f.X - o.X);
                double sy = ((o.Y % Size) + Size) % Size + (f.Y - o.Y);
                dst[offset + 3 + c] = new Vector4((float)sx, (float)sy, perMetre, Size);
                dst[offset + 6 + c] = new Vector4((float)(f.X - o.X), (float)(f.Y - o.Y), FadeEnd, 1f / FadeWidth);
            }
            else
            {
                dst[offset + 3 + c] = new Vector4(0f, 0f, perMetre, Size);
                dst[offset + 6 + c] = new Vector4(0f, 0f, -1f, 1f);
            }
        }
    }

    /// <summary>Binds the display textures for the water shaders (t5-t7); vertexStage also for the vertex shader, with s3.</summary>
    public static void Bind(MyRenderContext rc, bool vertexStage)
    {
        bool on = ActiveThisFrame;
        for (int c = 0; c < Cascades; c++)
        {
            rc.PixelShader.SetSrv(FirstDisplaySlot + c, on ? display[c] : null);
            if (vertexStage)
                rc.VertexShader.SetSrv(FirstDisplaySlot + c, on ? display[c] : null);
        }
        if (vertexStage)
            rc.VertexShader.SetSampler(3, MySamplerStateManager.Texture);
    }

    public static void Unbind(MyRenderContext rc)
    {
        for (int c = 0; c < Cascades; c++)
        {
            rc.PixelShader.SetSrv(FirstDisplaySlot + c, null);
            rc.VertexShader.SetSrv(FirstDisplaySlot + c, null);
        }
    }

    /// <summary>A new session gets a fresh start (the textures stay).</summary>
    public static void ResetForSession()
    {
        failed = false;
        active = false;
        ActiveThisFrame = false;
    }
}
