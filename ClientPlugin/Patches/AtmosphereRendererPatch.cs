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
    public static bool Prefix(MyRenderContext rc)
    {
        // Never throws; switches itself off on the first error. Returns false (skip the atmosphere and clouds) when every
        // pixel is under water: air haze does not belong on underwater paths (M6).
        return WaterRenderer.Draw(rc);
    }

    /// <summary>Right after the atmosphere: the underwater volume pass (M6), when the prefix recorded one.</summary>
    public static void Postfix(MyRenderContext rc)
    {
        WaterRenderer.DrawVolume(rc);
        WaterRenderer.DrawBubbles(rc);   // M8: the bubbles in a ship's water
        WaterRenderer.DrawSpray(rc);     // M8: a ship's spray
    }
}

/// <summary>
/// All of the game's glass is drawn, by both of its renderers, but not yet in the picture: the water before it goes over it (D23). Same context
/// as above.
/// </summary>
[HarmonyPatch(typeof(MyTransparentRendering), nameof(MyTransparentRendering.ResolveOIT))]
public static class GlassPatch
{
    public static void Prefix(MyRenderContext rc) => WaterRenderer.DrawBeforeGlass(rc);
}

/// <summary>
/// Render thread, right after the transparent stage's context was executed on the immediate context:
/// read back the sea pass's GPU timestamps (M5).
/// </summary>
[HarmonyPatch(typeof(MyTransparentRendering), nameof(MyTransparentRendering.ConsumeWork))]
public static class TransparentConsumeWorkPatch
{
    public static void Postfix()
    {
        GpuTimer.Collect();
        // M7: the local-light copy was only needed by the transparent stage's volume pass.
        LocalLightSplit.EndFrame();
        SeabedShade.EndFrame();
    }
}
