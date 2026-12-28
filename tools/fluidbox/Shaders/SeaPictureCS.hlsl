// The open sea as the plugin shades it, drawn without the game (SeaScene.cs): its waves (SeaWaves.hlsli) on a round planet, under a
// plain sky with the brightness measured in the game's pictures. OLD: the sea before the FFT waves. One ray per pixel, as in
// the game, so that glitter and moire show as there.
#define SEA_MAP t0
#define SEA_SAMPLER Repeat
SamplerState Repeat : register(s0);
#include "SeaWaves.hlsli"
#include "WaveNoise.hlsli"

cbuffer Picture : register(b0)
{
    float4 Size;            // width, height, tangent of half the height's angle, sea state
    float4 Eye;             // height (m), planet radius, seconds, swell (m)
    float4 Ahead, Side, Above, ToSun;
    float4 Rows[2 * SEA_TILES];
    float4 Tile;            // metres per tile, w the unresolved variance
    float4 Rough;           // variance per tile
    float4 Old;             // 1: the old sea; brightness of the water body, of the picture
    float4 Lamp;            // place (m from the camera), w its light at 1 m
};
RWStructuredBuffer<uint> Out : register(u0);

static const float3 SeaColour = float3(0.075, 0.30, 0.42);
static const float SunE = 50;

float3 Sky(float3 d)
{
    if (ToSun.y < 0)        // night: a band of stars and nebula, as a skybox has
        return float3(0.012, 0.016, 0.03) + float3(0.10, 0.09, 0.16) * exp(-12 * pow(dot(d, normalize(float3(0.3, 0.75, 0.6))), 2));
    float s = saturate(dot(d, ToSun.xyz)), low = saturate(ToSun.y * 4);
    float3 c = lerp(float3(1.6, 2.6, 4.2), float3(0.45, 1.25, 3.4), pow(saturate(d.y), 0.45));
    c = lerp(c * float3(1.0, 0.75, 0.6) + float3(5, 2.4, 0.9) * pow(s, 6) * exp(-6 * max(d.y, 0)), c, low);
    return c + 3 * pow(s, 60) * lerp(float3(1, 0.7, 0.4), 1, low);
}
// What the sea mirrors now: the sky one sees, blurred with the roughness (in the plugin SeaAir.hlsli and the skybox)
float3 SeenSky(float3 d, float variance)
{
    d.y = d.y >= 0 ? sqrt(d.y * d.y + variance * 0.2) : d.y;
    return Sky(normalize(d));
}

// What the game's sky map holds: weaker, greyer, blurred with the roughness
float3 Probe(float3 d, float variance)
{
    float b = sqrt(variance);
    d.y = d.y >= 0 ? sqrt(d.y * d.y + b * b * 0.2) : d.y;
    float3 c = Sky(normalize(d)) / 2.36;
    c = lerp(c, dot(c, float3(0.3, 0.59, 0.11)), 0.5);
    return c * smoothstep(-0.02 - b, 0.02 + b, d.y + b * 0.5);
}

float3 Hit(float2 px, out float t)
{
    float2 q = (px / Size.xy * 2 - 1) * float2(Size.x / Size.y, -1) * Size.z;
    float3 d = normalize(Ahead.xyz + Side.xyz * q.x + Above.xyz * q.y);
    // Down on a sphere: camera at 0, centre r + h below
    float R = Eye.y, h = Eye.x, b = d.y * (R + h), c = h * (2 * R + h), k = b * b - c;
    t = k > 0 && b < 0 ? c / (-b + sqrt(k)) : -1;
    return t > 0 ? d * t : d;
}

float3 LampLight(float3 p, float3 n, float3 v, float variance)
{
    float3 to = Lamp.xyz - p;
    float d = length(to);
    return float3(1, 0.8, 0.55) * (Lamp.w / (d * d + 1)) * SeaGlitter(n, v, to / d, variance);
}

float3 Shade(float3 p, float3 dx, float3 dy)
{
    float dist = length(p);
    float3 v = -p / dist, up = normalize(p + float3(0, Eye.y + Eye.x, 0)), l = ToSun.xyz;
    float3 grad = 0;
    // The mod's swell
    float2 w[4] = { float2(0.9, 0.44), float2(0.5, -0.86), float2(-0.3, 0.95), float2(1, 0.05) };
    float wave[4] = { 95, 140, 71, 210 };
    [unroll] for (uint i = 0; i < 4; i++)
    {
        float k = 6.2831853 / wave[i];
        grad.xz += w[i] * (0.35 * Eye.w * k * cos(dot(w[i], p.xz) * k - sqrt(9.81 * k) * Eye.z + i));
    }
    float seaState = Size.w, strength = sqrt(seaState), lost = 0;
    float footprint = max(length(dx), length(dy));
    float3 body = SeaColour * 0.3 * (SunE * saturate(dot(l, up)) / 3.14159265 + (l.y < 0 ? 0.03 : 1.2));
    if (Old.x > 0)
    {
        float3 dirs[8] = { float3(1, 0.3, 0.2), float3(-0.4, 1, 0.1), float3(0.2, -0.3, 1), float3(0.8, 0.7, -0.5), float3(-0.6, -0.2, 0.9), float3(0.5, -1, -0.4), float3(-1, 0.5, -0.6), float3(0.1, 0.8, 0.8) };
        float lens[8] = { 2.3, 3.7, 5.3, 7.9, 11, 16, 23, 33 };
        [unroll] for (uint c = 0; c < 8; c++)
        {
            float3 kh = normalize(dirs[c]);
            float kl = 6.2831853 / lens[c], tang = 1 - dot(kh, up) * dot(kh, up), s = 0.05 * strength * tang, filt = exp(-0.5 * kl * kl * footprint * footprint);
            grad += kh * (s * filt * cos(dot(kh, p) * kl - sqrt(9.81 * kl) * Eye.z));
            lost += 0.5 * s * s * (1 - filt * filt);
        }
        float fr[2] = { 0.8, 0.3 }, ht[2] = { 0.025, 0.06 };
        [unroll] for (uint r = 0; r < 2; r++)
        {
            float kf = fr[r] * footprint * 2, filt = exp(-kf * kf * 0.5), h = ht[r] * strength, slope = h * fr[r] * 2;
            lost += 0.5 * slope * slope * (1 - filt * filt);
            grad += WaveNoiseGrad(0, p * fr[r] + Eye.z * 0.2).xyz * (fr[r] * h * filt);
        }
        float3 n = normalize(up - (grad - up * dot(grad, up)));
        float variance = 2e-4 + lost;
        n = normalize(n + v * max(0.02 - dot(n, v), 0));
        float nv = saturate(dot(n, v)), F = 0.02 + 0.98 * pow(1 - nv, 5) * (1 - 2.5 * sqrt(variance));
        float3 R = reflect(-v, n);
        R = normalize(R + up * max(0.02 - dot(R, up), 0));
        float e = 2 / variance - 2;
        float spec = min((e + 4) / (8 * 3.14159265) * pow(saturate(dot(n, normalize(v + l))), e) * F, 100);
        return body * (1 - F) + Probe(R, variance) * (ToSun.y < 0 ? 12 * 2.36 : 1) * F + SunE * spec * saturate(dot(n, l));
    }
    SeaWaves s = SeaWavesAt(p, dx, dy, Rows, Tile.xyz, strength, Rough.xyz);
    grad += s.Slope;
    float3 n = normalize(up - (grad - up * dot(grad, up)));
    float variance = 0.0015 + Tile.w * seaState + s.Lost;
    n = normalize(n + v * max(0.02 - dot(n, v), 0));
    float3 f = SeaFacing(n, v, variance), R = reflect(-v, f);
    R = normalize(R + up * max(0.02 - dot(R, up), 0));
    float F = SeaMirrors(dot(n, v), variance);
    return body * (Old.y * (1 - F)) + SeenSky(R, variance) * F + SunE * SeaGlitter(n, v, l, variance)
        + LampLight(p, n, v, variance);
}

float3 Shown(float3 c)
{
    c *= Old.z;
    c = c * (2.51 * c + 0.03) / (c * (2.43 * c + 0.59) + 0.14);     // a common film curve
    return pow(saturate(c), 1 / 2.2);
}

[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)Size.xy)) return;
    float t, tx, ty;
    float2 px = id.xy + 0.5;
    float3 p = Hit(px, t), c;
    if (t <= 0)
        c = Sky(p) + SunE * 40 * step(0.9992, dot(p, ToSun.xyz));
    else
    {
        float3 x = Hit(px + float2(1, 0), tx), y = Hit(px + float2(0, 1), ty);
        c = Shade(p, tx > 0 ? x - p : p * 0.01, ty > 0 ? y - p : p * 0.1);
        c = lerp(c, Sky(normalize(float3(p.x, 0.02 * t, p.z))), 1 - exp(-t / 30000));      // the air in between
    }
    uint3 b = (uint3)(Shown(c) * 255 + 0.5);
    Out[id.y * (uint)Size.x + id.x] = 0xFF000000 | b.x << 16 | b.y << 8 | b.z;
}
