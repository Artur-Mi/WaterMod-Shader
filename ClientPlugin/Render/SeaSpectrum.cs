using System;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>
/// The small waves of the open sea as a spectrum: which waves there are, how steep, and which way they run. Three square
/// tiles that repeat, each with its own band of wavelengths, so that together they go from 35 m to 10 cm. SeaWavesCS.hlsl
/// turns them into slopes every frame. Pure arithmetic, also compiled into tools/fluidbox.
/// </summary>
public static class SeaSpectrum
{
    public const int N = 256;                   // SEA_N (SeaWavesCS.hlsl)
    public const int Tiles = 3;                 // SEA_TILES

    /// <summary>Metres one tile covers. No whole multiples of each other, so that they never repeat together.</summary>
    public static readonly double[] Size = { 211, 37.3, 6.1 };
    /// <summary>The wavelengths (m) between which the tiles share the waves.</summary>
    private static readonly double[] Edge = { 35, 3.5, 0.6, 0.1 };
    /// <summary>Each tile lies turned against the others (radians), or their rows would line up.</summary>
    public static readonly double[] Turn = { 0, 0.71, 1.93 };
    /// <summary>The part of a tile's waves that run any way at all: short waves care less for the wind.</summary>
    private static readonly double[] AnyWay = { 0.12, 0.25, 0.45 };

    /// <summary>The variance of the slope of each tile's waves at sea state 1 (both directions together).</summary>
    public static readonly float[] Variance = { 0.013f, 0.011f, 0.009f };
    /// <summary>That of the waves too short to be drawn.</summary>
    public const float Unresolved = 0.004f;

    /// <summary>All waves come round after this many seconds, so the clock can start over and floats stay exact.</summary>
    public const double Period = 512;

    /// <summary>
    /// Per wave: its height as a complex number (x, y) and how many times it swings in <see cref="Period"/> (z). Wave numbers
    /// in the order of the transform: 0..127, then -128..-1.
    /// </summary>
    public static Vector4[] Build(int seed = 20)
    {
        var all = new Vector4[Tiles * N * N];
        var random = new Random(seed);
        double Normal() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        for (int c = 0; c < Tiles; c++)
        {
            double step = 2 * Math.PI / Size[c], low = 2 * Math.PI / Edge[c], high = 2 * Math.PI / Edge[c + 1], slope = 0;
            for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                double kx = (i < N / 2 ? i : i - N) * step, kz = (j < N / 2 ? j : j - N) * step, k = Math.Sqrt(kx * kx + kz * kz);
                double a = Normal(), b = Normal();          // always drawn: a changed band must not change the other waves
                if (k < low || k >= high)
                    continue;
                // Every octave of wavelengths is as steep as the next (the short waves of a sea that the wind keeps breaking),
                // most of them running with the wind (the tile's +x, turned).
                double along = (kx * Math.Cos(Turn[c]) + kz * Math.Sin(Turn[c])) / k;
                double way = AnyWay[c] / (2 * Math.PI) + (1 - AnyWay[c]) * (along > 0 ? 2 / Math.PI * along * along : 0);
                double height = Math.Sqrt(way / (k * k * k * k));
                double omega = Math.Sqrt(9.81 * k + 7.4e-5 * k * k * k);
                all[(c * N + j) * N + i] = new Vector4((float)(a * height), (float)(b * height), (float)Math.Round(omega * Period / (2 * Math.PI)), 0);
                slope += 2 * k * k * (a * a + b * b) * height * height;
            }
            float scale = (float)Math.Sqrt(Variance[c] / slope);
            for (int i = c * N * N; i < (c + 1) * N * N; i++)
            {
                all[i].X *= scale;
                all[i].Y *= scale;
            }
        }
        return all;
    }
}

/// <summary>
/// Where the tiles lie on a planet. Their two axes are carried along with the camera without turning, and how far it went is
/// added up in double, so the waves stay put in the world and stay sharp however large the planet is.
/// </summary>
public sealed class SeaPlacement
{
    private Vector3D last, u;
    private readonly double[] atU = new double[SeaSpectrum.Tiles], atV = new double[SeaSpectrum.Tiles];
    private bool have;

    /// <summary>Per tile: metres from the camera (world axes) to tiles along its two axes, dot(xyz, p) + w.</summary>
    public readonly Vector4[] Rows = new Vector4[2 * SeaSpectrum.Tiles];

    public void Forget() => have = false;

    /// <param name="camera">from the planet's centre</param>
    public void Move(Vector3D camera)
    {
        double r = camera.Length();
        if (r < 1)
            return;
        Vector3D up = camera / r;
        Vector3D way = camera - last;
        if (!have || way.LengthSquared() > 1e8)
        {
            u = Vector3D.CalculatePerpendicularVector(up);
            way = Vector3D.Zero;
            have = true;
        }
        u = Vector3D.Normalize(u - up * Vector3D.Dot(u, up));
        Vector3D v = Vector3D.Cross(up, u);
        last = camera;
        for (int c = 0; c < SeaSpectrum.Tiles; c++)
        {
            double cos = Math.Cos(SeaSpectrum.Turn[c]), sin = Math.Sin(SeaSpectrum.Turn[c]), size = SeaSpectrum.Size[c];
            // The tile's own axes, turned so that its wind blows along u
            Vector3D a = (u * cos - v * sin) / size, b = (u * sin + v * cos) / size;
            atU[c] += Vector3D.Dot(way, a);
            atV[c] += Vector3D.Dot(way, b);
            atU[c] -= Math.Floor(atU[c]);
            atV[c] -= Math.Floor(atV[c]);
            Rows[2 * c] = new Vector4((Vector3)a, (float)atU[c]);
            Rows[2 * c + 1] = new Vector4((Vector3)b, (float)atV[c]);
        }
    }
}
