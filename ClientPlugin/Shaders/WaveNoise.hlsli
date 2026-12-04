// Exact port of the Water Mod's FastNoiseLite 3D Perlin (Utils/FastNoiseLite.cs, GetNoise(Vector3D)),
// with a lattice split for precision (PLAN 5.4) and the analytic gradient.
//
// The mod evaluates noise at p = (n * Radius + WaveTimer) * WaveScale * 0.01 (FREQUENCY applied
// inside GetNoise). p grows without bound, so the CPU splits it in double precision into an
// integer lattice cell and a small float offset; here the point is cell + offset.
// Mirrored in C# by Render/WaveNoiseMirror.cs; keep the two identical.
#ifndef WAVE_NOISE_HLSLI
#define WAVE_NOISE_HLSLI

#define WN_PRIME_X 501125321
#define WN_PRIME_Y 1136930381
#define WN_PRIME_Z 1720413743
#define WN_HASH_MUL 668265261 // 0x27d4eb2d
#define WN_OUTPUT_SCALE 0.964921414852142333984375

// GRADIENTS_3D, one entry per 4 floats of the mod's table (the 4th is always 0).
static const float3 WaveGrad3[64] =
{
    float3(0, 1, 1), float3(0,-1, 1), float3(0, 1,-1), float3(0,-1,-1),
    float3(1, 0, 1), float3(-1, 0, 1), float3(1, 0,-1), float3(-1, 0,-1),
    float3(1, 1, 0), float3(-1, 1, 0), float3(1,-1, 0), float3(-1,-1, 0),
    float3(0, 1, 1), float3(0,-1, 1), float3(0, 1,-1), float3(0,-1,-1),
    float3(1, 0, 1), float3(-1, 0, 1), float3(1, 0,-1), float3(-1, 0,-1),
    float3(1, 1, 0), float3(-1, 1, 0), float3(1,-1, 0), float3(-1,-1, 0),
    float3(0, 1, 1), float3(0,-1, 1), float3(0, 1,-1), float3(0,-1,-1),
    float3(1, 0, 1), float3(-1, 0, 1), float3(1, 0,-1), float3(-1, 0,-1),
    float3(1, 1, 0), float3(-1, 1, 0), float3(1,-1, 0), float3(-1,-1, 0),
    float3(0, 1, 1), float3(0,-1, 1), float3(0, 1,-1), float3(0,-1,-1),
    float3(1, 0, 1), float3(-1, 0, 1), float3(1, 0,-1), float3(-1, 0,-1),
    float3(1, 1, 0), float3(-1, 1, 0), float3(1,-1, 0), float3(-1,-1, 0),
    float3(0, 1, 1), float3(0,-1, 1), float3(0, 1,-1), float3(0,-1,-1),
    float3(1, 0, 1), float3(-1, 0, 1), float3(1, 0,-1), float3(-1, 0,-1),
    float3(1, 1, 0), float3(-1, 1, 0), float3(1,-1, 0), float3(-1,-1, 0),
    float3(1, 1, 0), float3(0,-1, 1), float3(-1, 1, 0), float3(0,-1,-1)
};

// HLSL int multiply and >> wrap and shift like C# unchecked int (two's complement, arithmetic shift).
float3 WaveGradient(int xp, int yp, int zp)
{
    int hash = (xp ^ yp ^ zp) * WN_HASH_MUL;
    hash ^= hash >> 15;
    return WaveGrad3[(hash & (63 << 2)) >> 2];
}

float WaveFade(float t)
{
    return t * t * t * (t * (t * 6 - 15) + 10);
}

float WaveFadeDeriv(float t)
{
    float s = t * (t - 1);
    return 30 * s * s;
}

// Noise at lattice point 'cell' + 'offset' (offset may be any small float, it is re-split here).
// Returns float4(gradient d noise / d p (xyz), noise (w)).
float4 WaveNoiseGrad(int3 cell, float3 offset)
{
    float3 fl = floor(offset);
    int3 c = cell + (int3)fl;
    float3 d0 = offset - fl;
    float3 d1 = d0 - 1;

    float xs = WaveFade(d0.x), ys = WaveFade(d0.y), zs = WaveFade(d0.z);

    int x0 = c.x * WN_PRIME_X, y0 = c.y * WN_PRIME_Y, z0 = c.z * WN_PRIME_Z;
    int x1 = x0 + WN_PRIME_X, y1 = y0 + WN_PRIME_Y, z1 = z0 + WN_PRIME_Z;

    float3 g000 = WaveGradient(x0, y0, z0);
    float3 g100 = WaveGradient(x1, y0, z0);
    float3 g010 = WaveGradient(x0, y1, z0);
    float3 g110 = WaveGradient(x1, y1, z0);
    float3 g001 = WaveGradient(x0, y0, z1);
    float3 g101 = WaveGradient(x1, y0, z1);
    float3 g011 = WaveGradient(x0, y1, z1);
    float3 g111 = WaveGradient(x1, y1, z1);

    float a000 = dot(g000, float3(d0.x, d0.y, d0.z));
    float a100 = dot(g100, float3(d1.x, d0.y, d0.z));
    float a010 = dot(g010, float3(d0.x, d1.y, d0.z));
    float a110 = dot(g110, float3(d1.x, d1.y, d0.z));
    float a001 = dot(g001, float3(d0.x, d0.y, d1.z));
    float a101 = dot(g101, float3(d1.x, d0.y, d1.z));
    float a011 = dot(g011, float3(d0.x, d1.y, d1.z));
    float a111 = dot(g111, float3(d1.x, d1.y, d1.z));

    // Value, in the mod's lerp order (MathHelper.Lerp(a, b, t) = a + (b - a) * t).
    float xf00 = a000 + (a100 - a000) * xs;
    float xf10 = a010 + (a110 - a010) * xs;
    float xf01 = a001 + (a101 - a001) * xs;
    float xf11 = a011 + (a111 - a011) * xs;
    float yf0 = xf00 + (xf10 - xf00) * ys;
    float yf1 = xf01 + (xf11 - xf01) * ys;
    float value = yf0 + (yf1 - yf0) * zs;

    // Gradient: trilinear blend of the corner gradients plus the fade-derivative terms.
    float k1 = a100 - a000;
    float k2 = a010 - a000;
    float k3 = a001 - a000;
    float k4 = a000 - a100 - a010 + a110;
    float k5 = a000 - a010 - a001 + a011;
    float k6 = a000 - a100 - a001 + a101;
    float k7 = -a000 + a100 + a010 - a110 + a001 - a101 - a011 + a111;

    float3 gx00 = lerp(g000, g100, xs);
    float3 gx10 = lerp(g010, g110, xs);
    float3 gx01 = lerp(g001, g101, xs);
    float3 gx11 = lerp(g011, g111, xs);
    float3 grad = lerp(lerp(gx00, gx10, ys), lerp(gx01, gx11, ys), zs);
    grad.x += WaveFadeDeriv(d0.x) * (k1 + k4 * ys + k6 * zs + k7 * ys * zs);
    grad.y += WaveFadeDeriv(d0.y) * (k2 + k4 * xs + k5 * zs + k7 * xs * zs);
    grad.z += WaveFadeDeriv(d0.z) * (k3 + k5 * ys + k6 * xs + k7 * xs * ys);

    return float4(grad, value) * WN_OUTPUT_SCALE;
}

#endif
