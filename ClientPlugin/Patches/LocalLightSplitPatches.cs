using ClientPlugin.Render;
using HarmonyLib;
using VRage.Render11.LightingStage;
using VRage.Render11.Render;
using VRage.Render11.RenderContext;

namespace ClientPlugin.Patches;

/// <summary>M7: frame start on the render thread; borrows and clears the local-light copy when it is wanted.</summary>
[HarmonyPatch(typeof(MyRenderScheduler), nameof(MyRenderScheduler.Init))]
public static class RenderSchedulerInitPatch
{
    public static void Prefix() => LocalLightSplit.BeginFrame();
}

/// <summary>
/// M7: just before the game's directional/environment pass the LBuffer holds exactly the point and spot light
/// (PLAN 16.2 (1)); copy it for the underwater volume pass. Runs on the lighting job's context.
/// </summary>
[HarmonyPatch(typeof(MyLightsRendering), nameof(MyLightsRendering.RenderDirectionalEnvironmentLight))]
public static class DirectionalLightPatch
{
    public static void Prefix(MyRenderContext rc) => LocalLightSplit.Capture(rc);
}
