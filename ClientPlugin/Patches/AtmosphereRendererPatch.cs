using ClientPlugin.Render;
using HarmonyLib;
using VRage.Render11.RenderContext;
using VRageRender;

namespace ClientPlugin.Patches;

/// <summary>
/// Draws the sea right before the atmosphere in the transparent stage (PLAN 5.5), so the
/// atmosphere pass reads the sea's depth and hazes it like terrain. RenderGBuffer runs once
/// per frame for the main view; rc may be a deferred context on a worker thread.
/// </summary>
[HarmonyPatch(typeof(MyAtmosphereRenderer), nameof(MyAtmosphereRenderer.RenderGBuffer))]
public static class AtmosphereRendererPatch
{
    public static void Prefix(MyRenderContext rc)
    {
        // Never throws; switches itself off on the first error.
        WaterRenderer.Draw(rc);
    }
}
