using System;
using SharpDX.Mathematics.Interop;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// M7: under water, a copy of the LBuffer taken just before the game's directional/environment pass holds exactly the
/// point and spot light (PLAN 16.2 (1)), so the volume pass can dim daylight and local light each by its own water
/// path. Borrowed and cleared at frame start and released after the transparent stage ran, both on the render thread;
/// the copy itself is recorded on the lighting job's context, which the GPU runs before the transparent stage.
/// </summary>
public static class LocalLightSplit
{
    /// <summary>Set by the water pass each frame: the camera is at, under or close to the water.</summary>
    public static volatile bool WantedNext;

    /// <summary>Decided at frame start, so both jobs agree for the whole frame.</summary>
    public static bool ThisFrame { get; private set; }

    public static IBorrowedRtvTexture Texture { get; private set; }

    private static bool failed;

    /// <summary>Render thread, at MyRenderScheduler.Init (frame start, right after the G-buffer is cleared).</summary>
    public static void BeginFrame()
    {
        try
        {
            Release();
            var gbuffer = MyGBuffer.Main;
            ThisFrame = WantedNext && !failed && Config.Current.Enabled && !WaterRenderer.Failed
                        && gbuffer != null && gbuffer.SamplesCount <= 1;
            if (!ThisFrame)
                return;
            var size = gbuffer.LBuffer.Size;
            Texture = MyManagers.RwTexturesPool.BorrowRtv("WaterLocalLight", size.X, size.Y, MyGBuffer.LBufferFormat);
            // Cleared, so a frame whose capture did not run reads zero local light.
            MyRender11.RC.ClearRtv(Texture, default(RawColor4));
        }
        catch (Exception e)
        {
            Fail(e, "BeginFrame");
        }
    }

    /// <summary>Lighting job, prefix on MyLightsRendering.RenderDirectionalEnvironmentLight: the LBuffer holds point + spot light only.</summary>
    public static void Capture(MyRenderContext rc)
    {
        try
        {
            if (!ThisFrame || Texture == null)
                return;
            // The directional pass binds the LBuffer as its target again itself.
            rc.SetRtvNull();
            rc.CopyResource(MyGBuffer.Main.LBuffer, Texture);
        }
        catch (Exception e)
        {
            Fail(e, "Capture");
        }
    }

    /// <summary>Render thread, after the transparent stage's context was executed.</summary>
    public static void EndFrame()
    {
        try
        {
            Release();
        }
        catch (Exception e)
        {
            Fail(e, "EndFrame");
        }
    }

    private static void Release()
    {
        Texture?.Release();
        Texture = null;
    }

    private static void Fail(Exception e, string where)
    {
        if (!failed)
            Log.Error(e, $"Local light split failed in {where}; switched off for this session (the water keeps rendering as in M6)");
        failed = true;
        ThisFrame = false;
        try
        {
            Release();
        }
        catch
        {
            Texture = null;
        }
    }
}
