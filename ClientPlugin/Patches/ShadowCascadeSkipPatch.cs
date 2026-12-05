using System;
using System.Reflection;
using ClientPlugin.Render;
using HarmonyLib;
using VRageRender;

namespace ClientPlugin.Patches;

/// <summary>
/// M7 fix: keeps the game's sun shadow cascades up to date while the sea is drawn.
/// <c>MyShadowCascades.PrepareQueries</c> skips re-rendering a cascade that held fewer than 10 opaque pixels last frame
/// (<c>MyRenderSettings.ShadowCascadeUsageBasedSkip</c>, on by default) and marks it invalid, but still gives it this
/// frame's matrices. The count only sees the opaque depth buffer, which the sea is not in, so looking down at open water
/// the near cascades were skipped: the sea read an old shadow map through new matrices, and the character's shadow on the
/// water lagged, moved in steps and showed a ghost copy. For the duration of that one call, while the sea was drawn last
/// frame, the skip is switched off; the game's own value is put back right after (finalizer, also on an exception).
/// Render thread. Any error switches only this patch off for the session; WaterPS's SunShadow then steps past
/// invalid cascades, which is right but coarser near the camera.
/// </summary>
[HarmonyPatch]
public static class ShadowCascadeSkipPatch
{
    private static bool failed;
    private static bool restore; // render thread only: the prefix switched the skip off and the finalizer puts it back

    private static MethodBase TargetMethod() => AccessTools.Method(typeof(MyShadowCascades), "PrepareQueries");

    private static bool Prepare()
    {
        if (TargetMethod() != null)
            return true;
        Log.Info("MyShadowCascades.PrepareQueries not found; near shadow cascades may be skipped over open water");
        return false;
    }

    public static void Prefix()
    {
        restore = false;
        if (failed || !WaterRenderer.KeepShadowCascades)
            return;
        try
        {
            if (MyRender11.Settings.ShadowCascadeUsageBasedSkip)
            {
                MyRender11.Settings.ShadowCascadeUsageBasedSkip = false;
                restore = true;
            }
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "Keeping the shadow cascades over the sea failed; switched off for this session");
        }
    }

    public static void Finalizer()
    {
        if (!restore)
            return;
        restore = false;
        MyRender11.Settings.ShadowCascadeUsageBasedSkip = true;
    }
}
