using System;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// The shade in the water, as a small map drawn between the sea's two steps (SeaShadePS.hlsl). Fails alone: then the water takes the shadow that
/// lies on its surface, with a hard edge.
/// </summary>
public static class SeaShade
{
    /// <summary>Pixels to a texel. Also SHADE_CELL in WaterCommon.hlsli.</summary>
    private const int Cell = 8;

    private const int Slot = 3;

    private static MyPixelShaders.Id shader = MyPixelShaders.Id.NULL;
    private static volatile int state;      // of the shader: 0 not asked for, 1 on its way, 2 ready, 3 failed
    private static bool failed;
    private static IBorrowedRtvTexture map;

    public static void ResetForSession() => failed = false;

    /// <summary>Every frame that wants it: false while its shader is not there.</summary>
    public static bool Ready()
    {
        if (state == 0)
        {
            state = 1;
            ShaderSet.Start("shade", Load);
        }
        return state == 2 && !failed;
    }

    private static void Load()
    {
        try
        {
            string ps = ShaderSet.FlatFile("SeaShadePS.hlsl");
            ShippedShaders.Offer(ShaderSet.SourceDirectory(), ps, MyShaderProfile.ps_5_0, null);
            shader = MyPixelShaders.Create(ps);
            state = shader == MyPixelShaders.Id.NULL ? 3 : 2;
        }
        catch (Exception e)
        {
            state = 3;
            Log.Error(e, "The shader for the shade in the water did not compile: shadows on the sea keep a hard edge");
        }
    }

    /// <summary>
    /// For the sea of one planet, and binds it for the second step. The maps of the first step, the scene's depth, the light and the globals are
    /// bound; the depth buffer must not be read. Leaves its target and states bound.
    /// </summary>
    public static void Draw(MyRenderContext rc)
    {
        if (!Ready())
            return;
        try
        {
            var size = MyGBuffer.Main.LBuffer.Size;
            int width = (size.X + Cell - 1) / Cell, rows = (size.Y + Cell - 1) / Cell;
            map ??= MyManagers.RwTexturesPool.BorrowRtv("WaterSeaShade", width, rows, SharpDX.DXGI.Format.R8G8_UNorm);
            rc.PixelShader.SetSrv(Slot, null);
            rc.SetRtv(map);
            rc.SetDepthStencilState(MyDepthStencilStateManager.IgnoreDepthStencil);
            rc.SetViewport(0, 0, width, rows);
            rc.VertexShader.Set(ShaderSet.VolumeVertexShader);
            rc.PixelShader.Set(shader);
            rc.Draw(3, 0);
            rc.SetRtvNull();        // or Direct3D quietly refuses to let the next shader read it
            rc.PixelShader.SetSrv(Slot, map);
        }
        catch (Exception e)
        {
            failed = true;
            Unbind(rc);
            Log.Error(e, "The shade in the water could not be drawn: shadows on the sea keep a hard edge for this session");
        }
    }

    public static void Unbind(MyRenderContext rc) => rc.PixelShader.SetSrv(Slot, null);

    /// <summary>At the end of the frame's sea.</summary>
    public static void Release()
    {
        map?.Release();
        map = null;
    }
}
