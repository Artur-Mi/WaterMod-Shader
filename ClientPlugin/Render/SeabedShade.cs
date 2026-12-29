using System;
using SharpDX.Direct3D;
using SharpDX.Mathematics.Interop;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;
using ClientPlugin.Bridge;

namespace ClientPlugin.Render;

/// <summary>
/// Shadows on the seabed, soft and swaying, as the waves bend the light that draws them (SeabedShadePS.hlsl). The game keeps the sun's shadows as a
/// mask over the screen and lights the scene with that; just before it does, this gives it a mask of its own instead. So the game does the
/// lighting, and nothing but the shadow gets softer. Goes with the light patterns on the seabed (setting Caustics), which follow the same mask.
///
/// Armed by the sea's pass for the next frame; the mask is borrowed on the render thread at frame start, drawn on the lighting job's context, read by
/// the sea's passes and given back after the transparent stage, all like <see cref="LocalLightSplit"/>. Fails alone: then shadows on the seabed have
/// the edge they have on land.
/// </summary>
public static class SeabedShade
{
    /// <summary>Pixels to a texel of the map that says where a shadow's edge is near. Also EDGE_CELL in SeabedShadePS.hlsl.</summary>
    private const int Cell = 8;

    /// <summary>Metres over the sea from which no edge on the seabed is wider than a pixel.</summary>
    private const double Highest = 250;

    /// <summary>The variance of the slopes of the simple waves, which are there when the FFT ones are not. Those have no map, so then nothing sways.</summary>
    private const float SimpleWaves = 0.02f;

    private const int ConstantsSlot = 8, WavesSlot = 18, MaskSlot = 20, EdgesSlot = 21;      // SeabedShadePS.hlsl
    private const int SeaSlot = 2, VolumeSlot = 6;                                            // WaterPS.hlsl

    private static readonly ShaderMacro[] EdgesMacros = { new ShaderMacro("SEABED_EDGES", 1) };
    private static MyPixelShaders.Id edgesShader = MyPixelShaders.Id.NULL, shader = MyPixelShaders.Id.NULL;
    private static volatile int state;      // of the shaders: 0 not asked for, 1 on their way, 2 ready, 3 failed
    private static volatile bool failed;

    private const int Vectors = 3 + SeaWaves.VectorCount;

    // What the sea's pass knew in the last frame, for this one
    private static volatile bool wantedNext;
    private static readonly Vector4[] next = new Vector4[Vectors];
    private static Vector3D nextCentre, nextPlace;
    private static MipMap nextWaves;

    // This frame's
    private static readonly Vector4[] now = new Vector4[Vectors];
    private static Vector3D centre, place;      // place: where the camera was when the waves were laid out
    private static MipMap waves;
    private static IBorrowedRtvTexture mask, edges;

    /// <summary>Decided at frame start, so that both jobs agree for the whole frame: there is a mask of our own.</summary>
    public static bool ThisFrame { get; private set; }

    public static void ResetForSession() => failed = false;

    private static void Load()
    {
        try
        {
            string ps = ShaderSet.FlatFile("SeabedShadePS.hlsl"), folder = ShaderSet.SourceDirectory();
            // Each right before its own: the next shader made takes what was offered last
            ShippedShaders.Offer(folder, ps, MyShaderProfile.ps_5_0, EdgesMacros);
            edgesShader = MyPixelShaders.Create(ps, EdgesMacros);
            ShippedShaders.Offer(folder, ps, MyShaderProfile.ps_5_0, null);
            shader = MyPixelShaders.Create(ps);
            state = edgesShader == MyPixelShaders.Id.NULL || shader == MyPixelShaders.Id.NULL ? 3 : 2;
        }
        catch (Exception e)
        {
            state = 3;
            Log.Error(e, "The shader for shadows on the seabed did not compile: they keep a hard edge");
        }
    }

    public static void Disarm() => wantedNext = false;

    /// <summary>The sea's pass, when it has drawn: the next frame shall have it.</summary>
    /// <param name="strength">of the small waves' slopes, as the sea's shader has it</param>
    public static void Arm(WaterSnapshot water, Vector3D camera, double height, float strength)
    {
        if (failed || height > Highest)
            return;
        Vector3 toSun = -MyRender11.Environment.Data.EnvironmentLight.SunLightDirection;
        if (Vector3.Dot(Vector3.Normalize((Vector3)(camera - water.Center)), toSun) < 0.04f)
            return;     // no sun, no shadows
        if (state == 0)
        {
            state = 1;
            ShaderSet.Start("seabed", Load);
        }
        if (state != 2)
            return;
        var config = Config.Current;
        Vector3 sea = WaterOptics.SeaColorLinear(water, config), inside = WaterOptics.Extinction(sea, config);
        Vector4 above = WaterOptics.Absorption(sea, config);
        float least = Math.Min(Math.Min(above.X, Math.Min(above.Y, above.Z)), Math.Min(inside.X, Math.Min(inside.Y, inside.Z)));
        nextWaves = SeaWaves.Shown ? SeaWaves.Map : null;
        nextCentre = water.Center;
        nextPlace = SeaWaves.Camera;
        next[0].W = (float)water.Radius;
        next[1] = new Vector4((Vector3)water.TideDirection, water.TideHeight);
        next[2] = new Vector4(strength, nextWaves != null ? 1 : 0, SimpleWaves, 4.6f / Math.Max(least, 1e-3f));
        SeaWaves.Write(next, 3);
        wantedNext = true;
    }

    /// <summary>Render thread, at MyRenderScheduler.Init (frame start).</summary>
    public static void BeginFrame()
    {
        try
        {
            Release();
            var gbuffer = MyGBuffer.Main;
            ThisFrame = wantedNext && !failed && Config.Current.Enabled && !WaterRenderer.Failed && gbuffer != null && gbuffer.SamplesCount <= 1 && !MyStereoRender.Enable
                && (nextWaves == null || nextWaves.Device == MyRender11.DeviceInstance);
            if (!ThisFrame)
                return;
            Array.Copy(next, now, Vectors);
            centre = nextCentre;
            place = nextPlace;
            waves = nextWaves;
            var size = gbuffer.LBuffer.Size;
            mask = MyManagers.RwTexturesPool.BorrowRtv("WaterSeabedShade", size.X, size.Y, SharpDX.DXGI.Format.R8_UNorm);
            edges = MyManagers.RwTexturesPool.BorrowRtv("WaterSeabedEdges", (size.X + Cell - 1) / Cell, (size.Y + Cell - 1) / Cell, SharpDX.DXGI.Format.R8_UNorm);
            // So that a frame whose light pass did not run has light on its seabed
            MyRender11.RC.ClearRtv(mask, new RawColor4(1, 1, 1, 1));
        }
        catch (Exception e)
        {
            Fail(e, "BeginFrame");
            ThisFrame = false;
            Release();
        }
    }

    /// <summary>
    /// Lighting job, right before MyLightsRendering.RenderDirectionalEnvironmentLight, with that pass's G-buffer and frame constants bound. Leaves the
    /// states as that pass finds them without us; its target, viewport and shaders it sets itself.
    /// </summary>
    /// <param name="shadows">the game's mask of the sun's shadows; ours instead of it when all went well</param>
    public static void Draw(MyRenderContext rc, ref ISrvTexture shadows)
    {
        if (!ThisFrame || mask == null || edges == null || shadows == null || failed)
            return;
        try
        {
            Vector3D camera = MyRender11.Environment.Matrices.CameraPosition, moved = camera - place;
            now[0] = new Vector4((Vector3)(centre - camera), now[0].W);
            for (int i = 0; i < 2 * SeaSpectrum.Tiles; i++)
            {
                // The tiles lie still in the world, the camera is a frame further
                ref Vector4 row = ref now[3 + i];
                double at = row.W + row.X * moved.X + row.Y * moved.Y + row.Z * moved.Z;
                row.W = (float)(at - Math.Floor(at));
            }
            IConstantBuffer cb = rc.GetObjectCB(Vectors * 16);
            var mapping = MyMapping.MapDiscard(rc, cb);
            mapping.WriteAndPosition(now, Vectors, 0);
            mapping.Unmap();

            var ps = rc.PixelShader;
            rc.SetBlendState(null);
            rc.SetDepthStencilState(MyDepthStencilStateManager.IgnoreDepthStencil);
            rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
            rc.SetInputLayout(null);
            rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
            rc.VertexShader.Set(ShaderSet.VolumeVertexShader);
            rc.DeviceContext.PixelShader.SetConstantBuffer(ConstantsSlot, cb.Buffer);
            ps.SetConstantBuffer(4, MyManagers.Shadows.ShadowCascades.CascadeConstantBuffer);
            ps.SetSampler(15, MySamplerStateManager.Shadowmap);
            ps.SetSrv(16, MyManagers.Shadows.ShadowCascades.CascadeShadowmapArray);
            ps.SetSrv(WavesSlot, waves);

            rc.SetRtv(edges);
            rc.SetViewport(0, 0, edges.Size.X, edges.Size.Y);
            ps.Set(edgesShader);
            rc.Draw(3, 0);

            rc.SetRtv(mask);
            rc.SetViewport(0, 0, mask.Size.X, mask.Size.Y);
            ps.SetSrv(MaskSlot, shadows);
            ps.SetSrv(EdgesSlot, edges);
            ps.Set(shader);
            rc.Draw(3, 0);
            shadows = mask;
        }
        catch (Exception e)
        {
            Fail(e, "Draw");
        }
        finally
        {
            rc.SetRtvNull();
            rc.PixelShader.SetSrv(WavesSlot, null);
            rc.PixelShader.SetSrv(MaskSlot, null);
            rc.PixelShader.SetSrv(EdgesSlot, null);
            rc.DeviceContext.PixelShader.SetConstantBuffer(ConstantsSlot, null);
            rc.SetRasterizerState(null);
            rc.SetBlendState(MyBlendStateManager.BlendAdditive);
        }
    }

    /// <summary>For the light patterns on the seabed (WaterPS.hlsl reads it when SkyParams.y is 1).</summary>
    public static void Bind(MyRenderContext rc, bool volume)
    {
        if (ThisFrame && mask != null)
            rc.PixelShader.SetSrv(volume ? VolumeSlot : SeaSlot, mask);
    }

    public static void Unbind(MyRenderContext rc, bool volume) => rc.PixelShader.SetSrv(volume ? VolumeSlot : SeaSlot, null);

    /// <summary>Render thread, after the transparent stage's context was executed.</summary>
    public static void EndFrame() => Release();

    private static void Release()
    {
        mask?.Release();
        edges?.Release();
        mask = edges = null;
    }

    private static void Fail(Exception e, string where)
    {
        if (!failed)
            Log.Error(e, $"Soft shadows on the seabed failed in {where}: they keep a hard edge for this session");
        failed = true;
    }
}
