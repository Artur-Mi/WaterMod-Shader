using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ClientPlugin.Bridge;
using Sandbox.ModAPI;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Game-thread decision of which planets the plugin draws (PLAN 5.2, 5.13). A planet is
/// handled only when the plugin is enabled, the renderer is healthy with compiled shaders,
/// MSAA is off, the mod's sea can be hidden, and the planet is non-volumetric with a water
/// texture. Everything else stays with the mod's billboards.
/// </summary>
public static class WaterTakeover
{
    // The mod's water textures (TransparentMaterials in the mod). Lava, cheese, beans and the like stay with the mod.
    private static readonly HashSet<string> WaterTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "JWater", "JWater2", "JWaterDark", "JWaterFull", "JWaterFullLight", "JWaterLight", "JWaterOld", "JOcean",
    };

    private static Assembly patchedFor;
    private static string lastState;

    public static void Init()
    {
        WaterModBridge.SessionUnloading += OnSessionUnloading;
    }

    public static void Dispose()
    {
        WaterModBridge.SessionUnloading -= OnSessionUnloading;
        OnSessionUnloading();
    }

    private static void OnSessionUnloading()
    {
        WaterRenderer.PublishHandled(new WaterSnapshot[0]);
        BeamTint.Publish(new WaterSnapshot[0]);
        WaterRenderer.WantShaders = false;
        WaterRenderer.PublishNascente(false);
        NascenteBridge.WantedLayers = 0;
        ModSurfaceSuppression.Remove();
        patchedFor = null;
        lastState = null;
        WaterRenderer.ResetForSession();
    }

    /// <summary>
    /// The camera is in (or just above) a sea the plugin draws: the mod's underwater overrides, if set, belong to it (M6).
    /// Generous margin: above the water the mod clears its overrides anyway.
    /// </summary>
    private static bool CameraInHandledSea(WaterSnapshot[] handled)
    {
        var camera = Sandbox.Game.World.MySector.MainCamera;
        if (camera == null || handled.Length == 0)
            return false;
        foreach (var w in handled)
        {
            double r = (camera.Position - w.Center).Length();
            if (r < w.Radius + Math.Abs(w.TideHeight) + Math.Abs(w.WaveHeight * w.WaveHeightMultiplier) + 200)
                return true;
        }
        return false;
    }

    public static bool IsCandidate(WaterSnapshot w) =>
        w.Volumetric == false && w.Texture != null && WaterTextures.Contains(w.Texture);

    public static void Update()
    {
        var asm = WaterModBridge.ModAssembly;
        if (asm != null && asm != patchedFor)
        {
            patchedFor = asm;
            ModSurfaceSuppression.Apply(asm);
        }

        string notice = WaterRenderer.TakeFailureMessage();
        if (notice != null)
        {
            try { MyAPIGateway.Utilities?.ShowNotification(notice, 10000, "Red"); }
            catch { }
        }

        bool enabled = Config.Current.Enabled;
        bool msaa = MyRender11.MultisamplingEnabled;
        var candidates = WaterModBridge.Current.Waters.Where(IsCandidate).ToArray();

        // Nascente (PLAN-NASCENTE.md N1): its rivers and lakes need the same shaders, with or without a sea.
        bool nascenteReady = NascenteBridge.ApiReady && NascenteBridge.Current.Springs.Length > 0;
        bool nascenteWanted = enabled && !msaa && Config.Current.NascenteWater && nascenteReady;
        WaterRenderer.WantShaders = enabled && !msaa && (candidates.Length > 0 || nascenteWanted);

        WaterSnapshot[] handled;
        string reason;
        if (!enabled) { handled = new WaterSnapshot[0]; reason = "disabled in settings"; }
        else if (WaterRenderer.Failed) { handled = new WaterSnapshot[0]; reason = "renderer off after an error"; }
        else if (msaa) { handled = new WaterSnapshot[0]; reason = "MSAA is on (not supported yet)"; }
        else if (!ModSurfaceSuppression.Active) { handled = new WaterSnapshot[0]; reason = "the mod's sea cannot be hidden"; }
        else if (!WaterRenderer.ShadersReady) { handled = new WaterSnapshot[0]; reason = candidates.Length > 0 ? "waiting for shaders" : "no supported water"; }
        else { handled = candidates; reason = "drawing"; }

        // The order matters for a clean hand-over: hide the mod's sea and start drawing together.
        ModSurfaceSuppression.SetHandled(handled);
        WaterRenderer.PublishHandled(handled);
        BeamTint.Publish(handled);
        // Nascente stops drawing its water sheets within a tick of this (NascenteBridge.Update sends the layers).
        bool nascenteHandled = nascenteWanted && !WaterRenderer.Failed && WaterRenderer.ShadersReady;
        NascenteBridge.WantedLayers = nascenteHandled ? NascenteBridge.LayerSheets : 0;
        WaterRenderer.PublishNascente(nascenteHandled);
        Patches.UnderwaterFogPatch.Neutralise = !Config.Current.UseModUnderwaterFog && CameraInHandledSea(handled);

        string state = $"{reason}; handled {handled.Length} of {WaterModBridge.Current.Waters.Count} water planet(s)" +
                       (handled.Length > 0 ? " [" + string.Join(", ", handled.Select(h => h.PlanetId + " " + h.Texture)) + "]" : "") +
                       (nascenteHandled ? $"; Nascente drawn ({NascenteBridge.Current.Springs.Length} spring(s))"
                        : nascenteReady ? "; Nascente left to the mod" : "");
        if (state != lastState && reason != "waiting for shaders")
        {
            lastState = state;
            Log.Info("Sea renderer: " + state);
        }
    }
}
