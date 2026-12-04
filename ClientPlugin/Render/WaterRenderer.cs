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

    private const int DetailVectorCount = ChopWaves + ChopWaves / 4 + RippleLayers * 2;
    private static readonly Vector4[] detailVectors = new Vector4[DetailVectorCount];

    // Detail-wave clock in seconds: follows the simulation speed and stops on pause.
    private static double detailTime;
    private static long detailStamp;

    private const int GlobalsSlot = 8;
    private const int InstancesSlot = 9;
    private const int InstancesPerDraw = 512; // matches MAX_INSTANCES in WaterCommon.hlsli
    private static readonly int GlobalsSize = Marshal.SizeOf(typeof(Globals)) + DetailVectorCount * 16;
    private static readonly int InstancesSize = InstancesPerDraw * OceanQuadtree.Stride * 16;

    private static readonly OceanQuadtree quadtree = new OceanQuadtree();

    // Health, read by the game thread to decide which planets are handed over.
    private static volatile bool failed;
    private static volatile bool shadersReady;
    private static volatile string failureMessage;

    /// <summary>Planets handed over this frame (published by the game thread).</summary>
    private static volatile WaterSnapshot[] handled = new WaterSnapshot[0];

    public static bool Failed => failed;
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

        bool begun = false;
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

                if (!begun)
                {
                    rc.BeginProfilingBlock("WaterSurface");
                    Begin(rc, ShaderSet.ShadowVariant());
                    begun = true;
                }

                WriteGlobals(rc, water, cameraPos, ref viewProj, waves, amplitude);
                DrawInstances(rc);
            }
        }
        finally
        {
            if (begun)
            {
                End(rc);
                rc.EndProfilingBlock();
            }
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

    private static void Begin(MyRenderContext rc, int shadowVariant)
    {
        // Drop the G-buffer SRVs a previous pass may have left bound: depth is bound writable
        // below, and D3D would silently unbind it behind the stage caches otherwise.
        rc.PixelShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);
        rc.VertexShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);

        rc.SetScreenViewport();
        rc.SetRtv(MyGBuffer.Main.DepthStencil.Dsv, MyGBuffer.Main.LBuffer);
        rc.SetDepthStencilState(MyDepthStencilStateManager.DepthTestWrite);
        rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
        rc.SetBlendState(null);
        rc.SetInputLayout(null);
        rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
        rc.VertexShader.Set(ShaderSet.VertexShader);
        rc.PixelShader.Set(ShaderSet.PixelShaders[shadowVariant]);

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
        // The transparent stage expects the previous frame's cascades at b4 on every stage.
        rc.AllShaderStages.SetConstantBuffer(4, MyManagers.Shadows.ShadowCascades.CascadeConstantBufferOld);
        // b0 is the frame constants the stage already uses; s0-s5 are the standard samplers, s15 the shadow sampler it sets too.
    }

    private static void WriteGlobals(MyRenderContext rc, WaterSnapshot water, Vector3D cameraPos, ref Matrix viewProj, bool waves, double amplitude)
    {
        double noisePerMetre = water.WaveScale * WaveNoiseMirror.Frequency;
        var light = MyRender11.Environment.Data.EnvironmentLight;
        Vector3 toSun = -light.SunLightDirection;
        Vector3 sun = light.SunColorRaw * light.SunDiffuseFactor / MathHelper.Pi;
        var fog = (Vector3)water.FogColor;

        var g = new Globals
        {
            ViewProj = Matrix.Transpose(viewProj),
            PlanetCenterRadius = new Vector4((Vector3)(water.Center - cameraPos), (float)water.Radius),
            TideDirHeight = new Vector4((Vector3)water.TideDirection, water.TideHeight),
            GridParams = new Vector4(OceanQuadtree.GridCells, 1f / OceanQuadtree.GridCells, 0f, 0f),
            SunDirAmbient = new Vector4(toSun, 0.04f),
            SeaColor = new Vector4(fog, 1f),
            SunColor = new Vector4(sun, 0f),
            WaveParams = new Vector4((float)amplitude, (float)(water.Radius * noisePerMetre), (float)noisePerMetre, waves ? 1f : 0f),
        };

        var config = Config.Current;
        float seaState = MathHelper.Clamp(0.3f + 0.7f * (float)amplitude, 0.3f, 2f);
        g.DetailParams = new Vector4(config.DetailWaves, config.Foam, (float)config.DebugView, seaState);
        g.ShadingParams = new Vector4(0.3f, 2e-4f, 0.75f, 0f);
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
        }
    }

    private static void DrawInstances(MyRenderContext rc)
    {
        int verticesPerPatch = OceanQuadtree.GridCells * OceanQuadtree.GridCells * 6;
        IConstantBuffer cb = rc.GetObjectCB(InstancesSize);
        for (int first = 0; first < quadtree.Count; first += InstancesPerDraw)
        {
            int count = Math.Min(InstancesPerDraw, quadtree.Count - first);
            var mapping = MyMapping.MapDiscard(rc, cb);
            mapping.WriteAndPosition(quadtree.Instances, count * OceanQuadtree.Stride, first * OceanQuadtree.Stride);
            mapping.Unmap();
            rc.DeviceContext.VertexShader.SetConstantBuffer(InstancesSlot, cb.Buffer);
            rc.DrawInstanced(verticesPerPatch, count, 0, 0);
        }
    }
}
