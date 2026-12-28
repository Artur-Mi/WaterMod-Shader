using System;
using System.Threading.Tasks;

namespace ClientPlugin.Render;

/// <summary>
/// The noise that the light on the seabed is drawn with (CausticPattern in WaterPS.hlsl), as a volume that repeats: worked out for each pixel
/// it was one of the dearest parts of the sea in the shallows. The same kind of noise as the mod's swell (<see cref="WaveNoiseMirror"/>), with
/// <see cref="Cells"/> cells each way. Two layers of different scale drift over each other, so nothing is seen to repeat.
/// </summary>
public static class CausticNoise
{
    public const int Cells = 16, Size = 128;        // CAUSTIC_CELLS in WaterPS.hlsl

    /// <summary>Size^3 values, x first, 1 = 32767. Takes a tenth of a second of all cores: not on the render thread.</summary>
    public static short[] Build()
    {
        var gradients = new int[Cells * Cells * Cells];
        var random = new Random(7);
        for (int i = 0; i < gradients.Length; i++)
            gradients[i] = random.Next(12);
        const int step = Size / Cells;
        var volume = new short[Size * Size * Size];
        Parallel.For(0, Size, z =>
        {
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                float fx = x % step / (float)step, fy = y % step / (float)step, fz = z % step / (float)step;
                float sx = Fade(fx), sy = Fade(fy), sz = Fade(fz), sum = 0;
                for (int corner = 0; corner < 8; corner++)
                {
                    int cx = corner & 1, cy = corner >> 1 & 1, cz = corner >> 2;
                    int g = gradients[(x / step + cx) % Cells + Cells * ((y / step + cy) % Cells + Cells * ((z / step + cz) % Cells))];
                    float dx = fx - cx, dy = fy - cy, dz = fz - cz, a = g < 4 ? dy : dx, b = g < 8 ? dz : dy;
                    float weight = (cx == 1 ? sx : 1 - sx) * (cy == 1 ? sy : 1 - sy) * (cz == 1 ? sz : 1 - sz);
                    sum += weight * (((g & 1) == 0 ? a : -a) + ((g & 2) == 0 ? b : -b));
                }
                volume[x + Size * (y + Size * z)] = (short)Math.Round(Math.Max(-1f, Math.Min(1f, sum * 0.9649214f)) * 32767);
            }
        });
        return volume;
    }

    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);
}
