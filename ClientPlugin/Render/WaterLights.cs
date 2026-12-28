using System;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using VRage.Render.Scene;
using VRage.Render11.Common;
using VRage.Render11.Culling;
using VRage.Render11.LightingStage;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;
using Light = VRage.Render11.Scene.Components.MyLightComponent;

namespace ClientPlugin.Render;

/// <summary>One light as the shaders read it (WaterLightData in WaterLights.hlsli, field for field; 160 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct WaterLightGpu
{
    public Vector4 PosRange;     // xyz camera-relative world position, w range (m)
    public Vector4 ColorFalloff; // rgb colour, w falloff (the transformed value from Write*Constants)
    public Vector4 Factors;      // x gloss factor, y diffuse factor, z spot shadow slot 0-3 (-1 none), w mask slot 0-3 (-1 none)
    public Vector4 SpotDirCos;   // xyz spot direction, w aperture cos; -2 for a point light
    public Vector4 UpHeight;     // xyz radial up at the light, w height above the mean sea surface (m, + above)
    public Vector4 Rect;         // pixels: xmin, ymin, xmax, ymax
    public Matrix Shadow;        // spot: SpotlightConstants.ShadowMatrix exactly as returned; point: all zero
}

/// <summary>
/// M7: the plugin's own list of the game's lights near the sea (PLAN 16.3 D1), picked on the CPU once per frame from the
/// main view's cull results. The game's tiled light lists can't be used: a tile keeps a light only if it meets the opaque
/// scene's depth range there, which over deep water is the seabed, so lights at the surface go missing (PLAN 16.2 (2)).
/// Runs on the transparent stage's job thread: only reads the cull lists and the lights, no allocation once warm.
/// </summary>
public static class WaterLights
{
    public const int MaxLights = 32; // MAX_WATER_LIGHTS in WaterLights.hlsli
    public const int ShadowSlots = 4;
    public const int MaskSlots = 4;
    private const int BaseCbSize = 32 + MaxLights * 160;

    /// <summary>
    /// Size of the b10 buffer. GetObjectCB keeps one buffer per size per context, so it must differ from b8 and b9
    /// (PLAN 16.2 (7)); padded by 16 bytes if it would not.
    /// </summary>
    public static int CbSize { get; private set; } = BaseCbSize;

    private static readonly WaterLightGpu[] gpu = new WaterLightGpu[MaxLights];
    private static readonly IDepthTexture[] shadowMaps = new IDepthTexture[ShadowSlots];
    private static readonly ISrvBindable[] masks = new ISrvBindable[MaskSlots];

    // Candidates of this frame; the arrays only ever grow.
    private static float[] keys = new float[64];
    private static int[] indices = new int[64];
    private static WaterLightGpu[] candidateData = new WaterLightGpu[64];
    private static IDepthTexture[] candidateShadow = new IDepthTexture[64];
    private static ISrvBindable[] candidateMask = new ISrvBindable[64];

    public static int Count, SpotCount, ShadowCount, MaskCount, Candidates;
    public static float ShadowTexel, Scatter;

    private static long lastLog;
    private static bool loggedSizes;

    public static WaterLightGpu[] Gpu => gpu;
    public static IDepthTexture[] ShadowMaps => shadowMaps;
    public static ISrvBindable[] Masks => masks;

    /// <summary>No lights this frame (LocalLights Off, or no main view).</summary>
    public static void Clear()
    {
        Count = SpotCount = ShadowCount = MaskCount = Candidates = 0;
        Scatter = 0;
        ShadowTexel = 0;
        Array.Clear(shadowMaps, 0, ShadowSlots);
        Array.Clear(masks, 0, MaskSlots);
    }

    public static void Select(WaterSnapshot water, Vector3D cameraPos, ref Matrix viewProj, int maxLights, bool shadows,
        float scatter, bool cameraAboveWater, double swellAmplitude)
    {
        LogSizesOnce();

        var queries = MyManagers.Cull.GetCullQueries();
        MyCullQuery main = null;
        for (int i = 0; i < queries.Size; i++)
        {
            var q = queries.CullQueries[i];
            if (q != null && q.ViewType == MyViewType.Main)
            {
                main = q;
                break;
            }
        }
        if (main == null)
        {
            Clear();
            return;
        }

        var res = new Vector2(MyRender11.ResolutionI.X, MyRender11.ResolutionI.Y);
        Matrix invView = MyRender11.Environment.Matrices.InvViewAt0;
        int n = 0;

        var points = main.Results.PointLights;
        for (int i = 0; i < points.Count; i++)
        {
            Light light = points[i];
            // The list also holds glare-only spotlights and distant flares: keep what the game's own point pass keeps.
            if (light == null || !light.Data.PointLightOn)
                continue;
            var c = default(MyPointlightConstants);
            light.WritePointlightConstants(ref c);
            var d = new WaterLightGpu
            {
                PosRange = new Vector4(Vector3.Transform(c.Light.Position, invView), c.Light.Range),
                ColorFalloff = new Vector4(c.Light.Color, c.Light.Falloff),
                Factors = new Vector4(c.Light.GlossFactor, c.Light.DiffuseFactor, -1, -1),
                SpotDirCos = new Vector4(0, 0, 0, -2),
            };
            AddCandidate(ref n, ref d, null, null, water, cameraPos, ref viewProj, res, cameraAboveWater, swellAmplitude);
        }

        var spots = main.Results.SpotLights;
        for (int i = 0; i < spots.Count; i++)
        {
            Light light = spots[i];
            if (light == null || !light.Data.SpotLightOn)
                continue;
            var s = default(SpotlightConstants);
            ISrvBindable mask = light.WriteSpotlightConstants(ref s);
            var d = new WaterLightGpu
            {
                PosRange = new Vector4(s.Spotlight.Light.Position, s.Spotlight.Light.Range),
                ColorFalloff = new Vector4(s.Spotlight.Light.Color, s.Spotlight.Light.Falloff),
                Factors = new Vector4(s.Spotlight.Light.GlossFactor, s.Spotlight.Light.DiffuseFactor, -1, -1),
                SpotDirCos = new Vector4(s.Spotlight.Direction, s.Spotlight.ApertureCos),
                Shadow = s.ShadowMatrix,
            };
            IDepthTexture shadowMap = MyManagers.Shadows.GetShadowMap(light);
            AddCandidate(ref n, ref d, shadowMap, mask, water, cameraPos, ref viewProj, res, cameraAboveWater, swellAmplitude);
        }

        Candidates = n;
        Array.Sort(keys, indices, 0, n);

        int count = Math.Min(n, Math.Min(Math.Max(maxLights, 0), MaxLights));
        SpotCount = ShadowCount = MaskCount = 0;
        Array.Clear(shadowMaps, 0, ShadowSlots);
        Array.Clear(masks, 0, MaskSlots);
        for (int k = 0; k < count; k++)
        {
            int c = indices[k];
            WaterLightGpu d = candidateData[c];
            bool spot = d.SpotDirCos.W > -1.5f;
            if (spot)
                SpotCount++;

            float shadowSlot = -1;
            var shadowMap = candidateShadow[c];
            if (shadows && shadowMap != null && ShadowCount < ShadowSlots)
            {
                shadowMaps[ShadowCount] = shadowMap;
                shadowSlot = ShadowCount++;
            }

            float maskSlot = -1;
            var mask = candidateMask[c];
            if (mask != null)
            {
                for (int m = 0; m < MaskCount; m++)
                {
                    if (ReferenceEquals(masks[m], mask))
                    {
                        maskSlot = m;
                        break;
                    }
                }
                if (maskSlot < 0 && MaskCount < MaskSlots)
                {
                    masks[MaskCount] = mask;
                    maskSlot = MaskCount++;
                }
            }

            d.Factors.Z = shadowSlot;
            d.Factors.W = maskSlot;
            gpu[k] = d;
        }
        // All 32 entries are uploaded; the count says how many are valid.
        for (int k = count; k < MaxLights; k++)
            gpu[k] = default;

        Count = count;
        ShadowTexel = ShadowCount > 0 ? 1f / shadowMaps[0].Size.X : 0f;
        Scatter = scatter;

        // Drop the references, so a light removed from the scene is not kept alive by the plugin.
        Array.Clear(candidateShadow, 0, n);
        Array.Clear(candidateMask, 0, n);

        LogPeriodically();
    }

    /// <summary>
    /// Uploads the list to b10 and binds the spot shadow maps, masks and the shadow comparison sampler. Always maps a fresh
    /// buffer: what an earlier pass put in a buffer of this size is not reliable (PLAN 16.2 (7)). Binds with count 0 when
    /// LocalLights is Off, so the loops run zero times.
    /// </summary>
    public static void Bind(MyRenderContext rc, bool split)
    {
        var header = new Vector4(Count, Scatter, ShadowCount > 0 ? 1 : 0, split ? 1 : 0);
        var header2 = new Vector4(ShadowTexel, 0, 0, 0);
        IConstantBuffer cb = rc.GetObjectCB(CbSize);
        var mapping = MyMapping.MapDiscard(rc, cb);
        mapping.WriteAndPosition(ref header);
        mapping.WriteAndPosition(ref header2);
        mapping.WriteAndPosition(gpu, MaxLights, 0);
        mapping.Unmap();
        rc.DeviceContext.PixelShader.SetConstantBuffer(10, cb.Buffer);
        for (int i = 0; i < ShadowSlots; i++)
            rc.PixelShader.SetSrv(23 + i, shadowMaps[i]);
        for (int i = 0; i < MaskSlots; i++)
            rc.PixelShader.SetSrv(27 + i, masks[i]);
        rc.PixelShader.SetSampler(15, MySamplerStateManager.Shadowmap);
    }

    private static void AddCandidate(ref int n, ref WaterLightGpu d, IDepthTexture shadowMap, ISrvBindable mask,
        WaterSnapshot water, Vector3D cameraPos, ref Matrix viewProj, Vector2 res, bool cameraAboveWater, double swellAmplitude)
    {
        var pos = new Vector3(d.PosRange.X, d.PosRange.Y, d.PosRange.Z);
        float range = d.PosRange.W;
        if (range <= 0.05f)
            return;
        if (Math.Max(d.ColorFalloff.X, Math.Max(d.ColorFalloff.Y, d.ColorFalloff.Z)) <= 1e-4f)
            return;

        // Height above the mean sea surface, in double: the light's sphere must reach the swell.
        Vector3D world = cameraPos + pos;
        Vector3D rel = world - water.Center;
        double r = rel.Length();
        if (r <= 0)
            return;
        Vector3D up = rel / r;
        double tide = Vector3D.Dot(up, water.TideDirection) * water.TideHeight;
        double h = r - water.Radius - tide;
        if (h - range > swellAmplitude + 0.5)
            return;
        if (cameraAboveWater && h + range < -100)
            return;

        if (!ComputeRect(pos, range, ref viewProj, res, out Vector4 rect))
            return;

        d.UpHeight = new Vector4((Vector3)up, (float)h);
        d.Rect = rect;

        if (n == keys.Length)
            Grow();
        keys[n] = Math.Max(pos.Length() - range, 0f);
        indices[n] = n;
        candidateData[n] = d;
        candidateShadow[n] = shadowMap;
        candidateMask[n] = mask;
        n++;
    }

    private static void Grow()
    {
        int size = keys.Length * 2;
        Array.Resize(ref keys, size);
        Array.Resize(ref indices, size);
        Array.Resize(ref candidateData, size);
        Array.Resize(ref candidateShadow, size);
        Array.Resize(ref candidateMask, size);
    }

    /// <summary>All the pixels that a light of this frame can reach.</summary>
    public static Vector4 OnScreen()
    {
        Vector4 all = SeaParts.None;
        for (int i = 0; i < Count; i++)
        {
            Vector4 r = gpu[i].Rect;
            all = new Vector4(Math.Min(all.X, r.X), Math.Min(all.Y, r.Y), Math.Max(all.Z, r.Z), Math.Max(all.W, r.W));
        }
        return all;
    }

    /// <summary>Pixels the sphere (camera-relative centre p, radius r) can cover; false when it is off screen.</summary>
    private static bool ComputeRect(Vector3 p, float r, ref Matrix m, Vector2 res, out Vector4 rect)
    {
        rect = new Vector4(0, 0, res.X, res.Y);
        if (p.LengthSquared() <= (r + 1) * (r + 1))
            return true; // the camera is in or next to the sphere: the whole screen
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int c = 0; c < 8; c++)
        {
            float x = p.X + ((c & 1) != 0 ? r : -r), y = p.Y + ((c & 2) != 0 ? r : -r), z = p.Z + ((c & 4) != 0 ? r : -r);
            float cx = x * m.M11 + y * m.M21 + z * m.M31 + m.M41;
            float cy = x * m.M12 + y * m.M22 + z * m.M32 + m.M42;
            float cw = x * m.M14 + y * m.M24 + z * m.M34 + m.M44;
            if (cw <= 1e-3f)
                return true; // a corner behind the camera: the whole screen (conservative)
            float px = (cx / cw * 0.5f + 0.5f) * res.X, py = (0.5f - cy / cw * 0.5f) * res.Y;
            minX = Math.Min(minX, px); maxX = Math.Max(maxX, px);
            minY = Math.Min(minY, py); maxY = Math.Max(maxY, py);
        }
        if (maxX < 0 || maxY < 0 || minX > res.X || minY > res.Y)
            return false;
        rect = new Vector4(Math.Max(minX, 0) - 1, Math.Max(minY, 0) - 1, Math.Min(maxX, res.X) + 1, Math.Min(maxY, res.Y) + 1);
        return true;
    }

    private static void LogPeriodically()
    {
        var config = Config.Current;
        if (config.DebugView != WaterDebugView.LocalLights && !config.GpuTiming)
            return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (lastLog != 0 && now - lastLog < 5 * System.Diagnostics.Stopwatch.Frequency)
            return;
        lastLog = now;
        Log.Info($"Local lights: {Candidates} near the sea, {Count} used ({SpotCount} spot, {ShadowCount} with shadow maps, {MaskCount} masks)");
    }

    private static void LogSizesOnce()
    {
        if (loggedSizes)
            return;
        loggedSizes = true;
        int size = BaseCbSize;
        while (size == WaterRenderer.GlobalsSize || size == WaterRenderer.InstancesSize)
            size += 16;
        CbSize = size;
        Log.Info($"Constant buffer sizes: b8 {WaterRenderer.GlobalsSize}, b9 {WaterRenderer.InstancesSize}, b10 {CbSize}" +
                 (size != BaseCbSize ? " (b10 padded, it matched another)" : ""));
    }
}
