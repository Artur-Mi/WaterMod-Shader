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

    // A node splits when its nearest point on the plain sphere is closer than RangeFactor * its edge.
    // Neighbours then differ by at most one level. The vertex shader morphs each vertex between
    // (RangeFactor + 1.8) and 1.9 * RangeFactor edges (WaterVS.hlsl): a finer neighbour exists only up
    // to about RangeFactor + 1.6 edges (the far side of a node that split) and a coarser one only from
    // 2 * RangeFactor, so a patch is unmorphed wherever it meets a finer patch and fully morphed wherever
    // it meets a coarser one. Needs RangeFactor >= 2.5 for a morph window (M7 fix; checked offline).
    /// <summary>Set from <see cref="Config.MeshDetail"/> each frame (render thread).</summary>
    public static double RangeFactor = 4.0;
    private const double MinEdge = 8.0;        // metres; finest patch spacing = MinEdge / GridCells
    // Cube coordinates stay exact in float down to steps of 2^-24 (depth 20 with 16 cells); MinEdge stops
    // the split long before that on any planet.
    private const int MaxDepth = 20;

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
    private double waveAmplitude;  // |WaveHeight * weather| and what a ship's waves add, metres: for culling only
    private double waveTimer;
    private double waveScale;
    private Vector3D cameraDirFromCenter;
    private double cameraDistance;
    private double horizonAngle;  // where the sea ends for this camera, seen from the planet centre; pi or more = nowhere
    private readonly Vector4D[] planes = new Vector4D[4];
    // The frame's anchor, the same for every patch (M7 fix): the camera's direction rounded to float, the
    // camera-relative point on the sphere there (double, then float), and the noise lattice split there.
    private Vector3 anchorDirF;
    private Vector3 anchorOrigin;
    private Vector3I anchorCell;
    private Vector3 anchorOffset;

    public void Select(Vector3D centerRelToCamera, double waterRadius, Vector3D tideDirection, double tideAmplitude,
        double swellAmplitude, double timer, double scale, ref Matrix viewProjAt0, double extraHeight = 0, double sight = 1e9)
    {
        waveAmplitude = Math.Abs(swellAmplitude) + extraHeight;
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
        horizonAngle = cameraDistance > lowRadius ? Math.Acos(lowRadius / cameraDistance) : 0;
        // Among the waves or under them there is no horizon: the underside goes on as far as one sees through water (sight, m). The horizon over the
        // lowest sea was taken there too, and a hand over that sea it is 20 m off: the underside ended in a straight edge.
        if (cameraDistance < radius + Math.Abs(tideHeight) + waveAmplitude + 1.0)
            horizonAngle = Math.Max(horizonAngle, sight / radius);

        // Every patch places its vertices as anchorOrigin + (dir - anchorDirF) * R and takes the swell from the
        // lattice split at anchorDirF. Each patch used to have its own anchor at its centre: two patches then did
        // different float sums for a shared edge vertex and put it a fraction of a mm apart in ~60 % of cases,
        // and the rasterizer now and then left a one-pixel hole there (rare flickering dots). With one anchor the
        // sums are the same and so are the bits. Precision is as before: the offsets are small near the camera,
        // where it matters, and the error grows with distance like the old origin's rounding did.
        anchorDirF = (Vector3)cameraDirFromCenter;
        Vector3D anchorDir = anchorDirF;
        anchorOrigin = (Vector3)(centerRel + anchorDir * radius);
        WaveNoiseMirror.Split(anchorDir, radius, waveTimer, waveScale, out anchorCell, out anchorOffset);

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
        double chord = Math.Max(Math.Max((c00 - mid).Length(), (c10 - mid).Length()),
                                Math.Max((c01 - mid).Length(), (c11 - mid).Length()));
        double slack = Math.Abs(tideHeight) + waveAmplitude + 1.0;
        double bound = radius * chord + slack;

        // Horizon: the node is hidden if even its nearest edge is past the horizon. The node's angular
        // radius is the arc of its farthest corner, not the chord: a root face's chord (0.82) is well short
        // of its arc (0.96 rad), which culled the whole sea with the camera near a cube corner (M7 fix).
        if (horizonAngle < Math.PI)
        {
            double angular = Math.Min(Math.PI, 2.0 * Math.Asin(Math.Min(1.0, chord * 0.5)) + slack / radius);
            double nodeAngle = Math.Acos(MathHelper.Clamp(Vector3D.Dot(mid, cameraDirFromCenter), -1.0, 1.0));
            if (nodeAngle - angular > horizonAngle)
                return;
        }

        Vector3D centerPoint = centerRel + mid * Height(mid);
        if (!InFrustum(centerPoint, bound))
            return;

        // Split by the distance to the plain sphere (no tide, no swell), the same distance the vertex
        // shader morphs by. The swell and tide slack in the split pushed finer patches further out than
        // the morph window allowed for (M7 fix).
        double nearest = Math.Max(0.0, (centerRel + mid * radius).Length() - radius * chord);
        if (depth < MaxDepth && edge * 0.5 >= MinEdge && nearest < RangeFactor * edge)
        {
            double h = size * 0.5;
            Visit(n, u, v, u0, v0, h, depth + 1);
            Visit(n, u, v, u0 + h, v0, h, depth + 1);
            Visit(n, u, v, u0, v0 + h, h, depth + 1);
            Visit(n, u, v, u0 + h, v0 + h, h, depth + 1);
            return;
        }

        // Selected. The shader morphs towards the parent's grid per vertex (see RangeFactor) and places
        // every vertex from the frame's anchor (see Select), written into each instance.
        int k = Count * Stride;
        // Face axes (exact unit axes), the corner's cube coordinates and the grid step, all exact in float:
        // the shader builds every vertex's cube coordinates as u0 + i * step, so patches put a shared edge
        // vertex on bit-identical coordinates (M7 fix).
        Instances[k + 0] = new Vector4((Vector3)n, (float)u0);
        Instances[k + 1] = new Vector4((Vector3)u, (float)v0);
        Instances[k + 2] = new Vector4((Vector3)v, (float)(size / GridCells));
        Instances[k + 3] = new Vector4(anchorOrigin, 0f);
        Instances[k + 4] = new Vector4(anchorDirF, 0f);
        Instances[k + 5] = new Vector4(IntBits(anchorCell.X), IntBits(anchorCell.Y), IntBits(anchorCell.Z), 0f);
        Instances[k + 6] = new Vector4(anchorOffset, 0f);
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
