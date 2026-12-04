using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ClientPlugin.Settings;
using ClientPlugin.Settings.Elements;

namespace ClientPlugin;

public enum WaterDebugView
{
    None,
    LightingOnly,
    ShadowTerm,
    Normals,
    Gloss,
    FoamMask,
}

public class Config : INotifyPropertyChanged
{
    #region Options

    private bool enabled = true;
    private bool debugDraw = false;
    private bool parityProbe = false;
    private float detailWaves = 1f;
    private float foam = 1f;
    private WaterDebugView debugView = WaterDebugView.None;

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

    [Separator("Debug")]
    [Dropdown(description: "Show one term of the sea shading instead of the final colour")]
    public WaterDebugView DebugView
    {
        get => debugView;
        set => SetField(ref debugView, value);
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
