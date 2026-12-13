using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ClientPlugin.Settings;
using ClientPlugin.Settings.Elements;
using VRageMath;

namespace ClientPlugin;

public enum WaterDebugView
{
    None,
    LightingOnly,
    ShadowTerm,
    Normals,
    Gloss,
    FoamMask,
    Thickness,
    Refraction,
    Caustics,
    Reflections,
    Underwater,
    LocalLights,
    DynamicWaves,
}

public enum WaterQuality
{
    Low,
    Medium,
    High,
    Ultra,
    Custom,
}

public enum SsrQuality
{
    Off,
    Low,
    High,
}

public enum LocalLightsMode
{
    Off,
    Surface,
    Full,
}

public enum FoamStyle
{
    Classic,
    Rich,
}

public class Config : INotifyPropertyChanged
{
    #region Options

    private bool enabled = true;
    private bool debugDraw = false;
    private bool parityProbe = false;
    private float detailWaves = 1f;
    private float foam = 1f;
    private bool refraction = true;
    private bool caustics = true;
    private float clarity = 1f;
    private bool overrideColor = false;
    private Color seaColor = new Color(20, 90, 90);
    private WaterDebugView debugView = WaterDebugView.None;
    private WaterQuality quality = WaterQuality.High;
    private SsrQuality ssr = SsrQuality.Low;
    private float glow = 1f;
    private bool ripples = true;
    private float meshDetail = 4f;
    private bool gpuTiming = false;
    private bool useModUnderwaterFog = false;
    private float underwaterFog = 0.5f;
    private bool overrideUnderwaterColor = false;
    private float darkDepth = 250f;
    private Color underwaterColor = new Color(10, 60, 140);
    private LocalLightsMode localLights = LocalLightsMode.Full;
    private float localLightCount = 16f;
    private bool localLightShadows = true;
    private float lightScatter = 1f;
    private FoamStyle foamStyle = FoamStyle.Rich;
    private bool dynamicWaves = true;
    private float wakeStrength = 1f;
    private float splashStrength = 1f;
    private float interactionFoam = 1f;
    private float foamLife = 10f; // M8 step F0 fix: was 25 (the user: the foam lives too long)
    private bool hideModWakes = true;
    private bool costSweep = false;
    private bool applyingPreset;

    #endregion

    #region User interface

    public readonly string Title = "Water Mod Shader";

    [Separator("General")]
    [Checkbox(description: "Draw the sea with the GPU water surface. Off gives the sea back to the Water Mod at once.")]
    public bool Enabled
    {
        get => enabled;
        set => SetField(ref enabled, value);
    }

    [Dropdown(description: "Quality preset: sets Refraction, Reflections, Caustics, Ripples, Glow, Mesh detail, Local lights, Local light count, Local light shadows and Dynamic waves. Changing one of those switches to Custom.")]
    public WaterQuality Quality
    {
        get => quality;
        set
        {
            if (SetField(ref quality, value))
                ApplyPreset(value);
        }
    }

    [Slider(2.5f, 6f, 0.25f, description: "Mesh density: a patch splits when the camera is closer than this many patch sizes. Higher is smoother far away and costs more vertices.")]
    public float MeshDetail
    {
        get => meshDetail;
        set => SetDriven(ref meshDetail, value);
    }

    [Checkbox(description: "The two scrolling ripple-noise layers on top of the directional chop. Off is cheaper.")]
    public bool Ripples
    {
        get => ripples;
        set => SetDriven(ref ripples, value);
    }

    [Slider(0f, 2f, 0.05f, description: "Sub-surface glow: sunlight shining through backlit wave crests, tinted by the sea colour.")]
    public float Glow
    {
        get => glow;
        set => SetDriven(ref glow, value);
    }

    [Slider(0f, 2f, 0.05f, description: "Strength of the visual-only small waves (chop and ripples) on top of the physics swell. 0 shows the swell alone.")]
    public float DetailWaves
    {
        get => detailWaves;
        set => SetField(ref detailWaves, value);
    }

    [Slider(0f, 2f, 0.05f, description: "Amount of foam on wave crests. Scales with wave height and weather.")]
    public float Foam
    {
        get => foam;
        set => SetField(ref foam, value);
    }

    [Dropdown(description: "Rich: bubbly whitecaps from lower crests, foam that lingers a few seconds after a crest passes, and foam seen from below the surface. Classic: the crest foam of earlier versions.")]
    public FoamStyle FoamStyle
    {
        get => foamStyle;
        set => SetField(ref foamStyle, value);
    }

    [Separator("Transparency")]
    [Checkbox(description: "See-through water: seabed visible through the surface, refraction, depth colour, soft shore and shore foam. Copies the scene colour and depth each frame. Off is the Low preset (opaque sea, no copies).")]
    public bool Refraction
    {
        get => refraction;
        set => SetDriven(ref refraction, value);
    }

    [Checkbox(description: "Animated light patterns on the sunlit seabed seen through shallow water. Needs Refraction.")]
    public bool Caustics
    {
        get => caustics;
        set => SetDriven(ref caustics, value);
    }

    [Dropdown(description: "Screen-space reflections of ships, cliffs and shores (needs Refraction, which makes the scene copies). Low marches fewer steps. Misses fall back to the sky reflection.")]
    public SsrQuality Reflections
    {
        get => ssr;
        set => SetDriven(ref ssr, value);
    }

    [Slider(0.2f, 4f, 0.05f, description: "How clear the water is. Higher sees deeper; lower turns to the sea colour sooner.")]
    public float Clarity
    {
        get => clarity;
        set => SetField(ref clarity, value);
    }

    [Slider(0.1f, 4f, 0.05f, description: "How thick the water looks from inside: higher fades distant things into the water colour sooner, lower sees further")]
    public float UnderwaterFog
    {
        get => underwaterFog;
        set => SetField(ref underwaterFog, value);
    }

    [Slider(30f, 1500f, 10f, description: "Depth in metres where the daylight from above is down to 1%: below it the sea goes from deep blue to black")]
    public float DarkDepth
    {
        get => darkDepth;
        set => SetField(ref darkDepth, value);
    }

    [Checkbox(description: "Use the colour below for the water seen from inside, instead of the sea colour")]
    public bool OverrideUnderwaterColor
    {
        get => overrideUnderwaterColor;
        set => SetField(ref overrideUnderwaterColor, value);
    }

    [Color(description: "Colour of the water seen from inside, near the surface; deeper down it still darkens and turns bluer as the light from above is absorbed")]
    public Color UnderwaterColor
    {
        get => underwaterColor;
        set => SetField(ref underwaterColor, value);
    }

    [Checkbox(description: "Under water, use the Water Mod's own fog and sun dimming instead of this plugin's underwater pass (absorption, scattering, caustics)")]
    public bool UseModUnderwaterFog
    {
        get => useModUnderwaterFog;
        set => SetField(ref useModUnderwaterFog, value);
    }

    [Checkbox(description: "Use the colour below as the deep sea colour instead of the planet's colour from the Water Mod")]
    public bool OverrideColor
    {
        get => overrideColor;
        set => SetField(ref overrideColor, value);
    }

    [Color(description: "Deep sea colour used when the override is on")]
    public Color SeaColor
    {
        get => seaColor;
        set => SetField(ref seaColor, value);
    }

    [Separator("Lights")]
    [Dropdown(description: "Ship, station and character lights on the sea. Surface: highlights on the water and lit foam. Full: also light glowing in the water, spotlight beams, and under water local light kept apart from daylight.")]
    public LocalLightsMode LocalLights
    {
        get => localLights;
        set => SetDriven(ref localLights, value);
    }

    [Slider(4f, 32f, 4f, description: "How many of the nearest lights the sea uses.")]
    public float LocalLightCount
    {
        get => localLightCount;
        set => SetDriven(ref localLightCount, value);
    }

    [Checkbox(description: "Spotlight shadows on the sea and in light beams (the game's spotlight shadow maps, at most 4).")]
    public bool LocalLightShadows
    {
        get => localLightShadows;
        set => SetDriven(ref localLightShadows, value);
    }

    [Slider(0f, 3f, 0.05f, description: "How brightly the water glows around lights and in spotlight beams.")]
    public float LightScatter
    {
        get => lightScatter;
        set => SetField(ref lightScatter, value);
    }

    [Separator("Interaction")]
    [Checkbox(description: "Waves from ships, characters and objects touching the water: bow waves and wakes behind moving hulls, rings where things fall in or come out, and the foam they churn up. Runs a small wave simulation around the camera on the GPU.")]
    public bool DynamicWaves
    {
        get => dynamicWaves;
        set => SetDriven(ref dynamicWaves, value);
    }

    [Slider(0f, 3f, 0.05f, description: "Height of the waves moving hulls and bodies push up: bow waves and wakes.")]
    public float WakeStrength
    {
        get => wakeStrength;
        set => SetField(ref wakeStrength, value);
    }

    [Slider(0f, 3f, 0.05f, description: "Height of the rings from things falling into or coming out of the water, and from explosions at the surface.")]
    public float SplashStrength
    {
        get => splashStrength;
        set => SetField(ref splashStrength, value);
    }

    [Slider(0f, 3f, 0.05f, description: "How much foam wakes, splashes and breaking bow waves leave on the water.")]
    public float InteractionFoam
    {
        get => interactionFoam;
        set => SetField(ref interactionFoam, value);
    }

    [Slider(5f, 120f, 1f, description: "Seconds the foam of wakes and splashes takes to fade to about a third.")]
    public float FoamLife
    {
        get => foamLife;
        set => SetField(ref foamLife, value);
    }

    [Checkbox(description: "Hide the Water Mod's flat foam wake sprites behind grids while Dynamic waves draws the wakes, on the seas this plugin draws.")]
    public bool HideModWakes
    {
        get => hideModWakes;
        set => SetField(ref hideModWakes, value);
    }

    [Separator("Debug")]
    [Dropdown(description: "Show one term of the sea shading instead of the final colour")]
    public WaterDebugView DebugView
    {
        get => debugView;
        set => SetField(ref debugView, value);
    }

    [Checkbox(description: "Measure the sea pass on the GPU with timestamp queries and log a rolling average every 5 seconds")]
    public bool GpuTiming
    {
        get => gpuTiming;
        set => SetField(ref gpuTiming, value);
    }

    [Checkbox(description: "With GpuTiming on and the camera still: step through the presets and High with one feature off, one per timing window, and log each. Turns itself off when done. Does not change your settings.")]
    public bool CostSweep
    {
        get => costSweep;
        set => SetField(ref costSweep, value);
    }

    [Checkbox(description: "Draw each water sphere outline and the mod's surface points around the camera")]
    public bool DebugDraw
    {
        get => debugDraw;
        set => SetField(ref debugDraw, value);
    }

    [Checkbox(description: "Every 5 seconds, log the max error between the GPU wave function (C# mirror) and the mod's own wave height at 64 points around the camera")]
    public bool ParityProbe
    {
        get => parityProbe;
        set => SetField(ref parityProbe, value);
    }

    #endregion

    #region Presets

    private void ApplyPreset(WaterQuality preset)
    {
        if (preset == WaterQuality.Custom)
            return;
        applyingPreset = true;
        try
        {
            int q = (int)preset; // Low 0 .. Ultra 3
            Refraction = q >= 1;
            Caustics = q >= 2;
            Reflections = q == 3 ? SsrQuality.High : q == 2 ? SsrQuality.Low : SsrQuality.Off;
            Ripples = q >= 1;
            Glow = q >= 1 ? 1f : 0f;
            MeshDetail = q switch { 0 => 3f, 1 => 3.5f, 2 => 4f, _ => 5f };
            LocalLights = q == 0 ? LocalLightsMode.Surface : LocalLightsMode.Full;
            LocalLightCount = q switch { 0 => 8f, 1 => 12f, 2 => 16f, _ => 32f };
            LocalLightShadows = q >= 2;
            DynamicWaves = q >= 1;
        }
        finally
        {
            applyingPreset = false;
        }
    }

    /// <summary>A setting a preset drives: changing it by hand switches the preset to Custom.</summary>
    private void SetDriven<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
    {
        if (SetField(ref field, value, propertyName) && !applyingPreset && quality != WaterQuality.Custom)
            SetField(ref quality, WaterQuality.Custom, nameof(Quality));
    }

    #endregion

    #region Property change notification boilerplate

    public static readonly Config Default = new Config();
    public static readonly Config Current = ConfigStorage.Load();

    public event PropertyChangedEventHandler PropertyChanged;

    protected virtual void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    #endregion
}
