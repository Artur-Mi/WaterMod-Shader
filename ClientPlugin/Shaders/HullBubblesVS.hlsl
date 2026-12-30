// M8 step 6: the bubbles in a ship's water, for an eye in it (Render/HullBubbles.cs): quads for the simulation's own bubbles (HullFluidCS.hlsl,
// K_SPRAYLIST SOURCE 2), so the cloud they make has a shape of its own from every side. No vertex buffer. Drawn twice: some of them as soft
// puffs of haze, large, in few pixels; with SINGLE others as a handful of single bubbles, small, near the eye only.
#include <Frame.hlsli>
#include "WaterCommon.hlsli"
#include <Shadows/Csm.hlsli>
#include "SunBeside.hlsli"
#include "HullSpray.hlsli"

#ifdef SPLASH
#include "Splash.hlsli"

// The bubbles of a splash (step 7d): what fell in drags air down with it, less and less fast; it is left behind on the way, spreads and rises
Drop SplashBubble(uint i, out float3 at)
{
    Drop q = (Drop)0;
    at = 0;
    Splash s = Splashes[i / SPLASH_BUBBLES];
    uint n = i % SPLASH_BUBBLES;
    float3 up = -normalize(PlanetCenterRadius.xyz), across = cross(up, s.U);
    float4 r = SplashRandom(s, n + 5000), more = SplashRandom(s, n + 9000);
    // Whoever falls in has their eyes in this cloud. It is narrow, and they would look out between its bubbles: most of them are laid out in a box
    // before the eye instead, each at its place in the world, so the eye goes through them as they rise. In the game a person sinks some 8 m in the first
    // second: air follows them that far
    float under = dot(s.Pos, up), reach = 0.5 + 1.2 * s.Size;
    float within = saturate((1.6 * reach - length(s.Pos - up * under)) / (0.6 * reach)) * saturate((s.Depth + 11 - under) / 6) * saturate(1 + under / 0.3);
    float stays = 1;
    [branch] if ((n >> 1) % 4 != 0)
    {
        [branch] if (within > 0.5)
        {
            const float box = 3.2;
            float3x3 axes = float3x3(s.U, across, up);
            float3 ahead = mul(axes, normalize(float3(ViewProj._14, ViewProj._24, ViewProj._34))) * (0.45 * box);
            float3 cell = frac((r.xyz * box + mul(axes, s.Pos) + float3(0, 0, (0.3 + 0.5 * more.y) * s.Age) - ahead) / box) - 0.5;
            at = mul(ahead + cell * box, axes);
            float below = dot(s.Pos - at, up), edge = 0.5 - max(abs(cell.x), max(abs(cell.y), abs(cell.z)));
            q.Size = (n & 1 ? 0.75 : 0.65) * (0.6 + 0.8 * more.z);
            q.Strength = s.Much * (2 * within - 1) * saturate(s.Age / 0.08) * (n & 1 ? exp(-0.9 * s.Age) : 1.7 * exp(-1.9 * s.Age)) * saturate(5 * edge) * saturate(below / 0.2 + 0.2);
            q.Mist = 4 * n + (n & 1) + exp(-0.25 * max(below, 0)) * 0.95;
            return q;
        }
        stays = 1 - 2 * within;
    }
    float part = 0.94 * r.x, born = -log(1 - part) * s.Depth / (1.4 * s.Throw + 0.5), t = s.Age - born;
    float lives = (0.35 + 0.65 * r.w) * (1.5 + 1.1 * sqrt(s.Depth)), old = t / lives;
    [branch] if (t <= 0 || old >= 1)
        return q;
    float a, b;
    sincos(r.y * 6.2832, a, b);
    float wide = s.Size * lerp(1.15, 0.6, part) * sqrt(more.x) * (1 + 0.8 * sqrt(t));
    float rises = 0.25 + 0.55 * more.y, deep = s.Depth * part - rises * t * saturate(0.4 + t);
    float2 sway = float2(sin(t * (2 + 2 * more.z) + 6 * more.w), cos(t * (2 + 2 * more.w) + 6 * more.z)) * (0.05 + 0.06 * t);
    at = s.Pos + s.U * (b * wide + sway.x) + across * (a * wide + sway.y) - up * deep + s.Way * (0.7 * (1 - exp(-1.4 * born)));
    float unit = clamp(0.42 * sqrt(s.Size), 0.12, 0.7);
    q.Size = unit * lerp(0.6, 1.3, old) * (0.75 + 0.5 * more.z);
    // Up at the surface they burst: from there on it is the foam
    q.Strength = s.Much * stays * saturate(t / 0.08) * (1 - old) * saturate(deep / 0.2 + 0.2);
    q.Mist = 4 * n + (n & 1) + exp(-0.25 * deep) * 0.95;
    return q;
}
#else
StructuredBuffer<Drop> Bubbles : register(t0);      // Mist: its own number, and behind the point how much daylight the bubbles over it leave
#endif

struct BubbleVertex
{
    float4 Position : SV_Position;      // w: the view depth
    float2 Uv : TEXCOORD0;
    float2 Corner : TEXCOORD1;          // -1..1, y up in the world
    nointerpolation float2 Seed : TEXCOORD2;
    nointerpolation float3 Amount : TEXCOORD3;      // how much, the sun's light on it, the sky's
};

static const float SINGLE_SEEN = 9.5;    // m: further off they are smaller than a pixel

BubbleVertex __vertex_shader(uint v : SV_VertexID, uint i : SV_InstanceID)
{
    BubbleVertex o = (BubbleVertex)0;
    o.Position = float4(2, 2, 2, 1);
#ifdef SPLASH
    float3 at;
    [branch] if (i >= (uint)SplashHead.x * SPLASH_BUBBLES)
        return o;
    Drop q = SplashBubble(i, at);
    const float shown = 1;
#ifdef SINGLE
    at = SplashBeside(at, 0.6);
#else
    at = SplashBeside(at, 1);
#endif
#else
    Drop q = Bubbles[i];
    float3 at = SprayPoint(q);
    float shown = PatchParams.y;
#endif
    uint h = (uint)q.Mist, kind = h & 3;            // 0: haze, 1 and 2: single ones
    h += 77;
    h ^= h >> 16; h *= 0x7feb352d; h ^= h >> 15; h *= 0x846ca68b; h ^= h >> 16;
    float distance = length(at), size = q.Size;
#ifdef SINGLE
    [branch] if (size <= 0 || distance < 0.35 || distance > SINGLE_SEEN || kind == 0)
        return o;
    size *= 0.46;
    o.Amount.x = q.Strength * saturate((distance - 0.35) / 0.6) * saturate((SINGLE_SEEN - distance) / 5);
#else
    [branch] if (size <= 0 || distance < 0.6 || kind != 0)
        return o;
    size *= 1.2;
#ifdef SPLASH
    const float clear = 1;
#else
    const float clear = 2.5;
#endif
    o.Amount.x = 3 * q.Strength * saturate((distance - 0.6) / clear);       // right in front of the lens one would fill the picture
#endif
    o.Amount.x *= shown;
    float2 c = float2(v & 1 ? 1 : -1, v & 2 ? 1 : -1);          // a strip of two triangles
    float3 to = at / distance, up = -normalize(PlanetCenterRadius.xyz);
    float3 side = cross(to, up);
    side = dot(side, side) > 1e-4 ? normalize(side) : normalize(cross(to, float3(up.y, up.z, -up.x)));
    o.Position = mul(float4(at + (side * c.x + cross(side, to) * c.y) * size, 1), ViewProj);
    o.Corner = c;
    // Any of the pictures, turned by any angle: its own number says which, so it keeps them
    o.Seed = float2(h & 3, (h >> 2) & 3);
    float angle = ((h >> 4) & 1023) * (6.2832 / 1024), s, k;
    sincos(angle, s, k);
    o.Uv = float2(c.x * k - c.y * s, c.x * s + c.y * k) * 0.5 + 0.5;
    // The shade is looked up once for each, here: per pixel a hull's shadow had a hard edge in a cloud
    o.Amount.z = frac(q.Mist);
    o.Amount.y = o.Amount.z * SunShadowBeside(at, 0);
    return o;
}
