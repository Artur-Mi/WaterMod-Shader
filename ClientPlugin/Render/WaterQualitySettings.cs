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
    public FoamStyle FoamStyle; // M8: not driven by the presets; ForPreset uses Rich
    public bool DynamicWaves;
    public bool Budgeted = true;

    public static WaterQualitySettings FromConfig(Config c) => new WaterQualitySettings
    {
        Label = c.Quality.ToString(),
        Preset = c.Quality,
        Refraction = c.Refraction,
        Reflections = c.Reflections,
        Caustics = c.Caustics,
        Ripples = c.Ripples,
        Glow = c.Glow,
        MeshDetail = c.MeshDetail,
        LocalLights = c.LocalLights,
        LocalLightCount = c.LocalLightCount,
        LocalLightShadows = c.LocalLightShadows,
        FoamStyle = c.FoamStyle,
        DynamicWaves = c.DynamicWaves,
    };

    /// <summary>The preset's values, as <see cref="Config"/> applies them.</summary>
    public static WaterQualitySettings ForPreset(WaterQuality preset)
    {
        int q = (int)preset;
        return new WaterQualitySettings
        {
            Label = preset.ToString(),
            Preset = preset,
            Refraction = q >= 1,
            Caustics = q >= 2,
            Reflections = q == 3 ? SsrQuality.High : q == 2 ? SsrQuality.Low : SsrQuality.Off,
            Ripples = q >= 1,
            Glow = q >= 1 ? 1f : 0f,
            MeshDetail = q switch { 0 => 3f, 1 => 3.5f, 2 => 4f, _ => 5f },
            LocalLights = q == 0 ? LocalLightsMode.Surface : LocalLightsMode.Full,
            LocalLightCount = q switch { 0 => 8f, 1 => 12f, 2 => 16f, _ => 32f },
            LocalLightShadows = q >= 2,
            FoamStyle = FoamStyle.Rich,
            DynamicWaves = q >= 1,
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
        $"{Label} (Refraction {Refraction}, Reflections {Reflections}, Caustics {Caustics}, Ripples {Ripples}, Glow {Glow:F2}, MeshDetail {MeshDetail:F2}, LocalLights {LocalLights}, LocalLightCount {LocalLightCount:F0}, LocalLightShadows {LocalLightShadows}, FoamStyle {FoamStyle}, DynamicWaves {DynamicWaves})";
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
            // M8
            high.With("High-ClassicFoam", s => s.FoamStyle = FoamStyle.Classic),
            high.With("High-NoDynamicWaves", s => s.DynamicWaves = false),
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
