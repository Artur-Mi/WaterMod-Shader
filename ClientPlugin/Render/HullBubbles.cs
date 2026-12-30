using System;
using ClientPlugin.Bridge;
using SharpDX.Direct3D;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// M8 step 6: draws the bubbles in a ship's water (<see cref="HullFluid.Bubbles"/>) for an eye in it, after the water around the eye. One quad each,
/// added up in two small targets: soft haze in a quarter of the picture a side, single bubbles near the eye in half; then lit and blended over the
/// picture in one pass. Fails alone: an error switches only the bubbles off for the session.
/// </summary>
public static class HullBubbles
{
    private const int ListSlot = 0, SpriteSlot = 8, DepthSlot = 22;     // t0 (vertex), t8, t22 (pixel)
    private const int ShadowSlot = 16;                                  // t16 (vertex), the sun's shadow maps
    private const int HazeSlot = 8, SingleSlot = 9;                     // t8, t9 of the pass that lights them

    // 0 the haze, 1 the single ones; the vertex shaders once more for a game without shadows
    private static readonly ShaderMacro[][] Kinds =
    {
        null, new[] { new ShaderMacro("SINGLE", 1) },
        new[] { new ShaderMacro("NO_SHADOWS", null) }, new[] { new ShaderMacro("SINGLE", 1), new ShaderMacro("NO_SHADOWS", null) },
    };
    private static readonly MyVertexShaders.Id[] vertexShaders = new MyVertexShaders.Id[4];
    private static readonly MyPixelShaders.Id[] pixelShaders = new MyPixelShaders.Id[2];
    private static volatile bool prepared;
    private static bool failed;

    public static void ResetForSession() => failed = false;

    /// <summary>As <see cref="HullSpray.Prepare"/>.</summary>
    public static void Prepare(string folder)
    {
        lock (HullSpray.Preparing)
            if (!prepared)
                Load(folder);
    }

    private static void Load(string folder)
    {
        try
        {
            string vs = ShaderSet.FlatFile("HullBubblesVS.hlsl"), ps = ShaderSet.FlatFile("HullBubblesPS.hlsl");
            for (int i = 0; i < vertexShaders.Length; i++)
            {
                ShippedShaders.Offer(folder, vs, MyShaderProfile.vs_5_0, Kinds[i]);
                vertexShaders[i] = MyVertexShaders.Create(vs, Kinds[i]);
                if (vertexShaders[i] == MyVertexShaders.Id.NULL)
                    throw new InvalidOperationException("no vertex shader came back");
            }
            for (int i = 0; i < pixelShaders.Length; i++)
            {
                ShippedShaders.Offer(folder, ps, MyShaderProfile.ps_5_0, Kinds[i]);
                pixelShaders[i] = MyPixelShaders.Create(ps, Kinds[i]);
                if (pixelShaders[i] == MyPixelShaders.Id.NULL)
                    throw new InvalidOperationException("no pixel shader came back");
            }
            prepared = true;
        }
        catch (Exception e)
        {
            Log.Error(e, "Bubbles could not be prepared: under water ships leave none (the sea, its waves and foam stay)");
        }
    }

    /// <summary>From the postfix on the atmosphere, after the water around the eye.</summary>
    internal static void Draw(MyRenderContext rc, WaterSnapshot water, Vector3D camera, ref Matrix viewProj, in WaterRenderer.CameraState state, bool dryRooms)
    {
        if (failed || !prepared)
            return;
        bool ship = HullFluid.Bubbles(out var list, out var args, out long planet) && planet == water.PlanetId, splashes = Splashes.On(water.PlanetId) > 0, others = Fleet.AnyDrops(true, water.PlanetId);
        if (!ship && !splashes && !others || !ShaderSet.Ready(ShaderSet.Bubbles, dryRooms))
            return;
        IBorrowedRtvTexture haze = null, single = null;
        try
        {
            var sprite = HullSpray.Pictures();
            if (sprite == null)
                return;
            bool shadows = ShaderSet.ShadowVariant() != 0;
            rc.PixelShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);
            rc.VertexShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);
            rc.SetInputLayout(null);
            rc.SetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            rc.SetDepthStencilState(MyDepthStencilStateManager.IgnoreDepthStencil);
            rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
            WaterRenderer.BindLighting(rc, 0);
            WaterRenderer.WriteGlobals(rc, water, camera, ref viewProj, state);
            HullFluid.BindView(rc, camera);

            // Added up in the small ones
            int w = (MyRender11.ResolutionI.X + 3) / 4, h = (MyRender11.ResolutionI.Y + 3) / 4;
            haze = MyManagers.RwTexturesPool.BorrowRtv("WaterHullHaze", w, h, Format.R16G16B16A16_Float);
            single = MyManagers.RwTexturesPool.BorrowRtv("WaterHullBubbles", 2 * w, 2 * h, Format.R16G16B16A16_Float);
            rc.SetBlendState(MyBlendStateManager.BlendAdditive);
            rc.VertexShader.SetConstantBuffer(0, MyCommon.FrameConstants);
            if (shadows)
            {
                rc.VertexShader.SetConstantBuffer(4, MyManagers.Shadows.ShadowCascades.CascadeConstantBuffer);
                rc.VertexShader.SetSampler(15, MySamplerStateManager.Shadowmap);
                rc.VertexShader.SetSrv(ShadowSlot, MyManagers.Shadows.ShadowCascades.CascadeShadowmapArray);
            }
            rc.PixelShader.SetSrv(SpriteSlot, sprite);
            rc.PixelShader.SetSrv(DepthSlot, MyGBuffer.Main.DepthStencil.SrvDepth);
            for (int i = 0; i < 2; i++)
            {
                var sum = i == 0 ? haze : single;
                rc.ClearRtv(sum, default(RawColor4));
                rc.SetRtv(sum);
                rc.SetViewport(0, 0, w * (1 + i), h * (1 + i));
                rc.PixelShader.Set(pixelShaders[i]);
                if (ship || others)
                    rc.VertexShader.Set(vertexShaders[shadows ? i : i + 2]);
                if (ship)
                {
                    rc.VertexShader.SetSrv(ListSlot, list);
                    rc.DeviceContext.DrawInstancedIndirect(args.Buffer, 0);
                }
                if (others)
                {
                    Fleet.DrawDrops(rc, true, water.PlanetId, camera, ListSlot);
                    HullFluid.BindView(rc, camera);
                }
                if (splashes)
                    Splashes.DrawBubbles(rc, shadows ? i : i + 2);
            }

            // Lit and laid over the picture
            rc.PixelShader.SetSrv(SpriteSlot, null);
            rc.VertexShader.SetSrv(ListSlot, null);
            rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
            rc.SetRtv(MyGBuffer.Main.LBuffer);
            rc.SetScreenViewport();
            rc.SetBlendState(MyBlendStateManager.BlendAlphaPremultNoAlphaChannel);
            if (dryRooms)
            {
                DryWater.Bind(rc);
                DryWater.SetTriangle(rc);       // brings the sun in a flooded room along
            }
            else
                rc.VertexShader.Set(ShaderSet.VolumeVertexShader);
            rc.PixelShader.Set(ShaderSet.Pixel(ShaderSet.Bubbles, dryRooms));
            rc.PixelShader.SetSrv(HazeSlot, haze);
            rc.PixelShader.SetSrv(SingleSlot, single);
            WaterLights.Bind(rc, false);
            rc.Draw(3, 0);
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "Bubbles failed; switched off for this session (the sea, its waves and foam stay)");
        }
        finally
        {
            rc.VertexShader.SetSrv(ListSlot, null);
            rc.VertexShader.SetSrv(ShadowSlot, null);
            rc.PixelShader.SetSrv(HazeSlot, null);
            rc.PixelShader.SetSrv(SingleSlot, null);
            rc.PixelShader.SetSrv(DepthSlot, null);
            if (dryRooms)
                DryWater.Unbind(rc);
            HullFluid.UnbindView(rc);
            WaterRenderer.UnbindGlobals(rc);
            WaterRenderer.UnbindCommon(rc);
            rc.SetScreenViewport();
            haze?.Release();
            single?.Release();
        }
    }
}
