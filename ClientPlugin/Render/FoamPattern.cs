using System;
using System.Threading.Tasks;

namespace ClientPlugin.Render;

/// <summary>
/// The pattern of foam (HullFoam.hlsli) as a texture that repeats every <see cref="Tile"/> metres: its cells and threads, its heaps and hollows, and the
/// ripples of churned water. Worked out for each pixel it was two thirds of what a ship's foam costs. The noises are the same ones, all of a scale that
/// goes into the tile a whole number of times. How much foam there is comes from the foam map, so nothing is seen to repeat.
///
/// Only arithmetic: tools/fluidbox makes its own from it.
/// </summary>
public static class FoamPattern
{
    public const float Tile = 20;               // m: FOAM_TILE in HullFoam.hlsli
    public const int Size = 1024, Levels = 11, Slices = 2;

    /// <summary>
    /// Two slices with all their levels, slice by slice, 4 bytes a texel, 127 = 1.
    /// The first: threads (lace), fine noise, heaps (all three from 0 to 1, as -1 to 1), grain. The second: the slope of the heaps, that of the ripples.
    /// Takes a tenth of a second of all cores: not on the render thread.
    /// </summary>
    public static sbyte[][] Build()
    {
        Noise warp = new Noise(0.9f, 1), fine = new Noise(9, 2), heap0 = new Noise(0.9f, 3), heap1 = new Noise(2.7f, 4), heap2 = new Noise(7.1f, 5),
            grain = new Noise(13, 6), ripple = new Noise(Ripples, 7);
        Cells big = new Cells(1.5f, 8), small = new Cells(4.3f, 10);
        float[] look = new float[4 * Size * Size], slope = new float[4 * Size * Size];
        Parallel.For(0, Size, y =>
        {
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) * (Tile / Size), v = (y + 0.5f) * (Tile / Size);
                warp.At(u, v, out _, out float wu, out float wv);
                float cu = u + 0.10f * wu, cv = v + 0.10f * wv;
                fine.At(u, v, out float f, out _, out _);
                f = 0.5f * f + 0.5f;
                float lace = (1 - Step(0.55f, big.At(cu, cv))) * 0.55f + (1 - Step(0.5f, small.At(cu, cv))) * 0.35f + f * 0.10f;
                lace *= 0.80f + 0.35f * f;
                heap0.At(u, v, out float a, out float au, out float av);
                heap1.At(u, v, out float b, out float bu, out float bv);
                heap2.At(u, v, out float c, out float gu, out float gv);
                grain.At(u, v, out float g, out _, out _);
                ripple.At(u, v, out _, out float ru, out float rv);
                int i = 4 * (y * Size + x);
                look[i] = lace / LaceTop * 2 - 1;
                look[i + 1] = f * 2 - 1;
                look[i + 2] = Math.Max(0, Math.Min(1, 0.5f + 0.45f * a + 0.3f * b + 0.2f * c)) * 2 - 1;
                look[i + 3] = g;
                slope[i] = (au * 0.09f + bu * 0.095f + gu * 0.057f) / SlopeTop;
                slope[i + 1] = (av * 0.09f + bv * 0.095f + gv * 0.057f) / SlopeTop;
                slope[i + 2] = ru / RippleTop;
                slope[i + 3] = rv / RippleTop;
            }
        });
        var all = new sbyte[Slices * Levels][];
        for (int slice = 0; slice < Slices; slice++)
        {
            float[] level = slice == 0 ? look : slope;
            for (int l = 0, n = Size; l < Levels; l++, n /= 2)
            {
                if (l > 0)
                    level = Half(level, n);
                var bytes = all[slice * Levels + l] = new sbyte[4 * n * n];
                for (int i = 0; i < bytes.Length; i++)
                    bytes[i] = (sbyte)Math.Round(Math.Max(-1f, Math.Min(1f, level[i])) * 127);
            }
        }
        return all;
    }

    // As in HullFoam.hlsli
    private const float LaceTop = 1.15f, SlopeTop = 0.7f, RippleTop = 3, Ripples = 4;

    private static float[] Half(float[] from, int n)
    {
        var to = new float[4 * n * n];
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        for (int c = 0; c < 4; c++)
        {
            int i = 4 * (2 * y * 2 * n + 2 * x) + c;
            to[4 * (y * n + x) + c] = 0.25f * (from[i] + from[i + 4] + from[i + 8 * n] + from[i + 8 * n + 4]);
        }
        return to;
    }

    private static float Step(float top, float x)
    {
        x = Math.Max(0, Math.Min(1, x / top));
        return x * x * (3 - 2 * x);
    }

    private static float[] Random(int count, int seed)
    {
        var random = new Random(seed);
        var all = new float[count];
        for (int i = 0; i < count; i++)
            all[i] = (float)random.NextDouble();
        return all;
    }

    /// <summary>FoamNoise of HullFoam.hlsli: a value from -1 to 1 and its slope, both as if a cell were 1 wide.</summary>
    private sealed class Noise
    {
        private readonly float scale;
        private readonly int n;
        private readonly float[] values;

        public Noise(float perMetre, int seed)
        {
            scale = perMetre;
            n = (int)Math.Round(perMetre * Tile);
            values = Random(n * n, seed);
        }

        public void At(float u, float v, out float value, out float du, out float dv)
        {
            u *= scale; v *= scale;
            int x = (int)Math.Floor(u), y = (int)Math.Floor(v);
            float fx = u - x, fy = v - y;
            x %= n; y %= n;
            int x1 = (x + 1) % n, y1 = (y + 1) % n;
            float a = values[y * n + x], b = values[y * n + x1], c = values[y1 * n + x], d = values[y1 * n + x1];
            float sx = fx * fx * fx * (fx * (fx * 6 - 15) + 10), sy = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
            float tx = 30 * fx * fx * (fx * (fx - 2) + 1), ty = 30 * fy * fy * (fy * (fy - 2) + 1);
            float k1 = b - a, k2 = c - a, k3 = a - b - c + d;
            value = 2 * (a + k1 * sx + k2 * sy + k3 * sx * sy) - 1;
            du = 2 * tx * (k1 + k3 * sy);
            dv = 2 * ty * (k2 + k3 * sx);
        }
    }

    /// <summary>FoamCells of HullFoam.hlsli: 0 at the walls between cells, up to 1 in their middle.</summary>
    private sealed class Cells
    {
        private readonly float scale;
        private readonly int n;
        private readonly float[] xs, ys;

        public Cells(float perMetre, int seed)
        {
            scale = perMetre;
            n = (int)Math.Round(perMetre * Tile);
            xs = Random(n * n, seed);
            ys = Random(n * n, seed + 1);
        }

        public float At(float u, float v)
        {
            u *= scale; v *= scale;
            int x = (int)Math.Floor(u), y = (int)Math.Floor(v);
            float fx = u - x, fy = v - y, d1 = 9, d2 = 9;
            for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
            {
                int c = (y + j + n) % n * n + (x + i + n) % n;
                float qx = i + xs[c] - fx, qy = j + ys[c] - fy, d = qx * qx + qy * qy;
                if (d < d1) { d2 = d1; d1 = d; }
                else if (d < d2) d2 = d;
            }
            return (float)Math.Min(1, Math.Sqrt(d2) - Math.Sqrt(d1));
        }
    }
}
