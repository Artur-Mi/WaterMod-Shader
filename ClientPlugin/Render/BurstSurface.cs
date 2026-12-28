using System;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// M8 step 7b (D22), render side: the simulated water in a room (<see cref="HullFluid"/>), as part of the sea's first step: into its depth and its
/// two maps, so that all of the sea's lighting is on it. Fails alone: without it the room's level rises, as <see cref="FloodSurfaces"/> draws it.
/// </summary>
public static class BurstSurface
{
    private const int FieldSlot = 8, ShutSlot = 9;      // t8, t9 of the pixel stage

    private static MyVertexShaders.Id vertexShader = MyVertexShaders.Id.NULL;
    private static MyPixelShaders.Id pixelShader = MyPixelShaders.Id.NULL;
    private static volatile int state;      // 0 not asked for, 1 on its way, 2 ready, 3 failed
    private static volatile bool failed;

    public static bool Usable => state == 2 && !failed;

    public static void ResetForSession() => failed = false;

    /// <summary>Every frame with dry rooms: the shaders are there when the first one is holed.</summary>
    public static void Prepare()
    {
        if (state != 0)
            return;
        state = 1;
        ShaderSet.Start("bursting water", Load);
    }

    private static void Load()
    {
        try
        {
            string folder = ShaderSet.SourceDirectory(), vs = ShaderSet.FlatFile("BurstVS.hlsl"), ps = ShaderSet.FlatFile("BurstPS.hlsl");
            ShippedShaders.Offer(folder, vs, MyShaderProfile.vs_5_0, null);
            vertexShader = MyVertexShaders.Create(vs);
            ShippedShaders.Offer(folder, ps, MyShaderProfile.ps_5_0, null);
            pixelShader = MyPixelShaders.Create(ps);
            state = 2;
        }
        catch (Exception e)
        {
            state = 3;
            Log.Error(e, "The shaders for water that bursts into a room did not compile: its level rises instead");
        }
    }

    /// <summary>In the sea's first step, after its mesh, with its targets and depth and the box (b12) bound.</summary>
    public static void Draw(MyRenderContext rc)
    {
        if (!Usable || !HullFluid.Room(out var surface, out var shut))
            return;
        try
        {
            rc.PixelShader.SetSrv(FieldSlot, surface);
            rc.PixelShader.SetSrv(ShutSlot, shut);
            rc.VertexShader.Set(vertexShader);
            rc.PixelShader.Set(pixelShader);
            rc.Draw(36, 0);
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "The water that bursts into a room could not be drawn; its level rises instead for this session");
        }
        finally
        {
            rc.PixelShader.SetSrv(FieldSlot, null);
            rc.PixelShader.SetSrv(ShutSlot, null);
        }
    }
}
