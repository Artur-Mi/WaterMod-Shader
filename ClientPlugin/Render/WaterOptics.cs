using System;
using ClientPlugin.Bridge;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>
/// The sea's optics (PLAN 5.7, M6, M7), shared by the shaders' constants (<see cref="WaterRenderer"/>) and the CPU-side
/// fixes for what the game draws after the sea (<see cref="GlareDimming"/>, <see cref="BeamTint"/>). Pure functions,
/// safe on any thread.
/// </summary>
internal static class WaterOptics
{
    /// <summary>The sea colour the shaders use, linear: the mod's fog colour, or the user's override.</summary>
    public static Vector3 SeaColorLinear(WaterSnapshot water, Config config)
    {
        if (!config.OverrideColor)
            return (Vector3)water.FogColor;
        return Linear(config.SeaColor.ToVector3());
    }

    /// <summary>
    /// Absorption per metre (rgb) and grey out-scattering per metre (w), derived from the sea colour: channels the colour
    /// lacks are absorbed faster (red first in a blue sea).
    /// </summary>
    public static Vector4 Absorption(Vector3 sea, Config config)
    {
        float max = Math.Max(Math.Max(sea.X, sea.Y), Math.Max(sea.Z, 1e-3f));
        Vector3 norm = sea / max;
        float clarity = Math.Max(config.Clarity, 0.05f);
        // Per metre at Clarity 1: ~0.30 for a missing channel, 0.04 for the dominant one.
        Vector3 sigma = (new Vector3(0.04f) + (Vector3.One - norm) * 0.26f) / clarity;
        // w: out-scattering per metre, the same for every channel (M6 underwater only). Without it blue stayed clear for
        // ~100 m and the far seabed showed through as a saturated blue band instead of fading into the water colour.
        return new Vector4(sigma, 0.06f / clarity);
    }

    /// <summary>In-scattered albedo (ScatterColor in the shader): the sea colour, kept dark like a real water body, never black.</summary>
    public static Vector3 ScatterColor(Vector3 sea) => Vector3.Max(sea * 0.3f, new Vector3(0.002f));

    /// <summary>The water body seen from inside (UnderwaterColor.rgb in the shader, M6): 3x the scatter colour, or the user's colour.</summary>
    public static Vector3 InsideColor(Vector3 sea, Config config)
    {
        if (config.OverrideUnderwaterColor)
            return Linear(config.UnderwaterColor.ToVector3()) * 0.9f;
        return ScatterColor(sea) * 3f;
    }

    /// <summary>Extinction per metre under water: <c>WaterExtinction()</c> in WaterLights.hlsli.</summary>
    public static Vector3 Extinction(Vector3 sea, Config config)
    {
        Vector4 a = Absorption(sea, config);
        return (new Vector3(a.X, a.Y, a.Z) + new Vector3(a.W)) * MathHelper.Clamp(config.UnderwaterFog, 0.05f, 10f);
    }

    /// <summary>
    /// How far one sees under water (m): beyond, less than 0.01 % of the light is left, and the volume pass covers all with the water's own colour.
    /// 300 m more for what of the way lies in the dry rooms of a ship.
    /// </summary>
    public static double Sight(Vector3 sea, Config config)
    {
        Vector3 e = Extinction(sea, config);
        return 300 + 10 / Math.Max(Math.Min(e.X, Math.Min(e.Y, e.Z)), 1e-6);
    }

    /// <summary>Radius of the mean sea surface (radius + tide) in the direction of a point.</summary>
    public static double SurfaceRadius(WaterSnapshot water, Vector3D at)
    {
        Vector3D rel = at - water.Center;
        double r = rel.Length();
        double tide = r > 0 ? Vector3D.Dot(rel / r, water.TideDirection) * water.TideHeight : 0;
        return water.Radius + tide;
    }

    /// <summary>Length (m) of the segment from a to b that lies inside the sphere (centre, radius).</summary>
    public static double UnderwaterLength(Vector3D center, double radius, Vector3D a, Vector3D b)
    {
        Vector3D d = b - a;
        double len2 = d.LengthSquared();
        if (len2 < 1e-8)
            return 0;
        Vector3D f = a - center;
        double halfB = Vector3D.Dot(f, d);
        double c = f.LengthSquared() - radius * radius;
        double disc = halfB * halfB - len2 * c;
        if (disc <= 0)
            return 0;
        double sq = Math.Sqrt(disc);
        double t0 = Math.Max((-halfB - sq) / len2, 0);
        double t1 = Math.Min((-halfB + sq) / len2, 1);
        return t1 > t0 ? (t1 - t0) * Math.Sqrt(len2) : 0;
    }

    /// <summary>Transmittance exp(-extinction x path).</summary>
    public static Vector3 Transmit(Vector3 extinction, double path) => new Vector3(
        (float)Math.Exp(-extinction.X * path), (float)Math.Exp(-extinction.Y * path), (float)Math.Exp(-extinction.Z * path));

    private static Vector3 Linear(Vector3 c) =>
        new Vector3((float)Math.Pow(c.X, 2.2), (float)Math.Pow(c.Y, 2.2), (float)Math.Pow(c.Z, 2.2));
}
