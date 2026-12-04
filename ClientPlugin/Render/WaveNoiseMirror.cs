using System;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>
/// C# mirror of Shaders/WaveNoise.hlsli in 32-bit float, with the same lattice split the GPU
/// uses (PLAN 5.4). Used by the parity probe; keep it identical to the HLSL.
/// Also holds the double-precision split that feeds the shader.
/// </summary>
public static class WaveNoiseMirror
{
    public const double Frequency = 0.01; // FastNoiseLite.FREQUENCY

    private const int PrimeX = 501125321;
    private const int PrimeY = 1136930381;
    private const int PrimeZ = 1720413743;
    private const int HashMul = 0x27d4eb2d;
    private const float OutputScale = 0.964921414852142333984375f;

    private static readonly Vector3[] Grad3 =
    {
        new(0, 1, 1), new(0, -1, 1), new(0, 1, -1), new(0, -1, -1),
        new(1, 0, 1), new(-1, 0, 1), new(1, 0, -1), new(-1, 0, -1),
        new(1, 1, 0), new(-1, 1, 0), new(1, -1, 0), new(-1, -1, 0),
        new(0, 1, 1), new(0, -1, 1), new(0, 1, -1), new(0, -1, -1),
        new(1, 0, 1), new(-1, 0, 1), new(1, 0, -1), new(-1, 0, -1),
        new(1, 1, 0), new(-1, 1, 0), new(1, -1, 0), new(-1, -1, 0),
        new(0, 1, 1), new(0, -1, 1), new(0, 1, -1), new(0, -1, -1),
        new(1, 0, 1), new(-1, 0, 1), new(1, 0, -1), new(-1, 0, -1),
        new(1, 1, 0), new(-1, 1, 0), new(1, -1, 0), new(-1, -1, 0),
        new(0, 1, 1), new(0, -1, 1), new(0, 1, -1), new(0, -1, -1),
        new(1, 0, 1), new(-1, 0, 1), new(1, 0, -1), new(-1, 0, -1),
        new(1, 1, 0), new(-1, 1, 0), new(1, -1, 0), new(-1, -1, 0),
        new(0, 1, 1), new(0, -1, 1), new(0, 1, -1), new(0, -1, -1),
        new(1, 0, 1), new(-1, 0, 1), new(1, 0, -1), new(-1, 0, -1),
        new(1, 1, 0), new(-1, 1, 0), new(1, -1, 0), new(-1, -1, 0),
        new(1, 1, 0), new(0, -1, 1), new(-1, 1, 0), new(0, -1, -1),
    };

    /// <summary>
    /// Splits the mod's noise point p = (dir * radius + timer) * waveScale * FREQUENCY, in double,
    /// into an integer lattice cell and a 0..1 offset.
    /// </summary>
    public static void Split(Vector3D dir, double radius, double timer, double waveScale, out Vector3I cell, out Vector3 offset)
    {
        double k = waveScale * Frequency;
        double px = (dir.X * radius + timer) * k;
        double py = (dir.Y * radius + timer) * k;
        double pz = (dir.Z * radius + timer) * k;
        double fx = Math.Floor(px), fy = Math.Floor(py), fz = Math.Floor(pz);
        cell = new Vector3I(unchecked((int)(long)fx), unchecked((int)(long)fy), unchecked((int)(long)fz));
        offset = new Vector3((float)(px - fx), (float)(py - fy), (float)(pz - fz));
    }

    private static Vector3 Gradient(int xp, int yp, int zp)
    {
        int hash = unchecked((xp ^ yp ^ zp) * HashMul);
        hash ^= hash >> 15;
        return Grad3[(hash & (63 << 2)) >> 2];
    }

    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    private static float FadeDeriv(float t)
    {
        float s = t * (t - 1);
        return 30 * s * s;
    }

    private static float Dot(Vector3 g, float x, float y, float z) => g.X * x + g.Y * y + g.Z * z;

    /// <summary>Same as WaveNoiseGrad in HLSL: gradient (d noise / d p) in xyz, noise in w.</summary>
    public static Vector4 NoiseGrad(Vector3I cell, Vector3 offset)
    {
        float flx = (float)Math.Floor(offset.X), fly = (float)Math.Floor(offset.Y), flz = (float)Math.Floor(offset.Z);
        int cx, cy, cz;
        unchecked
        {
            cx = cell.X + (int)flx; cy = cell.Y + (int)fly; cz = cell.Z + (int)flz;
        }
        float dx0 = offset.X - flx, dy0 = offset.Y - fly, dz0 = offset.Z - flz;
        float dx1 = dx0 - 1, dy1 = dy0 - 1, dz1 = dz0 - 1;

        float xs = Fade(dx0), ys = Fade(dy0), zs = Fade(dz0);

        int x0, y0, z0, x1, y1, z1;
        unchecked
        {
            x0 = cx * PrimeX; y0 = cy * PrimeY; z0 = cz * PrimeZ;
            x1 = x0 + PrimeX; y1 = y0 + PrimeY; z1 = z0 + PrimeZ;
        }

        Vector3 g000 = Gradient(x0, y0, z0);
        Vector3 g100 = Gradient(x1, y0, z0);
        Vector3 g010 = Gradient(x0, y1, z0);
        Vector3 g110 = Gradient(x1, y1, z0);
        Vector3 g001 = Gradient(x0, y0, z1);
        Vector3 g101 = Gradient(x1, y0, z1);
        Vector3 g011 = Gradient(x0, y1, z1);
        Vector3 g111 = Gradient(x1, y1, z1);

        float a000 = Dot(g000, dx0, dy0, dz0);
        float a100 = Dot(g100, dx1, dy0, dz0);
        float a010 = Dot(g010, dx0, dy1, dz0);
        float a110 = Dot(g110, dx1, dy1, dz0);
        float a001 = Dot(g001, dx0, dy0, dz1);
        float a101 = Dot(g101, dx1, dy0, dz1);
        float a011 = Dot(g011, dx0, dy1, dz1);
        float a111 = Dot(g111, dx1, dy1, dz1);

        float xf00 = a000 + (a100 - a000) * xs;
        float xf10 = a010 + (a110 - a010) * xs;
        float xf01 = a001 + (a101 - a001) * xs;
        float xf11 = a011 + (a111 - a011) * xs;
        float yf0 = xf00 + (xf10 - xf00) * ys;
        float yf1 = xf01 + (xf11 - xf01) * ys;
        float value = yf0 + (yf1 - yf0) * zs;

        float k1 = a100 - a000;
        float k2 = a010 - a000;
        float k3 = a001 - a000;
        float k4 = a000 - a100 - a010 + a110;
        float k5 = a000 - a010 - a001 + a011;
        float k6 = a000 - a100 - a001 + a101;
        float k7 = -a000 + a100 + a010 - a110 + a001 - a101 - a011 + a111;

        Vector3 gx00 = Vector3.Lerp(g000, g100, xs);
        Vector3 gx10 = Vector3.Lerp(g010, g110, xs);
        Vector3 gx01 = Vector3.Lerp(g001, g101, xs);
        Vector3 gx11 = Vector3.Lerp(g011, g111, xs);
        Vector3 grad = Vector3.Lerp(Vector3.Lerp(gx00, gx10, ys), Vector3.Lerp(gx01, gx11, ys), zs);
        grad.X += FadeDeriv(dx0) * (k1 + k4 * ys + k6 * zs + k7 * ys * zs);
        grad.Y += FadeDeriv(dy0) * (k2 + k4 * xs + k5 * zs + k7 * xs * zs);
        grad.Z += FadeDeriv(dz0) * (k3 + k5 * ys + k6 * xs + k7 * xs * ys);

        return new Vector4(grad, value) * OutputScale;
    }

    /// <summary>
    /// Height above the radius at unit direction 'dir', as the vertex shader computes it for a
    /// patch centred on 'nodeDir' (cell/offset from <see cref="Split"/> of nodeDir).
    /// </summary>
    public static float ShaderHeight(Vector3 dir, Vector3 nodeDir, Vector3I cell, Vector3 cellOffset,
        float noisePerDir, float amplitude, Vector3 tideDir, float tideHeight)
    {
        Vector3 noiseOffset = cellOffset + (dir - nodeDir) * noisePerDir;
        float swell = NoiseGrad(cell, noiseOffset).W * amplitude;
        return swell + Vector3.Dot(dir, tideDir) * tideHeight;
    }
}
