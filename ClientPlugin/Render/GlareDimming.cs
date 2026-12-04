using System;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>
/// M7 fix: the game's light glare (<c>MyFlareRenderer</c>) is added as AdditiveTop billboards right after the
/// underwater volume pass and drawn on top of everything, so the water never dimmed or tinted it: a lamp 100 m away
/// under water still showed a full white star. Each frame the renderer records the sea the camera is closest to, and
/// the prefix on <c>MyFlareRenderer.Draw</c> scales every glare by the water transmittance along the straight line
/// from the camera to the light, with the extinction the volume pass and the local-light glow use. The sea is taken as
/// a sphere at the mean surface (radius + tide at the camera); the swell is ignored.
/// Render thread only: <see cref="Set"/> runs in the prefix on <c>MyAtmosphereRenderer.RenderGBuffer</c>, the glare
/// is built a few calls later in the same transparent-stage job.
/// </summary>
public static class GlareDimming
{
    private static bool active;
    private static bool failed;
    private static Vector3D center;
    private static double radius;
    private static Vector3 extinction;
    private static Vector3D camera;

    public static void Clear() => active = false;

    public static void Set(Vector3D seaCenter, double seaRadius, Vector3 extinctionPerMetre, Vector3D cameraPos)
    {
        center = seaCenter;
        radius = seaRadius;
        extinction = extinctionPerMetre;
        camera = cameraPos;
        active = !failed;
    }

    /// <summary>
    /// Tints and dims one light's glare by the water between the camera and the light. Returns false when the glare is
    /// lost in the water and should not be drawn at all.
    /// </summary>
    public static bool Apply(Vector3D lightPos, ref Vector4 colorFactor, ref float intensityMultiplier)
    {
        if (!active)
            return true;
        try
        {
            double path = UnderwaterLength(camera, lightPos);
            if (path <= 0)
                return true;
            var t = new Vector3((float)Math.Exp(-extinction.X * path), (float)Math.Exp(-extinction.Y * path), (float)Math.Exp(-extinction.Z * path));
            float s = Math.Max(t.X, Math.Max(t.Y, t.Z));
            if (s < 1e-3f)
                return false;
            // The brightness goes into the intensity, so the game's own cut-offs and the billboard alpha follow it.
            intensityMultiplier *= s;
            t /= s;
            // The game draws each sub-glare with Lerp(colorFactor, Gray(colorFactor), 0.5). Solve for the factor that
            // comes out as the original glare colour tinted by the water: with Gray's weights summing to 1,
            // Lerp(c', Gray(c'), 0.5) = target for c' = 2 target - Gray(target).
            var c = new Vector3(colorFactor.X, colorFactor.Y, colorFactor.Z);
            Vector3 target = (c + new Vector3(Gray(c))) * 0.5f * t;
            Vector3 factor = Vector3.Max(target * 2f - new Vector3(Gray(target)), Vector3.Zero);
            colorFactor = new Vector4(factor, colorFactor.W);
            return true;
        }
        catch (Exception e)
        {
            failed = true;
            active = false;
            Log.Error(e, "Glare dimming under water failed; light glare is drawn as the game draws it for this session");
            return true;
        }
    }

    /// <summary>Length (m) of the segment from a to b that lies inside the sea sphere.</summary>
    private static double UnderwaterLength(Vector3D a, Vector3D b)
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

    /// <summary>VRageMath's ToGray weights (Rec. 709 luminance), which sum to 1.</summary>
    private static float Gray(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;
}
