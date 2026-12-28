// The open sea as the plugin shades it, drawn without the game (SeaScene.cs): its waves (SeaWaves.hlsli) on a round planet, under a
// plain sky with the brightness measured in the game's pictures. OLD: the sea before the FFT waves. One ray per pixel, as in
// the game, so that glitter and moire show as there. SEA_BOAT: with a boat on it, mirrored by the plugin's SeaMirror.hlsli (MirrorScene.cs).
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
#if defined(SEA_COPY)
RWStructuredBuffer<float4> CopyOut : register(u0);
RWTexture2D<float4> ColorOut : register(u1);
RWTexture2D<float> DepthOut : register(u2);         // as the game keeps it: near plane / view depth, 0 for the sky
#else
RWStructuredBuffer<uint> Out : register(u0);
#endif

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

#if defined(SEA_BOAT) || defined(SEA_COPY)
#define BOXES 7
cbuffer Boat : register(b1)
{
    float4 Place;                   // metres from the camera; w: its heading
    float4 Mirror;                  // 0 the plugin's way, 1 exact; steps; reach (m); samples per pixel and side
    float4 Middle[BOXES], Half[BOXES], Paint[BOXES];        // Paint.w 1: leaves, half of it holes
    float4 Level;                   // looks, taps, pixels per texel of the small copy
    float4 Cover;                   // xy the screen in its texels, zw the part of it that the screen fills
};

// The boat in the way of a ray: its colour and how far, or -1
float4 TraceBoat(float3 o, float3 d)
{
    float cs = cos(Place.w), sn = sin(Place.w), best = 1e9;
    float3 p = o - Place.xyz, colour = 0;
    p = float3(cs * p.x + sn * p.z, p.y, -sn * p.x + cs * p.z);
    float3 r = float3(cs * d.x + sn * d.z, d.y, -sn * d.x + cs * d.z);
    r = abs(r) < 1e-6 ? 1e-6 : r;
    [loop] for (uint i = 0; i < BOXES; i++)
    {
        float3 a = (Middle[i].xyz - Half[i].xyz - p) / r, b = (Middle[i].xyz + Half[i].xyz - p) / r, lo = min(a, b), hi = max(a, b);
        float from = max(lo.x, max(lo.y, lo.z)), to = min(hi.x, min(hi.y, hi.z));
        if (from >= to || from < 1e-3 || from >= best) continue;
        if (Paint[i].w > 0)
        {
            uint3 leaf = asuint((int3)floor((p + r * (from + 0.01)) / 0.15));
            uint h = (leaf.x * 73856093u) ^ (leaf.y * 19349663u) ^ (leaf.z * 83492791u);
            h = (h ^ (h >> 13)) * 1274126177u;
            if (((h ^ (h >> 16)) & 255) < 128) continue;
        }
        best = from;
        float3 at = p + r * from, n = from == lo.x ? float3(-sign(r.x), 0, 0) : from == lo.y ? float3(0, -sign(r.y), 0) : float3(0, 0, -sign(r.z));
        n = float3(cs * n.x - sn * n.z, n.y, sn * n.x + cs * n.z);
        float3 paint = Paint[i].rgb;
        if (i == 0 && abs(at.y - 0.95) < 0.09) paint = 0.8;                                     // a white line along the hull
        if (i == 0 && frac(at.x / 2.5) < 0.03) paint *= 0.4;                                    // seams
        colour = paint * (SunE * saturate(dot(n, ToSun.xyz)) / 3.14159265 + 1.5 + 0.8 * n.y);
    }
    return float4(colour, best < 1e8 ? best : -1);
}
#endif
#if defined(SEA_BOAT)
Texture2D<float2> MirrorThings : register(t1);      // the small copy (SeaMirrorCS.hlsl)
Texture2D<float4> MirrorLight : register(t2);
SamplerState Clamped : register(s1);
#define MIRROR_SAMPLER Clamped
float2 ProjectToUv(float3 q, out float depth)
{
    depth = dot(q, Ahead.xyz);
    float2 s = float2(dot(q, Side.xyz), dot(q, Above.xyz)) / (max(depth, 1e-4) * Size.z) * float2(Size.y / Size.x, -1);
    return s * 0.5 + 0.5;
}
float2 TurnToUv(float3 d, float2 uv)
{
    float2 s = float2(dot(d, Side.xyz), dot(d, Above.xyz)) / Size.z * float2(Size.y / Size.x, -1);
    return 0.5 * s - (uv - 0.5) * dot(d, Ahead.xyz);
}
#include "SeaMirror.hlsli"
#endif

float3 LampLight(float3 p, float3 n, float3 v, float variance)
{
    float3 to = Lamp.xyz - p;
    float d = length(to);
    return float3(1, 0.8, 0.55) * (Lamp.w / (d * d + 1)) * SeaGlitter(n, v, to / d, variance);
}

#if defined(SEA_BOAT)
float2 Random(inout uint s)
{
    s = s * 747796405u + 2891336453u; uint a = ((s >> ((s >> 28) + 4)) ^ s) * 277803737u;
    s = s * 747796405u + 2891336453u; uint b = ((s >> ((s >> 28) + 4)) ^ s) * 277803737u;
    return float2((a >> 22 ^ a) & 0xFFFFFF, (b >> 22 ^ b) & 0xFFFFFF) / 16777216.0;
}
float3 Swell(float2 xz)
{
    float3 grad = 0;
    float2 w[4] = { float2(0.9, 0.44), float2(0.5, -0.86), float2(-0.3, 0.95), float2(1, 0.05) };
    float wave[4] = { 95, 140, 71, 210 };
    [unroll] for (uint i = 0; i < 4; i++)
    {
        float k = 6.2831853 / wave[i];
        grad.xz += w[i] * (0.35 * Eye.w * k * cos(dot(w[i], xz) * k - sqrt(9.81 * k) * Eye.z + i));
    }
    return grad;
}
// The wave's normal of a pixel, turned as the plugin does, and where it is
float3 PixelNormal(float2 px, out float3 p)
{
    float t, tx, ty;
    p = Hit(px, t);
    float3 x = Hit(px + float2(1, 0), tx), y = Hit(px + float2(0, 1), ty), v = -normalize(p), up = normalize(p + float3(0, Eye.y + Eye.x, 0));
    SeaWaves s = SeaWavesAt(p, tx > 0 ? x - p : p * 0.01, ty > 0 ? y - p : p * 0.1, Rows, Tile.xyz, sqrt(Size.w), Rough.xyz);
    float3 grad = Swell(p.xz) + s.Slope, n = normalize(up - (grad - up * dot(grad, up)));
    n = normalize(n + v * max(0.02 - dot(n, v), 0));
    return t > 0 ? SeaFacing(n, v, 0.0015 + Tile.w * Size.w + s.Lost) : up;
}
MirrorLevel PluginLevel()
{
    MirrorLevel l = { (uint)Level.x, (uint)Level.y, Mirror.z, Cover.xy, Cover.zw };
    return l;
}
// As the pixel shader does: what changes to the next pixel comes from the square of four
float4 Mirrored(uint2 id, float variance)
{
    float3 p, other, n = PixelNormal(id + 0.5, p);
    float2 to = 1 - 2 * (float2)(id & 1);
    float3 nx = PixelNormal(id + 0.5 + float2(to.x, 0), other) - n, ny = PixelNormal(id + 0.5 + float2(0, to.y), other) - n;
    return SeaMirror(p, -normalize(p), n, nx, ny, normalize(p + float3(0, Eye.y + Eye.x, 0)), variance, PluginLevel());
}
static uint2 Pixel;
static uint Seed;
#endif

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
    float3 mirrored = SeenSky(R, variance);
#if defined(SEA_BOAT)
    float4 thing = 0;
    [branch] if (Mirror.x > 0)
    {
        // The waves too small to be drawn turn each ray its own way. One that they turn down into the water meets the next wave: its
        // like is another one that goes up. (Sent flat over the water instead, it slipped through between a low shore and the leaves.)
        float3 Q = R;
        [loop] for (uint c = 0; c < 6; c++)
        {
            float2 r = Random(Seed);
            float2 g = sqrt(-variance * log(max(r.x, 1e-6))) * float2(cos(6.2831853 * r.y), sin(6.2831853 * r.y));
            Q = reflect(-v, normalize(f + float3(g.x, 0, g.y)));
            if (dot(Q, up) > 0.02)
                break;
        }
        thing = TraceBoat(p, normalize(Q + up * max(0.02 - dot(Q, up), 0)));
        thing.a = thing.a > 0;
    }
    else
    {
#if defined(SEA_TIMED)
        // The game's pixel shader has the next pixels' normals for nothing: here something like them, so that only the mirror is timed
        thing = SeaMirror(p, v, f, dx * 0.05, dy * 0.05, up, variance, PluginLevel());
#else
        thing = Mirrored(Pixel, variance);
#endif
        thing *= saturate((SeaMirrors(dot(n, v), variance) - 0.025) / 0.01);
        thing.rgb /= max(thing.a, 1e-4);
    }
    mirrored = lerp(mirrored, thing.rgb, thing.a);
#endif
    return body * (Old.y * (1 - F)) + mirrored * F + SunE * SeaGlitter(n, v, l, variance)
        + LampLight(p, n, v, variance);
}

float3 Shown(float3 c)
{
    c *= Old.z;
    c = c * (2.51 * c + 0.03) / (c * (2.43 * c + 0.59) + 0.14);     // a common film curve
    return pow(saturate(c), 1 / 2.2);
}

#if defined(SEA_COPY)
// The scene copies the plugin's sea reads: everything but the sea
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)Size.xy)) return;
    float t;
    float3 d = normalize(Hit(id.xy + 0.5, t));
    float4 b = TraceBoat(0, d);
    CopyOut[id.y * (uint)Size.x + id.x] = b.w > 0 ? float4(b.rgb, b.w * dot(d, Ahead.xyz)) : float4(Sky(d), 1e7);
    ColorOut[id.xy] = CopyOut[id.y * (uint)Size.x + id.x];
    DepthOut[id.xy] = b.w > 0 ? 0.05 / (b.w * dot(d, Ahead.xyz)) : 0;
}
#else
float3 Seen(float2 px)
{
    float t, tx, ty;
    float3 p = Hit(px, t), c;
#if defined(SEA_BOAT)
    float4 b = TraceBoat(0, normalize(p));
    if (b.w > 0 && (t <= 0 || b.w < t))
        return b.rgb;
#endif
    if (t <= 0)
        c = Sky(p) + SunE * 40 * step(0.9992, dot(p, ToSun.xyz));
    else
    {
        float3 x = Hit(px + float2(1, 0), tx), y = Hit(px + float2(0, 1), ty);
        c = Shade(p, tx > 0 ? x - p : p * 0.01, ty > 0 ? y - p : p * 0.1);
        c = lerp(c, Sky(normalize(float3(p.x, 0.02 * t, p.z))), 1 - exp(-t / 30000));      // the air in between
    }
    return c;
}

[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= (uint2)Size.xy)) return;
#if defined(SEA_BOAT)
    // Many samples show what the plugin's one per pixel should come to
    uint n = max((uint)Mirror.w, 1);
    Pixel = id.xy;
    Seed = id.y * 7919 + id.x * 104729 + 1;
    float3 c = 0;
    [loop] for (uint i = 0; i < n * n; i++)
        c += min(Seen(id.xy + (float2(i % n, i / n) + 0.5) / n), 60) / (n * n);
#else
    float3 c = Seen(id.xy + 0.5);
#endif
    uint3 b = (uint3)(Shown(c) * 255 + 0.5);
    Out[id.y * (uint)Size.x + id.x] = 0xFF000000 | b.x << 16 | b.y << 8 | b.z;
}
#endif
