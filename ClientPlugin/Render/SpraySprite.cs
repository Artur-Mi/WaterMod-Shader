using System;

namespace ClientPlugin.Render;

/// <summary>
/// M8: sixteen pictures of a handful of drops (most of them small, red) and of a soft patch of mist (green), with their mip
/// levels: the texture of a ship's spray. Worked out here, no file; the prototype (tools/fluidbox) uses the same.
/// </summary>
public static class SpraySprite
{
    public const int Pictures = 4, Cell = 128, Size = Pictures * Cell;
    public const int Levels = 6;                       // down to 4 texels a picture: smaller ones would mix

    /// <summary>Two bytes a texel, level by level. Takes some 0.1 s: not on the render thread.</summary>
    public static byte[][] Make()
    {
        const int n = Size;
        var level = new float[n * n, 2];
        var rnd = new Random(7);
        for (int p = 0; p < Pictures * Pictures; p++)
        {
            int ox = p % Pictures * Cell, oy = p / Pictures * Cell;
            // Drops lie in strands, most of them along the way they fly (x)
            var strands = new double[6][];
            for (int i = 0; i < 6; i++) strands[i] = new[] { 0.2 + 0.6 * rnd.NextDouble(), 0.2 + 0.6 * rnd.NextDouble(), (rnd.NextDouble() - 0.5) * 1.6, 0.1 + 0.3 * rnd.NextDouble(), (rnd.NextDouble() - 0.5) * 0.5 };
            for (int d = 0; d < 80; d++)
            {
                var st = strands[(int)(6 * Math.Pow(rnd.NextDouble(), 1.6))];
                double along = 2 * rnd.NextDouble() - 1, off = 0.10 * Math.Pow(rnd.NextDouble(), 2) * (rnd.Next(2) * 2 - 1);
                double cx = (st[0] + along * st[3] * Math.Cos(st[2])) * Cell, cy = (st[1] + along * st[3] * Math.Sin(st[2]) + along * along * st[4] * 0.3 + off) * Cell, r = 0.35 + 2.4 * Math.Pow(rnd.NextDouble(), 6);
                for (int y = (int)(cy - r - 1); y <= cy + r + 1; y++)
                    for (int x = (int)(cx - r - 1); x <= cx + r + 1; x++)
                    {
                        if (x < 1 || y < 1 || x >= Cell - 1 || y >= Cell - 1) continue;
                        double q = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        int i = ox + x + n * (oy + y);
                        level[i, 0] = Math.Max(level[i, 0], (float)Math.Max(0, Math.Min(1, r + 0.5 - q)));
                    }
            }
            var lattice = new double[17, 17]; for (int i = 0; i < 17 * 17; i++) lattice[i % 17, i / 17] = rnd.NextDouble();
            double Noise(double x, double y, int f)
            {
                x = x * f; y = y * f; int i = Math.Min((int)x, 15), j = Math.Min((int)y, 15); x -= i; y -= j; x = x * x * (3 - 2 * x); y = y * y * (3 - 2 * y);
                return (lattice[i, j] * (1 - x) + lattice[i + 1, j] * x) * (1 - y) + (lattice[i, j + 1] * (1 - x) + lattice[i + 1, j + 1] * x) * y;
            }
            for (int y = 0; y < Cell; y++)
                for (int x = 0; x < Cell; x++)
                {
                    double u = (x + 0.5) / Cell * 2 - 1, v = (y + 0.5) / Cell * 2 - 1, q = Math.Max(0, 1 - u * u - v * v);
                    // Torn at the edge: noise takes away more the further out
                    double a = (u + 1) / 2, b = (v + 1) / 2, torn = 0.5 * Noise(a, b, 4) + 0.3 * Noise(b, a, 8) + 0.2 * Noise(a, b, 16);
                    level[ox + x + n * (oy + y), 1] = (float)Math.Max(0, Math.Min(1, q * 1.6 * (torn * 1.9 - 0.55) * Math.Min(1, q * 3)));
                }
        }
        var mips = new byte[Levels][];
        for (int m = 0, size = n; m < Levels; m++, size /= 2)
        {
            var bytes = mips[m] = new byte[2 * size * size];
            for (int i = 0; i < size * size; i++)
            {
                bytes[2 * i] = (byte)(level[i, 0] * 255 + 0.5f);
                bytes[2 * i + 1] = (byte)(level[i, 1] * 255 + 0.5f);
            }
            int half = size / 2;
            var next = new float[half * half, 2];
            for (int y = 0; y < half; y++)
                for (int x = 0; x < half; x++)
                    for (int c = 0; c < 2; c++)
                        next[x + half * y, c] = (level[2 * x + size * 2 * y, c] + level[2 * x + 1 + size * 2 * y, c] + level[2 * x + size * (2 * y + 1), c] + level[2 * x + 1 + size * (2 * y + 1), c]) / 4;
            level = next;
        }
        return mips;
    }
}
