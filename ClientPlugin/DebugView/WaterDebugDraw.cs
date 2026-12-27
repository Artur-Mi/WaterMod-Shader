using System;
using ClientPlugin.Bridge;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.DebugView;

/// <summary>
/// Game-thread debug drawing with transparent line/point billboards (the same calls mods use).
/// Cyan: the water sphere at its radius near the camera. Red: the mod's GetClosestSurfacePoint.
/// With the debug view HullWater: white, the outline of the simulated hull, layer by layer (M8 step 3).
/// </summary>
public static class WaterDebugDraw
{
    private static readonly MyStringId Material = MyStringId.GetOrCompute("Square");
    private static readonly Vector4 SphereColor = new Vector4(0f, 0.8f, 1f, 1f);
    private static readonly Vector4 MarkerColor = new Vector4(1f, 0.1f, 0.1f, 1f);
    private static readonly Vector4 LinkColor = new Vector4(1f, 1f, 0f, 1f);

    private const double GridHalfSize = 200;  // m, sphere grid around the camera
    private const double GridStep = 20;       // m between grid lines
    private const int ArcSegments = 40;
    private const int MarkerHalf = 3;         // 7x7 markers
    private const double MarkerStep = 15;     // m

    private static bool failed;

    public static void Draw()
    {
        if (failed)
            return;

        try
        {
            if (Config.Current.DebugView == WaterDebugView.HullWater)
                DrawHull(HullShape.Current);
            if (!Config.Current.DebugDraw)
                return;
            var camera = MyAPIGateway.Session?.Camera;
            if (camera == null)
                return;
            Vector3D cam = camera.Position;

            foreach (var w in WaterModBridge.Current.Waters)
            {
                Vector3D up = cam - w.Center;
                double dist = up.Normalize();
                if (dist < 1 || Math.Abs(dist - w.Radius) > 5000)
                    continue; // only near the sea

                Vector3D t1 = Vector3D.CalculatePerpendicularVector(up);
                Vector3D t2 = Vector3D.Cross(up, t1);
                Vector3D origin = w.Center + up * w.Radius;
                float thickness = (float)MathHelper.Clamp(Math.Abs(dist - w.Radius) * 0.002, 0.05, 2.0);

                for (double o = -GridHalfSize; o <= GridHalfSize + 0.01; o += GridStep)
                {
                    DrawArc(w, origin, t1, t2, o, thickness);
                    DrawArc(w, origin, t2, t1, o, thickness);
                }

                DrawMarkers(w, origin, t1, t2, thickness);
            }
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "Debug draw failed; debug draw off for this session");
        }
    }

    private static readonly Vector4 HullColor = new Vector4(1f, 1f, 1f, 1f);

    private static void DrawHull(HullState hull)
    {
        if (hull == null)
            return;
        var lines = hull.Field.Lines;
        MatrixD world = hull.World;
        for (int i = 0; i + 1 < lines.Length; i += 2)
            Line(Vector3D.Transform(lines[i], world), Vector3D.Transform(lines[i + 1], world), HullColor, 0.03f);
    }

    // A line on the sphere: offset 'o' along 'across', spanning the grid along 'along'.
    private static void DrawArc(WaterSnapshot w, Vector3D origin, Vector3D along, Vector3D across, double o, float thickness)
    {
        Vector3D prev = OnSphere(w, origin + across * o - along * GridHalfSize);
        for (int i = 1; i <= ArcSegments; i++)
        {
            double a = -GridHalfSize + 2 * GridHalfSize * i / ArcSegments;
            Vector3D next = OnSphere(w, origin + across * o + along * a);
            Line(prev, next, SphereColor, thickness);
            prev = next;
        }
    }

    private static void DrawMarkers(WaterSnapshot w, Vector3D origin, Vector3D t1, Vector3D t2, float thickness)
    {
        var getPoint = WaterModBridge.GetClosestSurfacePoint;
        if (getPoint == null)
            return;
        var planet = WaterModBridge.FindPlanet(w.PlanetId);
        if (planet == null)
            return;

        for (int i = -MarkerHalf; i <= MarkerHalf; i++)
        for (int j = -MarkerHalf; j <= MarkerHalf; j++)
        {
            Vector3D sphere = OnSphere(w, origin + t1 * (i * MarkerStep) + t2 * (j * MarkerStep));
            Vector3D surface = getPoint(sphere, planet);
            MyTransparentGeometry.AddPointBillboard(Material, MarkerColor, surface, thickness * 4f, 0f);
            Line(sphere, surface, LinkColor, thickness * 0.5f);
        }
    }

    private static Vector3D OnSphere(WaterSnapshot w, Vector3D p)
    {
        return w.Center + Vector3D.Normalize(p - w.Center) * w.Radius;
    }

    private static void Line(Vector3D a, Vector3D b, Vector4 color, float thickness)
    {
        Vector3D d = b - a;
        double len = d.Length();
        if (len < 1e-4)
            return;
        MyTransparentGeometry.AddLineBillboard(Material, color, a, (Vector3)(d / len), (float)len, thickness);
    }
}
