using System;
using System.Linq;
using System.Reflection;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using Sandbox.ModAPI;
using VRageMath;

namespace ClientPlugin.DebugView;

/// <summary>
/// Parity probe (PLAN 6, M2). Game thread, every few seconds while Config.ParityProbe is on.
/// Compares the float mirror of the shader's wave function (WaveNoiseMirror, same lattice split
/// as the GPU) against ground truth, at 8x8 points around the point under the camera:
///  - "noise":  the mod's own FastNoiseLite.GetNoise(Vector3D) (double), called by reflection,
///              at the current WaveTimer and at WaveTimer + 1e6;
///  - "gradient": the mirror's analytic gradient against central differences of the mod's noise;
///  - "live":   the mod API's GetClosestSurfacePoint (includes the weather at each point).
/// Errors are in metres of surface height (gradient: slope).
/// </summary>
public static class WaveParityProbe
{
    private const int Side = 8;               // 8x8 = 64 points
    private const double NearSpacing = 12.0;  // m, covers about one finest patch row
    private const double WideSpacing = 300.0; // m, like a coarse patch seen from the camera
    private const double HugeTimerOffset = 1e6;
    private const int IntervalTicks = 300;

    private static int ticks;
    private static bool failed;
    private static MethodInfo modGetNoise;
    private static Assembly modGetNoiseAssembly;

    public static void Update()
    {
        if (failed || !Config.Current.ParityProbe)
            return;
        if (++ticks % IntervalTicks != 1)
            return;

        try
        {
            Run();
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "Parity probe failed; probe off for this session");
        }
    }

    private static Func<Vector3D, double> ModNoise()
    {
        var asm = WaterModBridge.ModAssembly;
        if (asm == null)
            return null;
        if (modGetNoiseAssembly != asm)
        {
            modGetNoiseAssembly = asm;
            Type t;
            try { t = asm.GetTypes().FirstOrDefault(x => x.Name == "FastNoiseLite"); }
            catch (ReflectionTypeLoadException e) { t = e.Types.FirstOrDefault(x => x != null && x.Name == "FastNoiseLite"); }
            modGetNoise = t?.GetMethod("GetNoise", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(Vector3D) }, null);
            if (modGetNoise == null)
                Log.Warn("Parity probe: the mod's FastNoiseLite.GetNoise(Vector3D) was not found; noise checks skipped");
        }
        if (modGetNoise == null)
            return null;
        var del = (Func<Vector3D, double>)Delegate.CreateDelegate(typeof(Func<Vector3D, double>), modGetNoise);
        return del;
    }

    private static void Run()
    {
        var camera = MyAPIGateway.Session?.Camera;
        if (camera == null)
            return;
        Vector3D cam = camera.Position;
        var modNoise = ModNoise();

        foreach (var w in WaterModBridge.Current.Waters)
        {
            if (!w.HasWaveTimer)
            {
                Log.Info($"Parity probe planet {w.PlanetId}: WaveTimer unknown, skipped");
                continue;
            }

            Vector3D up = cam - w.Center;
            double dist = up.Normalize();
            if (dist < 1)
                continue;
            Vector3D t1 = Vector3D.CalculatePerpendicularVector(up);
            Vector3D t2 = Vector3D.Cross(up, t1);

            string line = $"Parity probe planet {w.PlanetId} (R {w.Radius:F3} m, timer {w.WaveTimer:F2}, wave {w.WaveHeight}x{w.WaveHeightMultiplier:F2}/{w.WaveScale}, camera {dist - w.Radius:F0} m above):";
            if (modNoise != null)
            {
                line += Fmt(" noise near", NoiseError(w, modNoise, up, t1, t2, NearSpacing, 0.0, out double gNear));
                line += Fmt(" noise wide", NoiseError(w, modNoise, up, t1, t2, WideSpacing, 0.0, out _));
                line += Fmt(" noise near +1e6", NoiseError(w, modNoise, up, t1, t2, NearSpacing, HugeTimerOffset, out double gHuge));
                line += $" | gradient slope err {gNear:E2} (+1e6: {gHuge:E2})";
            }
            line += LiveError(w, up, t1, t2);
            Log.Info(line);
        }
    }

    private static string Fmt(string label, double metres) => $" |{label} max {metres * 1000.0:F3} mm";

    private static Vector3D SampleDir(WaterSnapshot w, Vector3D up, Vector3D t1, Vector3D t2, int i, int j, double spacing)
    {
        double a = (i - (Side - 1) * 0.5) * spacing;
        double b = (j - (Side - 1) * 0.5) * spacing;
        return Vector3D.Normalize(up * w.Radius + t1 * a + t2 * b);
    }

    /// <summary>Max height error (m) of the mirror vs the mod's double noise; also the max slope error of the gradient.</summary>
    private static double NoiseError(WaterSnapshot w, Func<Vector3D, double> modNoise, Vector3D up, Vector3D t1, Vector3D t2,
        double spacing, double timerOffset, out double maxSlopeError)
    {
        double timer = w.WaveTimer + timerOffset;
        double amplitude = w.WaveHeight * w.WaveHeightMultiplier;
        double perMetre = w.WaveScale * WaveNoiseMirror.Frequency;

        // The patch centre is the point under the camera, as for the shader's nearest patch.
        WaveNoiseMirror.Split(up, w.Radius, timer, w.WaveScale, out Vector3I cell, out Vector3 cellOffset);
        Vector3 nodeDir = (Vector3)up;
        float noisePerDir = (float)(w.Radius * perMetre);

        double maxErr = 0;
        maxSlopeError = 0;
        for (int i = 0; i < Side; i++)
        for (int j = 0; j < Side; j++)
        {
            Vector3D dir = SampleDir(w, up, t1, t2, i, j, spacing);
            Vector3 noiseOffset = cellOffset + ((Vector3)dir - nodeDir) * noisePerDir;
            Vector4 mirror = WaveNoiseMirror.NoiseGrad(cell, noiseOffset);

            // Ground truth where the GPU places this vertex: the patch centre plus the same float
            // direction offset the vertex shader uses for both its position and its noise point.
            Vector3D placed = up + (Vector3D)((Vector3)dir - nodeDir);
            Vector3D modPoint = (placed * w.Radius + timer) * w.WaveScale;   // the mod's GetNoise argument
            double truth = modNoise(modPoint);
            maxErr = Math.Max(maxErr, Math.Abs(mirror.W - truth) * Math.Abs(amplitude));

            // Gradient d noise / d p against central differences (step 1e-3 noise units).
            const double h = 1e-3;
            double scaleArg = 1.0 / WaveNoiseMirror.Frequency; // p -> mod argument
            for (int axis = 0; axis < 3; axis++)
            {
                Vector3D e = axis == 0 ? Vector3D.UnitX : axis == 1 ? Vector3D.UnitY : Vector3D.UnitZ;
                double fd = (modNoise(modPoint + e * (h * scaleArg)) - modNoise(modPoint - e * (h * scaleArg))) / (2 * h);
                float g = axis == 0 ? mirror.X : axis == 1 ? mirror.Y : mirror.Z;
                // As a surface slope: d height / d metre.
                maxSlopeError = Math.Max(maxSlopeError, Math.Abs(g - fd) * perMetre * Math.Abs(amplitude));
            }
        }
        return maxErr;
    }

    /// <summary>The mirror's full height (as the shader computes it) vs the mod API's surface point.</summary>
    private static string LiveError(WaterSnapshot w, Vector3D up, Vector3D t1, Vector3D t2)
    {
        var getPoint = WaterModBridge.GetClosestSurfacePoint;
        var planet = WaterModBridge.FindPlanet(w.PlanetId);
        if (getPoint == null || planet == null)
            return " | live: n/a";

        float amplitude = w.WaveHeight * w.WaveHeightMultiplier;
        double perMetre = w.WaveScale * WaveNoiseMirror.Frequency;
        WaveNoiseMirror.Split(up, w.Radius, w.WaveTimer, w.WaveScale, out Vector3I cell, out Vector3 cellOffset);
        Vector3 nodeDir = (Vector3)up;
        float noisePerDir = (float)(w.Radius * perMetre);

        double maxErr = 0;
        for (int i = 0; i < Side; i++)
        for (int j = 0; j < Side; j++)
        {
            Vector3D dir = SampleDir(w, up, t1, t2, i, j, NearSpacing);
            float mirror = WaveNoiseMirror.ShaderHeight((Vector3)dir, nodeDir, cell, cellOffset, noisePerDir, amplitude,
                (Vector3)w.TideDirection, w.TideHeight);
            Vector3D surface = getPoint(w.Center + dir * w.Radius, planet);
            double truth = (surface - w.Center).Length() - w.Radius;
            maxErr = Math.Max(maxErr, Math.Abs(mirror - truth));
        }
        return Fmt(" live API", maxErr);
    }
}
