using System;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>
/// CDLOD node selection on a cube-sphere (PLAN 5.3), run on the render thread each frame.
/// Six root faces span cube coordinates [-1, 1]; a node splits while the camera is closer
/// than <see cref="RangeFactor"/> times its edge length. Selected nodes are written as
/// instance data for one shared grid patch. All positions are camera-relative, computed in
/// double; the GPU only adds small offsets from each node's centre.
/// </summary>
public sealed class OceanQuadtree
{
    public const int GridCells = 16;           // quads per patch side
    public const int Stride = 7;               // float4 per instance, INSTANCE_STRIDE in WaterCommon.hlsli
    public const int MaxInstances = 4096;

    // A node splits when its nearest point is closer than RangeFactor * its edge. With 4,
    // neighbours differ by at most one level and the morph zones stay crack-free (see the
    // morph bounds in Select).
    /// <summary>Set from <see cref="Config.MeshDetail"/> each frame (render thread).</summary>
    public static double RangeFactor = 4.0;
    private const double MinEdge = 8.0;        // metres; finest patch spacing = MinEdge / GridCells
    private const int MaxDepth = 24;
    // Morph must be complete wherever a neighbour is one level coarser (from 1.0 x the parent
    // range). With the swell, a partly morphed edge vertex leaves a visible crack, so keep a
    // wide margin for edge-length differences between neighbours on the cube-sphere.
    private const double MorphStart = 0.5;
    private const double MorphEnd = 0.8;

    private static readonly Vector3D[] FaceNormal =
    {
        Vector3D.Right, Vector3D.Left, Vector3D.Up, Vector3D.Down, Vector3D.Backward, Vector3D.Forward
    };

    public readonly Vector4[] Instances = new Vector4[MaxInstances * Stride];
    public int Count;

    // Per-call inputs
    private Vector3D centerRel;   // planet centre relative to the camera
    private double radius;
    private Vector3D tideDir;
    private double tideHeight;
    private double waveAmplitude;  // |WaveHeight * weather|, metres
    private double waveTimer;
    private double waveScale;
    private Vector3D cameraDirFromCenter;
    private double cameraDistance;
    private double horizonCos;    // cosine of the horizon angle seen from the planet centre; -2 = no culling
    private readonly Vector4D[] planes = new Vector4D[4];

    public void Select(Vector3D centerRelToCamera, double waterRadius, Vector3D tideDirection, double tideAmplitude,
        double swellAmplitude, double timer, double scale, ref Matrix viewProjAt0)
    {
        waveAmplitude = Math.Abs(swellAmplitude);
        waveTimer = timer;
        waveScale = scale;
        Count = 0;
        centerRel = centerRelToCamera;
        radius = waterRadius;
        tideDir = tideDirection;
        tideHeight = tideAmplitude;

        Vector3D camFromCenter = -centerRel;
        cameraDistance = camFromCenter.Length();
        cameraDirFromCenter = cameraDistance > 0 ? camFromCenter / cameraDistance : Vector3D.Up;
        double lowRadius = radius - Math.Abs(tideHeight) - waveAmplitude - 1.0;
        horizonCos = cameraDistance > lowRadius ? lowRadius / cameraDistance : -2.0;

        ExtractSidePlanes(ref viewProjAt0);

        for (int f = 0; f < 6; f++)
        {
            Vector3D n = FaceNormal[f];
            Vector3D u = Math.Abs(n.Y) > 0.5 ? Vector3D.Right : Vector3D.Up;
            Vector3D v = Vector3D.Cross(n, u);
            u = Vector3D.Cross(v, n);
            Visit(n, u, v, -1, -1, 2, 0);
        }
    }

    public bool Full => Count >= MaxInstances;

    private double Height(Vector3D dir) => radius + Vector3D.Dot(dir, tideDir) * tideHeight;

    private void Visit(Vector3D n, Vector3D u, Vector3D v, double u0, double v0, double size, int depth)
    {
        if (Full)
            return;

        Vector3D corner = n + u0 * u + v0 * v;
        Vector3D eu = u * size, ev = v * size;
        Vector3D c00 = Vector3D.Normalize(corner);
        Vector3D c10 = Vector3D.Normalize(corner + eu);
        Vector3D c01 = Vector3D.Normalize(corner + ev);
        Vector3D c11 = Vector3D.Normalize(corner + eu + ev);
        Vector3D mid = Vector3D.Normalize(corner + 0.5 * (eu + ev));

        double edge = radius * Math.Max((c10 - c00).Length(), (c01 - c00).Length());
        double bound = radius * Math.Max(Math.Max((c00 - mid).Length(), (c10 - mid).Length()),
                                         Math.Max((c01 - mid).Length(), (c11 - mid).Length()))
                       + Math.Abs(tideHeight) + waveAmplitude + 1.0;

        // Horizon: the node is hidden if even its nearest edge is past the horizon.
        if (horizonCos > -1.5)
        {
            double angular = Math.Min(Math.PI, bound / radius);
            double horizonAngle = Math.Acos(Math.Min(1.0, horizonCos));
            double nodeAngle = Math.Acos(MathHelper.Clamp(Vector3D.Dot(mid, cameraDirFromCenter), -1.0, 1.0));
            if (nodeAngle - angular > horizonAngle)
                return;
        }

        Vector3D centerPoint = centerRel + mid * Height(mid);
        if (!InFrustum(centerPoint, bound))
            return;

        double nearest = Math.Max(0.0, centerPoint.Length() - bound);
        if (depth < MaxDepth && edge * 0.5 >= MinEdge && nearest < RangeFactor * edge)
        {
            double h = size * 0.5;
            Visit(n, u, v, u0, v0, h, depth + 1);
            Visit(n, u, v, u0 + h, v0, h, depth + 1);
            Visit(n, u, v, u0, v0 + h, h, depth + 1);
            Visit(n, u, v, u0 + h, v0 + h, h, depth + 1);
            return;
        }

        // Selected: morph towards the parent's grid as the distance approaches the
        // parent's split range (RangeFactor * 2 * edge), fully morphed before it.
        double parentRange = RangeFactor * 2.0 * edge;
        // The shader adds (dir - nodeDir) * R with nodeDir as a float. Anchor the patch at that
        // same rounded direction, computed in double, so neighbouring patches land shared edge
        // vertices on the same point (a rounding of nodeDir alone is ~3e-8 * R = mm-wide cracks).
        Vector3 midF = (Vector3)mid;
        Vector3D anchorDir = midF;

        // The lattice split of the mod's noise point at the patch centre, in double (PLAN 5.4).
        WaveNoiseMirror.Split(anchorDir, radius, waveTimer, waveScale, out Vector3I cell, out Vector3 cellOffset);

        int k = Count * Stride;
        Instances[k + 0] = new Vector4((Vector3)corner, (float)(parentRange * MorphStart));
        Instances[k + 1] = new Vector4((Vector3)eu, (float)(parentRange * MorphEnd));
        Instances[k + 2] = new Vector4((Vector3)ev, 0f);
        Instances[k + 3] = new Vector4((Vector3)(centerRel + anchorDir * radius), 0f);
        Instances[k + 4] = new Vector4(midF, 0f);
        Instances[k + 5] = new Vector4(IntBits(cell.X), IntBits(cell.Y), IntBits(cell.Z), 0f);
        Instances[k + 6] = new Vector4(cellOffset, 0f);
        Count++;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
    private struct IntFloat
    {
        [System.Runtime.InteropServices.FieldOffset(0)] public int I;
        [System.Runtime.InteropServices.FieldOffset(0)] public float F;
    }

    /// <summary>An int's bits in a float slot; the shader reads them back with asint.</summary>
    private static float IntBits(int i) => new IntFloat { I = i }.F;

    private bool InFrustum(Vector3D p, double r)
    {
        for (int i = 0; i < 4; i++)
        {
            var pl = planes[i];
            if (pl.X * p.X + pl.Y * p.Y + pl.Z * p.Z + pl.W < -r)
                return false;
        }
        return true;
    }

    // Left, right, bottom, top planes of a row-vector view-projection (clip = v * M), normalised.
    // Near and far are skipped: the game's projection is reversed-Z with a far plane at infinity.
    private void ExtractSidePlanes(ref Matrix m)
    {
        planes[0] = new Vector4D(m.M14 + m.M11, m.M24 + m.M21, m.M34 + m.M31, m.M44 + m.M41);
        planes[1] = new Vector4D(m.M14 - m.M11, m.M24 - m.M21, m.M34 - m.M31, m.M44 - m.M41);
        planes[2] = new Vector4D(m.M14 + m.M12, m.M24 + m.M22, m.M34 + m.M32, m.M44 + m.M42);
        planes[3] = new Vector4D(m.M14 - m.M12, m.M24 - m.M22, m.M34 - m.M32, m.M44 - m.M42);
        for (int i = 0; i < 4; i++)
        {
            var p = planes[i];
            double len = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
            if (len > 0)
                planes[i] = p / len;
        }
    }
}
