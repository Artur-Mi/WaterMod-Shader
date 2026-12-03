using System.Collections.Generic;
using System.Diagnostics;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// Immutable per-water-planet data, built on the game thread, read by the render thread.
/// Never holds references to mod objects.
/// </summary>
public sealed class WaterSnapshot
{
    public readonly long PlanetId;
    public readonly Vector3D Center;
    public readonly double Radius;

    public readonly float WaveHeight;
    public readonly float WaveSpeed;
    public readonly float WaveScale;

    public readonly float TideHeight;
    public readonly float TideSpeed;
    public readonly Vector3D TideDirection;

    public readonly Vector3D FogColor;
    public readonly bool Transparent;
    public readonly bool Lit;

    /// <summary>Null when the reflection lookup is unavailable.</summary>
    public readonly bool? Volumetric;
    public readonly string Texture;
    public readonly bool? EnableFoam;

    /// <summary>NaN when the reflection lookup is unavailable.</summary>
    public readonly double WaveTimer;
    /// <summary>Stopwatch.GetTimestamp() when WaveTimer was read.</summary>
    public readonly long WaveTimerTimestamp;

    /// <summary>Weather multipliers at the camera (1,1 when unavailable).</summary>
    public readonly float WaveHeightMultiplier;
    public readonly float WaveScaleMultiplier;

    public WaterSnapshot(long planetId, Vector3D center, double radius,
        float waveHeight, float waveSpeed, float waveScale,
        float tideHeight, float tideSpeed, Vector3D tideDirection,
        Vector3D fogColor, bool transparent, bool lit,
        bool? volumetric, string texture, bool? enableFoam,
        double waveTimer, long waveTimerTimestamp,
        float waveHeightMultiplier, float waveScaleMultiplier)
    {
        PlanetId = planetId; Center = center; Radius = radius;
        WaveHeight = waveHeight; WaveSpeed = waveSpeed; WaveScale = waveScale;
        TideHeight = tideHeight; TideSpeed = tideSpeed; TideDirection = tideDirection;
        FogColor = fogColor; Transparent = transparent; Lit = lit;
        Volumetric = volumetric; Texture = texture; EnableFoam = enableFoam;
        WaveTimer = waveTimer; WaveTimerTimestamp = waveTimerTimestamp;
        WaveHeightMultiplier = waveHeightMultiplier; WaveScaleMultiplier = waveScaleMultiplier;
    }

    public override string ToString()
    {
        return $"planet {PlanetId}: center {Center.X:F1},{Center.Y:F1},{Center.Z:F1} radius {Radius:F2} m; " +
               $"wave height {WaveHeight} speed {WaveSpeed} scale {WaveScale}; " +
               $"tide height {TideHeight} speed {TideSpeed} dir {TideDirection.X:F3},{TideDirection.Y:F3},{TideDirection.Z:F3}; " +
               $"fog {FogColor.X:F3},{FogColor.Y:F3},{FogColor.Z:F3} transparent {Transparent} lit {Lit}; " +
               $"volumetric {Fmt(Volumetric)} texture {Texture ?? "n/a"} foam {Fmt(EnableFoam)}; " +
               $"waveTimer {WaveTimer:F3} @ {WaveTimerTimestamp}; weather mult height {WaveHeightMultiplier:F3} scale {WaveScaleMultiplier:F3}";
    }

    private static string Fmt(bool? b) => b.HasValue ? b.Value.ToString() : "n/a";
}

/// <summary>All water planets for one frame. Published by volatile reference swap.</summary>
public sealed class WaterFrame
{
    public static readonly WaterFrame Empty = new WaterFrame(new WaterSnapshot[0], Stopwatch.GetTimestamp());

    public readonly IReadOnlyList<WaterSnapshot> Waters;
    public readonly long Timestamp;

    public WaterFrame(IReadOnlyList<WaterSnapshot> waters, long timestamp)
    {
        Waters = waters;
        Timestamp = timestamp;
    }
}
