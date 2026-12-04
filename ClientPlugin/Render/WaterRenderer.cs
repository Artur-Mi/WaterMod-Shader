using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using SharpDX.Direct3D;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRage.Render11.Common;
using VRage.Render11.Resources.Textures;
using VRage.Render11.LightingStage.EnvironmentProbe;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Render-thread side of the water pass (PLAN 5.5, M1). Called from the prefix on
/// MyAtmosphereRenderer.RenderGBuffer, on the context the transparent stage is recorded on.
/// Draws the handled planets' sea into LBuffer with depth test and write, before the
/// atmosphere reads depth. Never throws: the first error switches it off for the session.
/// </summary>
public static class WaterRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Globals
    {
        public Matrix ViewProj;
        public Vector4 PlanetCenterRadius;
        public Vector4 TideDirHeight;
        public Vector4 GridParams;
        public Vector4 SunDirAmbient;
        public Vector4 SeaColor;
        public Vector4 SunColor;
        public Vector4 WaveParams;
        public Vector4 DetailParams;
        public Vector4 ShadingParams;
        public Vector4 WaterParams;
        public Vector4 Absorption;
        public Vector4 ScatterColor;
        public Vector4 QualityParams;
        // followed by DetailVectors (ChopK, ChopSlope, RippleCell, RippleFrac in WaterCommon.hlsli)
    }

    // Visual-only detail waves (PLAN 5.4). Fixed world-axis directions spread over the sphere, so
    // every point of a planet has several waves running roughly along its surface; the shader fades
    // each one by how tangential it is. Wavelengths in metres, slope amplitudes (A*k) at sea state 1.
    private static readonly Vector3D[] ChopDirections =
    {
        Vector3D.Normalize(new Vector3D(1, 0.3, 0.2)),
        Vector3D.Normalize(new Vector3D(-0.4, 1, 0.1)),
        Vector3D.Normalize(new Vector3D(0.2, -0.3, 1)),
        Vector3D.Normalize(new Vector3D(0.8, 0.7, -0.5)),
        Vector3D.Normalize(new Vector3D(-0.6, -0.2, 0.9)),
        Vector3D.Normalize(new Vector3D(0.5, -1, -0.4)),
        Vector3D.Normalize(new Vector3D(-1, 0.5, -0.6)),
        Vector3D.Normalize(new Vector3D(0.1, 0.8, 0.8)),
    };
    private static readonly double[] ChopWavelengths = { 2.3, 3.7, 5.3, 7.9, 11.0, 16.0, 23.0, 33.0 };
    private const float ChopSlope = 0.05f;
    private const int ChopWaves = 8;

    // Ripple layers: noise units per metre, height amplitude (m), drift velocity (m/s, world axes).
    private static readonly double[] RippleFrequency = { 0.8, 0.3 };
    private static readonly float[] RippleHeight = { 0.025f, 0.06f };
    private static readonly Vector3D[] RippleVelocity = { new Vector3D(0.7, 0.25, -0.35), new Vector3D(-0.3, 0.55, 0.4) };
    private const int RippleLayers = 2;

    // Caustic layers (PLAN 5.7): the ripple layers' drift, at a finer noise scale.
    private static readonly double[] CausticScale = { 1.6, 2.3 };

    // Shore foam anchors (static, world-fixed), units per metre: 0 = bubbles, 1 = patches and warp, 2 = fine bubbles.
    private static readonly double[] ShoreAnchorScale = { 3.0, 0.3, 7.0 };
    private const int ShoreAnchors = 3;

    /// <summary>Period of the gentle shore-foam pulse in seconds; the shader clock wraps at a whole number of periods.</summary>
    private const double FoamPulsePeriod = 7.0;
    private const double ShoreClockWrap = FoamPulsePeriod * 512;

    private const int DetailVectorCount = ChopWaves + ChopWaves / 4 + RippleLayers * 4 + ShoreAnchors * 2;
    private static readonly Vector4[] detailVectors = new Vector4[DetailVectorCount];

    // Detail-wave clock in seconds: follows the simulation speed and stops on pause.
    private static double detailTime;
    private static long detailStamp;

    private const int GlobalsSlot = 8;
    private const int InstancesSlot = 9;
    private const int InstancesPerDraw = 512; // matches MAX_INSTANCES in WaterCommon.hlsli
    private static readonly int GlobalsSize = Marshal.SizeOf(typeof(Globals)) + DetailVectorCount * 16;
    private static readonly int InstancesSize = InstancesPerDraw * OceanQuadtree.Stride * 16;

    private const int SceneColorSlot = 20;
    private const int SceneDepthSlot = 21;
    private static IBorrowedRtvTexture sceneColorCopy;
    private static IBorrowedDepthStencilTexture sceneDepthCopy;
    private static bool loggedCopySize;

    private static readonly OceanQuadtree quadtree = new OceanQuadtree();

    // Health, read by the game thread to decide which planets are handed over.
    private static volatile bool failed;
    private static volatile bool shadersReady;
    private static volatile string failureMessage;

    /// <summary>Planets handed over this frame (published by the game thread).</summary>
    private static volatile WaterSnapshot[] handled = new WaterSnapshot[0];

    public static bool Failed => failed;

    /// <summary>Patches drawn last frame (all planets), for the GPU timing log.</summary>
    public static volatile int LastPatchCount;

    /// <summary>The quality settings used last frame, for the GPU timing log.</summary>
    public static volatile WaterQualitySettings LastSettings;
    private static WaterQualitySettings frameSettings;

    private static IIndexBuffer patchIndices;
    public static bool ShadersReady => shadersReady;

    /// <summary>Set once when the renderer switches off; the game thread shows it on the HUD.</summary>
    public static string TakeFailureMessage()
    {
        var m = failureMessage;
        failureMessage = null;
        return m;
    }

    public static void PublishHandled(WaterSnapshot[] planets) => handled = planets;

    /// <summary>True while the game thread has candidate planets, so the shaders get compiled.</summary>
    public static volatile bool WantShaders;

    /// <summary>A new session gets a fresh chance (shaders stay compiled in the game's registry).</summary>
    public static void ResetForSession()
    {
        failed = false;
        failureMessage = null;
        handled = new WaterSnapshot[0];
    }

    public static void Draw(MyRenderContext rc)
    {
        if (failed)
            return;
        try
        {
            DrawInternal(rc);
        }
        catch (Exception e)
        {
            failed = true;
            handled = new WaterSnapshot[0];
            failureMessage = "Water Mod Shader: renderer error, the Water Mod's own sea is back. See the game log.";
            Log.Error(e, "Water renderer failed; switched off for this session, the mod's sea is restored");
        }
    }

    private static void DrawInternal(MyRenderContext rc)
    {
        if (!shadersReady)
        {
            if (!WantShaders)
                return;
            if (!ShaderSet.Ensure())
            {
                failed = true;
                failureMessage = "Water Mod Shader: shaders failed to compile, using the Water Mod's sea. See the game log.";
                return;
            }
            shadersReady = true;
            return; // planets get handed over from the next game tick
        }

        var planets = handled;
        if (planets.Length == 0 || !Config.Current.Enabled)
            return;
        if (MyGBuffer.Main == null || MyGBuffer.Main.SamplesCount > 1)
            return;

        Vector3D cameraPos = MyRender11.Environment.Matrices.CameraPosition;
        Matrix viewProj = MyRender11.Environment.Matrices.ViewProjectionAt0;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        AdvanceDetailTime(now, planets[0].TicksPerSecond);
        var settings = frameSettings = CostSweep.Override ?? WaterQualitySettings.FromConfig(Config.Current);
        LastSettings = settings;
        OceanQuadtree.RangeFactor = MathHelper.Clamp(settings.MeshDetail, 2f, 6f);

        bool begun = false;
        int patches = 0;
        try
        {
            foreach (var water in planets)
            {
                var tideDir = water.TideDirection;
                bool waves = water.HasWaveTimer && water.WaveHeight != 0;
                double amplitude = waves ? water.WaveHeight * water.WaveHeightMultiplier : 0.0;
                double timer = waves ? water.WaveTimerAt(now) : 0.0;
                quadtree.Select(water.Center - cameraPos, water.Radius, tideDir, water.TideHeight,
                    amplitude, timer, water.WaveScale, ref viewProj);
                if (quadtree.Count == 0)
                    continue;

                patches += quadtree.Count;
                if (!begun)
                {
                    GpuTimer.Begin(rc);
                    Begin(rc, ShaderSet.Variant(settings.Refraction, settings.Preset));
                    begun = true;
                }

                WriteGlobals(rc, water, cameraPos, ref viewProj, waves, amplitude, timer);
                DrawInstances(rc);
            }
        }
        finally
        {
            if (begun)
            {
                End(rc);
                GpuTimer.End(rc);
            }
            LastPatchCount = patches;
        }
    }

    private static void AdvanceDetailTime(long now, double ticksPerSecond)
    {
        if (detailStamp != 0)
        {
            double dt = (now - detailStamp) / (double)System.Diagnostics.Stopwatch.Frequency;
            detailTime += Math.Min(Math.Max(dt, 0), 0.1) * ticksPerSecond / 60.0;
        }
        detailStamp = now;
    }

    private static void Begin(MyRenderContext rc, int variant)
    {
        int shadowVariant = variant % ShaderSet.ShadowVariants;
        bool refraction = variant >= ShaderSet.ShadowVariants;

        // Drop the G-buffer SRVs a previous pass may have left bound: depth is bound writable
        // below, and D3D would silently unbind it behind the stage caches otherwise.
        rc.PixelShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);
        rc.VertexShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);

        if (refraction)
        {
            // Scene copies (PLAN 5.5 step 1): the lit opaque scene and its depth, before the sea is drawn
            // into them. Same recipe as MyTransparentRendering's decal depth copy. MSAA never gets here.
            var gbuffer = MyGBuffer.Main;
            var size = gbuffer.LBuffer.Size;
            if (!loggedCopySize)
            {
                loggedCopySize = true;
                Log.Info($"Scene copy size {size.X}x{size.Y}, render resolution {MyRender11.ResolutionI.X}x{MyRender11.ResolutionI.Y}");
            }
            sceneColorCopy = MyManagers.RwTexturesPool.BorrowRtv("WaterSceneColor", size.X, size.Y, MyGBuffer.LBufferFormat);
            rc.CopyResource(gbuffer.LBuffer, sceneColorCopy);
            sceneDepthCopy = MyManagers.RwTexturesPool.BorrowDepthStencil("WaterSceneDepth", size.X, size.Y, MyRender11.Settings.User.HqDepth);
            rc.CopyResource(gbuffer.DepthStencil, sceneDepthCopy);
        }

        rc.SetScreenViewport();
        rc.SetRtv(MyGBuffer.Main.DepthStencil.Dsv, MyGBuffer.Main.LBuffer);
        rc.SetDepthStencilState(MyDepthStencilStateManager.DepthTestWrite);
        rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
        rc.SetBlendState(null);
        rc.SetInputLayout(null);
        rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
        rc.VertexShader.Set(ShaderSet.VertexShader);
        rc.PixelShader.Set(ShaderSet.PixelShaders[variant]);

        // The game's directional-light inputs, as MyLightsRendering.RenderDirectionalEnvironmentLight binds them.
        rc.PixelShader.SetConstantBuffer(0, MyCommon.FrameConstants);
        rc.PixelShader.SetSamplers(0, MySamplerStateManager.StandardSamplers);
        rc.PixelShader.SetSrv(10, MyManagers.Textures.GetTempTexture(MyRender11.Environment.Data.Skybox,
            new MyTextureStreamingManager.QueryArgs { SkipQualityReduction = true, TextureType = MyFileTextureEnum.CUBEMAP }, 10000));
        rc.PixelShader.SetSrv(11, MyManagers.EnvironmentProbe.CloseCubemapFinal);
        rc.PixelShader.SetSrv(17, MyManagers.EnvironmentProbe.FarCubemapFinal);
        rc.PixelShader.SetSrv(15, MyCommon.GetAmbientBrdfLut());
        if (shadowVariant != 0)
        {
            rc.PixelShader.SetConstantBuffer(4, MyManagers.Shadows.ShadowCascades.CascadeConstantBuffer);
            rc.PixelShader.SetSampler(15, MySamplerStateManager.Shadowmap);
            rc.PixelShader.SetSrv(16, MyManagers.Shadows.ShadowCascades.CascadeShadowmapArray);
        }
        if (refraction)
        {
            rc.PixelShader.SetSrv(SceneColorSlot, sceneColorCopy);
            rc.PixelShader.SetSrv(SceneDepthSlot, sceneDepthCopy.SrvDepth);
        }
    }

    private static void End(MyRenderContext rc)
    {
        // Our b8/b9 are bound past the stage caches, so clear them the same way.
        rc.DeviceContext.VertexShader.SetConstantBuffer(GlobalsSlot, null);
        rc.DeviceContext.VertexShader.SetConstantBuffer(InstancesSlot, null);
        rc.DeviceContext.PixelShader.SetConstantBuffer(GlobalsSlot, null);
        rc.SetDepthStencilState(null);
        rc.SetRasterizerState(null);
        rc.SetBlendState(null);
        rc.SetRtvNull();

        rc.PixelShader.SetSrv(10, null);
        rc.PixelShader.SetSrv(11, null);
        rc.PixelShader.SetSrv(15, null);
        rc.PixelShader.SetSrv(16, null);
        rc.PixelShader.SetSrv(17, null);
        rc.PixelShader.SetSrv(SceneColorSlot, null);
        rc.PixelShader.SetSrv(SceneDepthSlot, null);
        sceneColorCopy?.Release();
        sceneColorCopy = null;
        sceneDepthCopy?.Release();
        sceneDepthCopy = null;
        // The transparent stage expects the previous frame's cascades at b4 on every stage.
        rc.AllShaderStages.SetConstantBuffer(4, MyManagers.Shadows.ShadowCascades.CascadeConstantBufferOld);
        // b0 is the frame constants the stage already uses; s0-s5 are the standard samplers, s15 the shadow sampler it sets too.
    }

    private static void WriteGlobals(MyRenderContext rc, WaterSnapshot water, Vector3D cameraPos, ref Matrix viewProj, bool waves, double amplitude, double timer)
    {
        double noisePerMetre = water.WaveScale * WaveNoiseMirror.Frequency;
        var light = MyRender11.Environment.Data.EnvironmentLight;
        Vector3 toSun = -light.SunLightDirection;
        Vector3 sun = light.SunColorRaw * light.SunDiffuseFactor / MathHelper.Pi;
        var fog = (Vector3)water.FogColor;
        var config = Config.Current;
        if (config.OverrideColor)
        {
            var c = config.SeaColor.ToVector3();
            fog = new Vector3((float)Math.Pow(c.X, 2.2), (float)Math.Pow(c.Y, 2.2), (float)Math.Pow(c.Z, 2.2));
        }

        var g = new Globals
        {
            ViewProj = Matrix.Transpose(viewProj),
            PlanetCenterRadius = new Vector4((Vector3)(water.Center - cameraPos), (float)water.Radius),
            TideDirHeight = new Vector4((Vector3)water.TideDirection, water.TideHeight),
            GridParams = new Vector4(OceanQuadtree.GridCells, 1f / OceanQuadtree.GridCells, CameraAboveWater(water, cameraPos, waves, amplitude, timer) ? 1f : 0f, 0f),
            SunDirAmbient = new Vector4(toSun, 0.04f),
            SeaColor = new Vector4(fog, 1f),
            SunColor = new Vector4(sun, 0f),
            WaveParams = new Vector4((float)amplitude, (float)(water.Radius * noisePerMetre), (float)noisePerMetre, waves ? 1f : 0f),
        };

        float seaState = MathHelper.Clamp(0.3f + 0.7f * (float)amplitude, 0.3f, 2f);
        g.DetailParams = new Vector4(config.DetailWaves, config.Foam, (float)config.DebugView, seaState);
        g.ShadingParams = new Vector4(0.3f, 2e-4f, 0.75f, (float)(detailTime % ShoreClockWrap));
        // x SSR linear steps (0 = off), y SSR max ray length (m), z sub-surface glow strength, w ripple layers on
        var q = frameSettings;
        int ssrSteps = !q.Refraction ? 0 : q.Reflections switch { SsrQuality.High => 24, SsrQuality.Low => 12, _ => 0 };
        g.QualityParams = new Vector4(ssrSteps, ssrSteps > 12 ? 400f : 250f, q.Glow, q.Ripples ? 1f : 0f);
        WriteWaterOptics(ref g, fog, config);
        WriteDetailVectors(cameraPos - water.Center, seaState);

        IConstantBuffer cb = rc.GetObjectCB(GlobalsSize);
        var mapping = MyMapping.MapDiscard(rc, cb);
        mapping.WriteAndPosition(ref g);
        mapping.WriteAndPosition(detailVectors, DetailVectorCount, 0);
        mapping.Unmap();
        rc.DeviceContext.VertexShader.SetConstantBuffer(GlobalsSlot, cb.Buffer);
        rc.DeviceContext.PixelShader.SetConstantBuffer(GlobalsSlot, cb.Buffer);
    }

    /// <summary>
    /// Whether the camera is above the drawn surface at its own position (swell + tide, same function as the
    /// vertex shader). One answer for the whole frame: a per-pixel test against the local surface tilt flipped
    /// distant pixels to the "from below" look whenever a crest passed near a low camera (M5 fix).
    /// </summary>
    private static bool CameraAboveWater(WaterSnapshot water, Vector3D cameraPos, bool waves, double amplitude, double timer)
    {
        Vector3D rel = cameraPos - water.Center;
        double r = rel.Length();
        if (r <= 0)
            return false;
        Vector3D dir = rel / r;
        double surface = water.Radius + Vector3D.Dot(dir, water.TideDirection) * water.TideHeight;
        if (waves)
        {
            WaveNoiseMirror.Split(dir, water.Radius, timer, water.WaveScale, out Vector3I cell, out Vector3 offset);
            surface += WaveNoiseMirror.NoiseGrad(cell, offset).W * amplitude;
        }
        bool above = r >= surface;
        if (above != lastCameraAbove)
        {
            lastCameraAbove = above;
            Log.Info($"Camera {(above ? "above" : "below")} the water surface ({r - surface:F2} m)");
        }
        return above;
    }

    private static bool lastCameraAbove = true;

    /// <summary>
    /// Absorption and scattering (PLAN 5.7) derived from the planet's sea colour: channels the colour lacks are
    /// absorbed faster (red first in a blue sea), so shallow water over a bright seabed reads turquoise and
    /// deep water converges on the sea colour, which is also the in-scattered albedo.
    /// </summary>
    private static void WriteWaterOptics(ref Globals g, Vector3 sea, Config config)
    {
        float max = Math.Max(Math.Max(sea.X, sea.Y), Math.Max(sea.Z, 1e-3f));
        Vector3 norm = sea / max;
        float clarity = Math.Max(config.Clarity, 0.05f);
        // Per metre at Clarity 1: ~0.30 for a missing channel, 0.04 for the dominant one.
        Vector3 sigma = (new Vector3(0.04f) + (Vector3.One - norm) * 0.26f) / clarity;
        g.Absorption = new Vector4(sigma, 0f);
        // In-scattered albedo: the sea colour, kept dark like a real water body, never black.
        Vector3 scatter = Vector3.Max(sea * 0.3f, new Vector3(0.002f));
        g.ScatterColor = new Vector4(scatter, 0f);
        // x refraction shift (metres of displacement per unit of surface slope), y shore soft width (m), z shore foam width (m of vertical water depth), w caustics on
        g.WaterParams = new Vector4(0.5f, 0.6f, 0.45f, frameSettings.Caustics ? 1f : 0f);
    }

    /// <summary>
    /// Phases and lattice cells are computed in double at the camera, so the shader only adds
    /// small camera-relative offsets: no precision loss on large planets or after long sessions.
    /// </summary>
    private static void WriteDetailVectors(Vector3D cameraFromCenter, float seaState)
    {
        double t = detailTime;
        float slope = ChopSlope * (float)Math.Sqrt(seaState);
        for (int i = 0; i < ChopWaves; i++)
        {
            double k = 2 * Math.PI / ChopWavelengths[i];
            Vector3D kv = ChopDirections[i] * k;
            double omega = Math.Sqrt(9.81 * k);
            double phase = Vector3D.Dot(kv, cameraFromCenter) - omega * t;
            phase -= Math.Floor(phase / (2 * Math.PI)) * 2 * Math.PI;
            detailVectors[i] = new Vector4((Vector3)kv, (float)phase);
        }
        for (int i = 0; i < ChopWaves / 4; i++)
            detailVectors[ChopWaves + i] = new Vector4(slope);

        int cellBase = ChopWaves + ChopWaves / 4;
        float heightScale = (float)Math.Sqrt(seaState);
        for (int r = 0; r < RippleLayers; r++)
        {
            double f = RippleFrequency[r];
            Vector3D p = (cameraFromCenter - RippleVelocity[r] * t) * f;
            var cell = new Vector3D(Math.Floor(p.X), Math.Floor(p.Y), Math.Floor(p.Z));
            Vector3D frac = p - cell;
            detailVectors[cellBase + r] = new Vector4(
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.X), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.Y), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.Z), 0),
                (float)f);
            detailVectors[cellBase + RippleLayers + r] = new Vector4((Vector3)frac, RippleHeight[r] * heightScale);

            // Caustics get their own lattice split at their own scale, so the pattern never jumps when the
            // drifting point (or the camera) crosses a cell boundary.
            double fc = f * CausticScale[r];
            Vector3D pc = (cameraFromCenter - RippleVelocity[r] * t) * fc;
            var cc = new Vector3D(Math.Floor(pc.X), Math.Floor(pc.Y), Math.Floor(pc.Z));
            detailVectors[cellBase + 2 * RippleLayers + r] = new Vector4(
                BitConverter.ToSingle(BitConverter.GetBytes((int)cc.X), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cc.Y), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cc.Z), 0),
                (float)fc);
            detailVectors[cellBase + 3 * RippleLayers + r] = new Vector4((Vector3)(pc - cc), 0f);
        }

        int shoreBase = cellBase + 4 * RippleLayers;
        for (int a = 0; a < ShoreAnchors; a++)
        {
            double f = ShoreAnchorScale[a];
            Vector3D p = cameraFromCenter * f;
            var cell = new Vector3D(Math.Floor(p.X), Math.Floor(p.Y), Math.Floor(p.Z));
            detailVectors[shoreBase + a] = new Vector4(
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.X), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.Y), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.Z), 0),
                (float)f);
            detailVectors[shoreBase + ShoreAnchors + a] = new Vector4((Vector3)(p - cell), a == 0 ? (float)FoamPulsePeriod : 0f);
        }
    }

    private static void DrawInstances(MyRenderContext rc)
    {
        int indicesPerPatch = OceanQuadtree.GridCells * OceanQuadtree.GridCells * 6;
        EnsureIndices();
        rc.SetIndexBuffer(patchIndices);
        IConstantBuffer cb = rc.GetObjectCB(InstancesSize);
        for (int first = 0; first < quadtree.Count; first += InstancesPerDraw)
        {
            int count = Math.Min(InstancesPerDraw, quadtree.Count - first);
            var mapping = MyMapping.MapDiscard(rc, cb);
            mapping.WriteAndPosition(quadtree.Instances, count * OceanQuadtree.Stride, first * OceanQuadtree.Stride);
            mapping.Unmap();
            rc.DeviceContext.VertexShader.SetConstantBuffer(InstancesSlot, cb.Buffer);
            rc.DrawIndexedInstanced(indicesPerPatch, count, 0, 0, 0);
        }
        rc.SetIndexBuffer(null);
    }

    /// <summary>One shared patch grid: (cells + 1)^2 vertices, so each vertex runs the wave function once instead of up to six times.</summary>
    private static void EnsureIndices()
    {
        if (patchIndices != null)
            return;
        int cells = OceanQuadtree.GridCells, row = cells + 1;
        var indices = new ushort[cells * cells * 6];
        int k = 0;
        for (int y = 0; y < cells; y++)
        for (int x = 0; x < cells; x++)
        {
            ushort i00 = (ushort)(y * row + x), i10 = (ushort)(i00 + 1), i01 = (ushort)(i00 + row), i11 = (ushort)(i01 + 1);
            indices[k++] = i00; indices[k++] = i10; indices[k++] = i01;
            indices[k++] = i01; indices[k++] = i10; indices[k++] = i11;
        }
        var pin = GCHandle.Alloc(indices, GCHandleType.Pinned);
        try
        {
            patchIndices = MyManagers.Buffers.CreateIndexBuffer("WaterPatchIndices", indices.Length, pin.AddrOfPinnedObject(),
                MyIndexBufferFormat.UShort, SharpDX.Direct3D11.ResourceUsage.Immutable, isGlobal: true);
        }
        finally
        {
            pin.Free();
        }
    }
}
