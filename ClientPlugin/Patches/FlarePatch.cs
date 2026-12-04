using System.Reflection;
using ClientPlugin.Render;
using HarmonyLib;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Patches;

/// <summary>
/// M7 fix: dims and tints each light's glare by the water between the camera and the light (<see cref="GlareDimming"/>).
/// Patches the per-flare overload of <c>MyFlareRenderer.Draw</c>, which receives the light's world position, colour
/// factor and intensity multiplier, before it adds the glare billboards.
/// </summary>
[HarmonyPatch]
public static class FlarePatch
{
    private static MethodBase TargetMethod() => AccessTools.Method(typeof(MyFlareRenderer), "Draw",
        new[] { typeof(FlareId), typeof(Vector3D), typeof(Vector3D), typeof(Vector4), typeof(float) });

    private static bool Prepare()
    {
        if (TargetMethod() != null)
            return true;
        Log.Info("MyFlareRenderer.Draw(FlareId, ...) not found; light glare is not dimmed under water");
        return false;
    }

    public static bool Prefix(Vector3D position, ref Vector4 colorFactor, ref float intensityMultiplier)
    {
        return GlareDimming.Apply(position, ref colorFactor, ref intensityMultiplier);
    }
}
