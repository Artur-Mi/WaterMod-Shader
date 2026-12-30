namespace ClientPlugin.Render;

/// <summary>
/// The quality settings the renderer uses this frame: normally the config, or the cost sweep's override
/// (M5). Kept separate so the sweep never changes the saved settings.
/// </summary>
public sealed class WaterQualitySettings
{
    public string Label;
    public WaterQuality Preset;
    public bool Refraction;
    public SsrQuality Reflections;
    public bool Caustics;
    public bool Ripples;
    public float Glow;
    public float MeshDetail;
    public LocalLightsMode LocalLights;
    public float LocalLightCount;
    public bool LocalLightShadows;
    public bool DryRooms;
    public bool HullWater = true, HullSpray = true;     // false: the cost sweep leaves them out; else the config says (HullFluid)
    public bool Budgeted = true;

    public static WaterQualitySettings FromConfig(Config c) => new WaterQualitySettings
    {
        Label = c.Quality.ToString(),
        // The shadow filter goes by it: one setting changed by hand must not make the whole sea dearer
        Preset = c.Quality == WaterQuality.Custom ? c.BasedOn : c.Quality,
        Refraction = c.Refraction,
        Reflections = c.Reflections,
        Caustics = c.Caustics,
        Ripples = c.Ripples,
        Glow = c.Glow,
        MeshDetail = c.MeshDetail,
        LocalLights = c.LocalLights,
        LocalLightCount = c.LocalLightCount,
        LocalLightShadows = c.LocalLightShadows,
        DryRooms = c.DryRooms,
    };

    /// <summary>The preset's values, as <see cref="Config"/> applies them. The hull water is not among them: it is no part of the sea's pass.</summary>
    public static WaterQualitySettings ForPreset(WaterQuality preset)
    {
        int q = (int)preset;
        return new WaterQualitySettings
        {
            Label = preset.ToString(),
            Preset = preset,
            Refraction = q >= 1,
            Caustics = q >= 2,
            Reflections = (SsrQuality)q,
            Ripples = q >= 1,
            Glow = q >= 1 ? 1f : 0f,
            MeshDetail = q switch { 0 => 3f, 1 => 3.5f, 2 => 4f, _ => 5f },
            LocalLights = q == 0 ? LocalLightsMode.Surface : LocalLightsMode.Full,
            LocalLightCount = q switch { 0 => 8f, 1 => 12f, 2 => 16f, _ => 32f },
            LocalLightShadows = q >= 2,
            DryRooms = true,
        };
    }

    public WaterQualitySettings With(string label, System.Action<WaterQualitySettings> change)
    {
        var copy = (WaterQualitySettings)MemberwiseClone();
        copy.Label = label;
        // Keeps Preset, so the shadow filter matches the preset it varies; the timing log gives it no budget.
        copy.Budgeted = false;
        change(copy);
        return copy;
    }

    public override string ToString() =>
        $"{Label} (Refraction {Refraction}, Reflections {Reflections}, Caustics {Caustics}, Ripples {Ripples}, Glow {Glow:F2}, MeshDetail {MeshDetail:F2}, LocalLights {LocalLights}, LocalLightCount {LocalLightCount:F0}, LocalLightShadows {LocalLightShadows}, DryRooms {DryRooms})";
}

/// <summary>
/// Debug cost sweep (M5): with the camera parked, steps through the presets and single-feature changes of
/// High, one per timing window, so the log gives each one's GPU time at the same view.
/// </summary>
public static class CostSweep
{
    private static WaterQualitySettings[] steps;
    private static int index = -1;
    private static bool warm;

    public static volatile WaterQualitySettings Override;

    private static WaterQualitySettings[] Build()
    {
        var high = WaterQualitySettings.ForPreset(WaterQuality.High);
        return new[]
        {
            WaterQualitySettings.ForPreset(WaterQuality.Low),
            WaterQualitySettings.ForPreset(WaterQuality.Medium),
            high,
            WaterQualitySettings.ForPreset(WaterQuality.Ultra),
            high.With("High-NoRefraction", s => { s.Refraction = false; }),
            high.With("High-NoReflections", s => s.Reflections = SsrQuality.Off),
            high.With("High-ReflectionsLow", s => s.Reflections = SsrQuality.Low),
            high.With("High-ReflectionsHigh", s => s.Reflections = SsrQuality.High),
            high.With("High-NoCaustics", s => s.Caustics = false),
            high.With("High-NoRipples", s => s.Ripples = false),
            high.With("High-NoGlow", s => s.Glow = 0),
            high.With("High-Mesh3", s => s.MeshDetail = 3f),
            // M7: High-NoLocalLights is the M6 sea (PLAN 16.7 rule 10), the baseline for the local lights' cost. High is
            // timed again right before it: the first in-game sweep drifted by ~1 ms over its 80 s with the same settings.
            high.With("High-again", s => { }),
            high.With("High-NoLocalLights", s => s.LocalLights = LocalLightsMode.Off),
            high.With("High-LightsSurface", s => s.LocalLights = LocalLightsMode.Surface),
            high.With("High-NoLightShadows", s => s.LocalLightShadows = false),
            // M8: only means something with a watertight room near the camera
            high.With("High-NoDryRooms", s => s.DryRooms = false),
            // M8: only beside a ship under way, with HullWater on. Last, as the ship's water starts anew after that
            high.With("High-NoHullSpray", s => s.HullSpray = false),
            high.With("High-NoHullWater", s => s.HullWater = false),
        };
    }

    /// <summary>Called at each timing report. Returns false while a step is warming up (do not log it).</summary>
    public static bool OnReport(out string finishedStep)
    {
        finishedStep = null;
        if (!Config.Current.CostSweep)
        {
            if (index >= 0)
            {
                index = -1;
                Override = null;
            }
            return true;
        }
        if (index < 0)
        {
            steps = Build();
            index = 0;
            warm = false;
            Override = steps[0];
            Log.Info($"Cost sweep: {steps.Length} steps; keep the camera still");
            return false;
        }
        if (!warm)
        {
            warm = true; // the first window after a change is discarded
            return false;
        }
        finishedStep = steps[index].Label;
        index++;
        warm = false;
        if (index >= steps.Length)
        {
            Log.Info("Cost sweep: done; switch CostSweep off to run it again");
            Override = null;
            Config.Current.CostSweep = false;
            index = -1;
        }
        else
            Override = steps[index];
        return true;
    }
}
