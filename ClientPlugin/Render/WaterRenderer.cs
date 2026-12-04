using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using SharpDX.Direct3D;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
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
    }

    private const int GlobalsSlot = 8;
    private const int InstancesSlot = 9;
    private const int InstancesPerDraw = 512; // matches MAX_INSTANCES in WaterCommon.hlsli
    private static readonly int GlobalsSize = Marshal.SizeOf(typeof(Globals));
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
                    Begin(rc);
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

    private static void Begin(MyRenderContext rc)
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
        rc.PixelShader.Set(ShaderSet.PixelShader);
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
        // b0 (frame), b4 (cascades) and the samplers the transparent stage set are untouched.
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

        IConstantBuffer cb = rc.GetObjectCB(GlobalsSize);
        var mapping = MyMapping.MapDiscard(rc, cb);
        mapping.WriteAndPosition(ref g);
        mapping.Unmap();
        rc.DeviceContext.VertexShader.SetConstantBuffer(GlobalsSlot, cb.Buffer);
        rc.DeviceContext.PixelShader.SetConstantBuffer(GlobalsSlot, cb.Buffer);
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
