using System;
using ClientPlugin.Render;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;

namespace ClientPlugin.Patches;

/// <summary>
/// M6: under water the Water Mod sets the game's weather overrides (fog density, colour, multiplier, atmo, skybox and
/// SunIntensityOverride). The game folds them into MySector here, once per simulation tick, and the lighting pass then
/// fogs every opaque pixel with them and dims the sun everywhere. While the plugin's underwater pass handles the sea the
/// camera is in, this postfix puts back the values the game would use without the overrides, so the fog is not applied
/// twice and the sun is not dimmed on top of the plugin's own absorption. The mod's override properties are never
/// touched: the moment the flag drops (plugin off, planet given back, <see cref="Config.UseModUnderwaterFog"/>), the
/// next tick applies the mod's values again.
/// </summary>
[HarmonyPatch(typeof(MySectorWeatherComponent), "ApplyCurrentWeather")]
public static class UnderwaterFogPatch
{
    /// <summary>Set by the game thread (WaterTakeover) each tick.</summary>
    public static volatile bool Neutralise;

    private static bool logged;
    private static bool failed;

    public static void Postfix(MySectorWeatherComponent __instance, MyWeatherEffectDefinition ___m_currentWeather, float ___m_nightValue)
    {
        if (!Neutralise || failed || ___m_currentWeather == null)
            return;
        try
        {
            var w = ___m_currentWeather;
            if (__instance.FogMultiplierOverride.HasValue) MySector.FogProperties.FogMultiplier = w.FogProperties.FogMultiplier;
            if (__instance.FogDensityOverride.HasValue) MySector.FogProperties.FogDensity = w.FogProperties.FogDensity;
            if (__instance.FogColorOverride.HasValue) MySector.FogProperties.FogColor = w.FogProperties.FogColor * (1f - ___m_nightValue * 0.5f);
            if (__instance.FogSkyboxOverride.HasValue) MySector.FogProperties.FogSkybox = w.FogProperties.FogSkybox;
            if (__instance.FogAtmoOverride.HasValue) MySector.FogProperties.FogAtmo = w.FogProperties.FogAtmo;
            if (__instance.SunIntensityOverride.HasValue) MySector.SunProperties.SunIntensity = w.SunIntensity;
            if (!logged && (__instance.FogDensityOverride.HasValue || __instance.SunIntensityOverride.HasValue))
            {
                logged = true;
                Log.Info("Underwater: the Water Mod's fog and sun overrides are set; the plugin's underwater pass replaces them on handled seas");
            }
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "Underwater fog override patch failed; the mod's underwater fog stays on");
        }
    }
}
