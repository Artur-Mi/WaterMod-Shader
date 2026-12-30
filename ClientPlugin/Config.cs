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
    HullWater,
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
    Medium,
    High,
}

public enum HullWaterDetail
{
    Simple,
    Light,
    Normal,
    Fine,
}

public enum LocalLightsMode
{
    Off,
    Surface,
    Full,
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
    private WaterQuality basedOn = WaterQuality.High;
    private SsrQuality ssr = SsrQuality.Medium;
    private float glow = 1f;
    private bool ripples = true;
    private float meshDetail = 4f;
    private bool gpuTiming = false;
    private bool useModUnderwaterFog = false;
    private bool dryRooms = true;
    private bool flooding = true;
    private bool seaWaves = true;
    private bool hullWater = true;
    private HullWaterDetail hullDetail = HullWaterDetail.Normal;
    private float otherShips = 4f;
    private bool hullSpray = true;
    private bool splashes = true;
    private float underwaterFog = 0.5f;
    private bool overrideUnderwaterColor = false;
    private float darkDepth = 250f;
    private Color underwaterColor = new Color(10, 60, 140);
    private LocalLightsMode localLights = LocalLightsMode.Full;
    private float localLightCount = 16f;
    private bool localLightShadows = true;
    private float lightScatter = 1f;
    private bool costSweep = false;
    private bool applyingPreset;
    private static bool loading;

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

    [Dropdown(description: "Quality preset: sets Refraction, Reflections, Caustics, Ripples, Glow, Mesh detail, the dynamic water (simulated from High on, finer on Ultra), Local lights, Local light count and Local light shadows. Changing one of those switches to Custom.")]
    public WaterQuality Quality
    {
        get => quality;
        set
        {
            if (SetField(ref quality, value))
                ApplyPreset(value);
        }
    }

    /// <summary>The preset that was chosen last, which <see cref="WaterQuality.Custom"/> varies. Not in the dialog: what has no setting of its own goes by it.</summary>
    public WaterQuality BasedOn
    {
        get => basedOn;
        set => SetField(ref basedOn, value);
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

    [Checkbox(description: "Full small waves: about 30000 of them, from 35 m down to 10 cm, computed on the graphics card each frame (an FFT). Off: the eight simple waves and the ripples from before.")]
    public bool SeaWaves
    {
        get => seaWaves;
        set => SetField(ref seaWaves, value);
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

    [Separator("Transparency")]
    [Checkbox(description: "See-through water: seabed visible through the surface, refraction, depth colour, soft shore and shore foam. Copies the scene colour and depth each frame. Off is the Low preset (opaque sea, no copies).")]
    public bool Refraction
    {
        get => refraction;
        set => SetDriven(ref refraction, value);
    }

    [Checkbox(description: "What waves do to the sunlight on the seabed: moving light patterns, and shadows with a soft edge that sways. Needs Refraction.")]
    public bool Caustics
    {
        get => caustics;
        set => SetDriven(ref caustics, value);
    }

    [Dropdown(description: "Ships, cliffs, trees and shores mirrored in the sea, as far as they are on the screen (needs Refraction). Low looks into a coarser copy of the picture, High further and closer. Off mirrors only the sky.")]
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

    [Separator("Dynamic water")]
    [Checkbox(description: "Ships push the water: waves around the nearest moving hull, with foam and spray of its own, in place of the Water Mod's wake at that ship. Where a ship goes under, the sea runs in over its deck and closes. Costs only while a ship moves or sinks near you; how much is up to Hull detail.")]
    public bool HullWater
    {
        get => hullWater;
        set => SetDriven(ref hullWater, value);
    }

    [Dropdown(description: "How the water of ships is made. Simple: waves and foam that cost least, without spray; set by the Low and Medium presets. Light: waves, foam and spray that look much like the simulated ones, for weaker graphics cards; with both, none where a ship sinks or falls in, nor in rooms that flood. Normal: simulated, set by the High preset. Fine: simulated with smaller waves, thinner foam and more drops, for strong graphics cards: more than twice the cost of Normal. Set by the Ultra preset.")]
    public HullWaterDetail HullDetail
    {
        get => hullDetail;
        set => SetDriven(ref hullDetail, value);
    }

    [Slider(0f, 7f, 1f, SliderAttribute.SliderType.Integer, description: "How many other ships near you have waves, foam and spray of their own, too, made as with Hull detail Light, or Simple where that is set or the ship is further off, in place of the Water Mod's wake. Needs Hull water. Each costs a little of the frame rate while it sails.")]
    public float OtherShips
    {
        get => otherShips;
        set => SetDriven(ref otherShips, value);
    }

    [Checkbox(description: "Drops and spray thrown up by the simulated water, and its bubbles seen from under water. Needs Hull water. Off is a little cheaper.")]
    public bool HullSpray
    {
        get => hullSpray;
        set => SetDriven(ref hullSpray, value);
    }

    [Checkbox(description: "Rocks, wreckage and people that fall into the sea throw up water, drag bubbles down and leave foam and rings, in place of the Water Mod's small puff. Works without Hull water. Costs only while there are some.")]
    public bool Splashes
    {
        get => splashes;
        set => SetDriven(ref splashes, value);
    }

    [Checkbox(description: "No water inside airtight rooms, nor inside open boats until their rail goes under")]
    public bool DryRooms
    {
        get => dryRooms;
        set => SetDriven(ref dryRooms, value);
    }

    [Checkbox(description: "Dry rooms and open boats fill with water when their hull breaks, a door opens or their rail goes under, and drain when they are tight again, instead of at once. Only what you see: the ship's weight is up to the Water Mod. Needs Dry rooms.")]
    public bool Flooding
    {
        get => flooding;
        set => SetDriven(ref flooding, value);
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

    /// <summary>The water of ships is simulated: only that can burst into a room or close over a ship.</summary>
    internal bool SimulatesShips => hullWater && hullDetail >= HullWaterDetail.Normal;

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
            Reflections = (SsrQuality)q; // needs Refraction, so none on Low
            Ripples = q >= 1;
            Glow = q >= 1 ? 1f : 0f;
            MeshDetail = q switch { 0 => 3f, 1 => 3.5f, 2 => 4f, _ => 5f };
            LocalLights = q == 0 ? LocalLightsMode.Surface : LocalLightsMode.Full;
            LocalLightCount = q switch { 0 => 8f, 1 => 12f, 2 => 16f, _ => 32f };
            LocalLightShadows = q >= 2;
            HullWater = true;
            HullDetail = q switch { 0 => HullWaterDetail.Simple, 1 => HullWaterDetail.Simple, 2 => HullWaterDetail.Normal, _ => HullWaterDetail.Fine };
            OtherShips = q switch { 0 => 2f, 1 => 3f, 2 => 4f, _ => 7f };
            HullSpray = true;       // costs nothing without HullWater
            Splashes = true;
            DryRooms = true;
            Flooding = true;
            BasedOn = preset;
        }
        finally
        {
            applyingPreset = false;
        }
    }

    /// <summary>
    /// A file saved with a preset gets the preset's values as they are now: where a new version changed them, the old ones in the file
    /// would turn it into Custom.
    /// </summary>
    internal static Config Loaded(System.Func<Config> read)
    {
        loading = true;
        try
        {
            var config = read();
            config?.ApplyPreset(config.quality);
            return config;
        }
        finally
        {
            loading = false;
        }
    }

    /// <summary>A setting a preset drives: changing it by hand switches the preset to Custom.</summary>
    private void SetDriven<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
    {
        if (SetField(ref field, value, propertyName) && !applyingPreset && !loading && quality != WaterQuality.Custom)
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
