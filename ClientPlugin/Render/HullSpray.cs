using System;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;
using ShaderMacro = SharpDX.Direct3D.ShaderMacro;

namespace ClientPlugin.Render;

/// <summary>
/// M8 step 7: draws the spray of a ship's water (<see cref="HullFluid.Spray"/>) and the drops of splashes (<see cref="Splashes"/>) after the atmosphere and the planet's clouds:
/// it has no depth of its own, so before them the sky would be laid over it. One quad a drop, added up at half the picture's
/// size, then lit and blended over the picture in one pass. Fails alone: an error switches only the spray off for the session.
/// </summary>
public static class HullSpray
{
    private const int ListSlot = 0, SpriteSlot = 8, DepthSlot = 22;     // t0 (vertex), t8, t22 (pixel)
    internal const int ShadowSlot = 16;                                 // t16 (vertex), the sun's shadow maps

    // Once more for a game without shadows
    private static readonly ShaderMacro[][] Kinds = { null, new[] { new ShaderMacro("NO_SHADOWS", null) } };
    private static readonly MyVertexShaders.Id[] vertexShaders = new MyVertexShaders.Id[2];
    private static MyPixelShaders.Id pixelShader = MyPixelShaders.Id.NULL;
    private static byte[][] pictures;
    private static Sprite sprite;
    private static bool failed;

    public static void ResetForSession() => failed = false;

    /// <summary>Held while shader files that the kernels and <see cref="Splashes"/> both want are written and compiled.</summary>
    internal static readonly object Preparing = new object();

    /// <summary>With the kernels, on their thread, or for splashes on theirs: whichever comes first.</summary>
    public static void Prepare(string folder)
    {
        try
        {
            lock (Preparing)
                if (pictures == null)
                    Load(folder);
        }
        catch (Exception e)
        {
            pictures = null;
            Log.Error(e, "Spray could not be prepared: ships throw none (the sea and its waves stay)");
        }
    }

    private static void Load(string folder)
    {
        string vs = ShaderSet.FlatFile("HullSprayVS.hlsl"), ps = ShaderSet.FlatFile("HullSprayPS.hlsl");
        for (int i = 0; i < vertexShaders.Length; i++)
        {
            ShippedShaders.Offer(folder, vs, MyShaderProfile.vs_5_0, Kinds[i]);
            vertexShaders[i] = MyVertexShaders.Create(vs, Kinds[i]);
        }
        ShippedShaders.Offer(folder, ps, MyShaderProfile.ps_5_0, null);
        pixelShader = MyPixelShaders.Create(ps);
        pictures = SpraySprite.Make();
    }

    private sealed class Sprite : ISrvBindable, IDisposable
    {
        public readonly SharpDX.Direct3D11.Device Device = MyRender11.DeviceInstance;
        private readonly Texture2D texture;

        public Sprite(byte[][] mips)
        {
            var pins = new GCHandle[mips.Length];
            var data = new SharpDX.DataRectangle[mips.Length];
            for (int m = 0; m < mips.Length; m++)
            {
                pins[m] = GCHandle.Alloc(mips[m], GCHandleType.Pinned);
                data[m] = new SharpDX.DataRectangle(pins[m].AddrOfPinnedObject(), 2 * (SpraySprite.Size >> m));
            }
            try
            {
                texture = new Texture2D(Device, new Texture2DDescription
                {
                    Width = SpraySprite.Size, Height = SpraySprite.Size, MipLevels = mips.Length, ArraySize = 1, Format = Format.R8G8_UNorm,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource,
                }, data);
            }
            finally
            {
                foreach (var pin in pins) pin.Free();
            }
            Srv = new ShaderResourceView(Device, texture);
        }

        public ShaderResourceView Srv { get; }
        public string Name => "WaterHullSpraySprite";
        public SharpDX.Direct3D11.Resource Resource => texture;
        public Vector3I Size3 => new Vector3I(SpraySprite.Size, SpraySprite.Size, 1);
        public Vector2I Size => new Vector2I(SpraySprite.Size);

        public void Dispose()
        {
            Srv.Dispose();
            texture.Dispose();
        }
    }

    /// <summary>The pictures of drops and mist, for this device; <see cref="HullBubbles"/> draws with them too. Null: they could not be made.</summary>
    internal static ISrvBindable Pictures()
    {
        if (pictures == null)
            return null;
        if (sprite == null || sprite.Device != MyRender11.DeviceInstance)
        {
            sprite?.Dispose();
            sprite = null;
            sprite = new Sprite(pictures);
        }
        return sprite;
    }

    /// <summary>
    /// From the postfix on the atmosphere. variant: the surface pass's, whose shadow filter it takes.
    /// </summary>
    internal static void Draw(MyRenderContext rc, WaterSnapshot water, Vector3D camera, ref Matrix viewProj, in WaterRenderer.CameraState state, int variant)
    {
        if (failed || pictures == null)
            return;
        bool ship = HullFluid.Spray(out var list, out var args, out long planet) && planet == water.PlanetId, splashes = Splashes.On(water.PlanetId) > 0, others = Fleet.AnyDrops(false, water.PlanetId);
        if (!ship && !splashes && !others)
            return;
        IBorrowedRtvTexture sum = null;
        try
        {
            variant = ShaderSet.Resolve(variant % ShaderSet.ShadowVariants + ShaderSet.SpraySet * ShaderSet.ShadowVariants);
            if (variant < 0)
                return;                             // still on its way
            bool shadows = ShaderSet.ShadowVariant() != 0;
            var sprite = Pictures();
            rc.PixelShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);
            rc.VertexShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);
            rc.SetInputLayout(null);
            rc.SetPrimitiveTopology(SharpDX.Direct3D.PrimitiveTopology.TriangleList);
            rc.SetDepthStencilState(MyDepthStencilStateManager.IgnoreDepthStencil);
            rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
            WaterRenderer.BindLighting(rc, variant % ShaderSet.ShadowVariants);
            WaterRenderer.WriteGlobals(rc, water, camera, ref viewProj, state);
            HullFluid.BindView(rc, camera);

            // Added up at half size
            int w = (MyRender11.ResolutionI.X + 1) / 2, h = (MyRender11.ResolutionI.Y + 1) / 2;
            sum = MyManagers.RwTexturesPool.BorrowRtv("WaterHullSpray", w, h, Format.R16G16B16A16_Float);
            rc.ClearRtv(sum, default(RawColor4));
            rc.SetRtv(sum);
            rc.SetViewport(0, 0, w, h);
            rc.SetBlendState(MyBlendStateManager.BlendAdditive);
            rc.PixelShader.SetSrv(SpriteSlot, sprite);
            rc.PixelShader.SetSrv(DepthSlot, MyGBuffer.Main.DepthStencil.SrvDepth);
            rc.VertexShader.SetConstantBuffer(0, MyCommon.FrameConstants);
            if (shadows)
            {
                rc.VertexShader.SetConstantBuffer(4, MyManagers.Shadows.ShadowCascades.CascadeConstantBuffer);
                rc.VertexShader.SetSampler(15, MySamplerStateManager.Shadowmap);
                rc.VertexShader.SetSrv(ShadowSlot, MyManagers.Shadows.ShadowCascades.CascadeShadowmapArray);
            }
            if (ship || others)
            {
                rc.VertexShader.Set(vertexShaders[shadows ? 0 : 1]);
                rc.PixelShader.Set(pixelShader);
            }
            if (ship)
            {
                rc.VertexShader.SetSrv(ListSlot, list);
                rc.DeviceContext.DrawInstancedIndirect(args.Buffer, 0);
            }
            if (others)
            {
                Fleet.DrawDrops(rc, false, water.PlanetId, camera, ListSlot);
                HullFluid.BindView(rc, camera);
            }
            if (splashes)
                Splashes.DrawDrops(rc, shadows ? 0 : 1);

            // Lit and laid over the picture
            rc.PixelShader.SetSrv(SpriteSlot, null);
            rc.PixelShader.SetSrv(DepthSlot, null);
            rc.VertexShader.SetSrv(ListSlot, null);
            rc.VertexShader.SetSrv(ShadowSlot, null);
            rc.SetRtv(MyGBuffer.Main.LBuffer);
            rc.SetScreenViewport();
            rc.SetBlendState(MyBlendStateManager.BlendAlphaPremultNoAlphaChannel);
            rc.VertexShader.Set(ShaderSet.VolumeVertexShader);
            rc.PixelShader.Set(ShaderSet.Pixel(variant, false));
            rc.PixelShader.SetSrv(SpriteSlot, sum);
            WaterLights.Bind(rc, false);
            rc.Draw(3, 0);
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "Spray failed; switched off for this session (the sea and its waves stay)");
        }
        finally
        {
            Unbind(rc);
            sum?.Release();
        }
    }

    private static void Unbind(MyRenderContext rc)
    {
        rc.VertexShader.SetSrv(ListSlot, null);
        rc.VertexShader.SetSrv(ShadowSlot, null);
        rc.PixelShader.SetSrv(SpriteSlot, null);
        rc.PixelShader.SetSrv(DepthSlot, null);
        HullFluid.UnbindView(rc);
        WaterRenderer.UnbindGlobals(rc);
        WaterRenderer.UnbindCommon(rc);
        rc.SetScreenViewport();
    }
}
