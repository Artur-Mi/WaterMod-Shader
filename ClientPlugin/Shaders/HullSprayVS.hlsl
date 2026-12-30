// M8 step 7: one quad for each drop of the list, no vertex buffer.
#include <Frame.hlsli>
#include "WaterCommon.hlsli"
#include <Shadows/Csm.hlsli>
#include "SunBeside.hlsli"
#include "HullSpray.hlsli"

#ifdef SPLASH
#include "Splash.hlsli"

// The drops of a splash (step 7d): first the crown off the edge of what fell in, then the column out of the hole that closes behind it, and with
// both a finer spray that the air holds back. at: from the camera; way: m/s
#define CROWN 130
#define COLUMN 50
Drop SplashDrop(uint i, out float3 at, out float3 way)
{
    Drop q = (Drop)0;
    at = way = 0;
    q.Mist = 0.45;
    Splash s = Splashes[i / SPLASH_DROPS];
    uint n = i % SPLASH_DROPS;
    float3 up = -normalize(PlanetCenterRadius.xyz), across = cross(up, s.U);
    float4 r = SplashRandom(s, n);
    float beat = sqrt(s.Size / SPLASH_G);           // s: what the water around a thing so large takes to move
    float turn = r.x, fast = lerp(0.3, 1, r.z), born, from = s.Size, steep, thin = 0.5, large = 1;
    [branch] if (n >= CROWN && n < CROWN + COLUMN)
    {
        // The fastest first and highest, the rest a stem under them
        born = beat * (2.4 + 1.3 * (1 - fast));
        fast *= 0.95; steep = 1.45 + 0.1 * r.y; from *= 0.22 * r.w; thin = 0.3; large = 0.85;
    }
    else
    {
        // A crown tears into fingers, no two alike
        float fingers = 8 + s.Seed % 5, finger = floor(r.x * fingers), its = SplashRandom(s, 900 + (uint)finger).x;
        turn = (finger + 0.5 + (r.y - 0.5) * lerp(1.1, 0.45, fast) + 0.5 * its) / fingers;
        born = beat * 1.1 * (1 - fast) * (0.6 + 0.8 * r.w);
        steep = lerp(0.85, 1.25, r.w) + 0.1 * its;
        fast *= 0.65 + 0.6 * its;
        from *= 0.85 + 0.5 * (1 - fast);
        [flatten] if (n >= CROWN + COLUMN) { thin = 1.8; large = 2.2; q.Mist = 6; }
    }
    float t = s.Age - born;
    [branch] if (t <= 0)
        return q;
    float a, b, rise, aside;
    sincos(turn * 6.2832, a, b);
    sincos(steep, rise, aside);
    float3 side = s.U * b + across * a;
    // What comes in at a slant throws its water ahead
    float ahead = dot(side, s.Way) / max(s.Throw, 0.1);
    float3 v = (side * aside + up * rise) * (s.Throw * fast * clamp(1 + 0.6 * ahead, 0.5, 1.6)) + s.Way * 0.25;
    float3 gone = SplashFlight(v, thin, t, up, way);
    float height = dot(gone, up);
    at = s.Pos + side * from + gone;
    float unit = clamp(0.44 * sqrt(s.Size), 0.1, 0.9);
    q.Size = unit * large * (0.6 + 0.7 * r.y) * (1 + (n >= CROWN + COLUMN ? 0.9 : 0.2) * min(t, 1.5));
    // Back in the sea it is gone; a sheet at first, single drops later
    q.Strength = 2.2 * s.Much * saturate(t / 0.04) * saturate(height / (0.5 * q.Size) + 1) * exp(-0.8 * t) * (n >= CROWN + COLUMN ? 0.3 : 1);
    [flatten] if (height < -0.5 * q.Size) q.Size = 0;
    return q;
}
#else
StructuredBuffer<Drop> Drops : register(t0);
#endif

struct SprayVertex
{
    float4 Position : SV_Position;      // w: the view depth
    float2 Uv : TEXCOORD0;
    nointerpolation float2 Seed : TEXCOORD1;
    nointerpolation float3 Amount : TEXCOORD2;      // how much as drops and as mist, the sun's light on it
};

SprayVertex __vertex_shader(uint v : SV_VertexID, uint i : SV_InstanceID)
{
    SprayVertex o = (SprayVertex)0;
#ifdef SPLASH
    float3 at, way;
    [branch] if (i >= (uint)SplashHead.x * SPLASH_DROPS)
        return o;
    Drop q = SplashDrop(i, at, way);
    at = SplashBeside(at, 0.7);
    const float clear = 0.8;
#else
    Drop q = Drops[i];
#endif
    float2 c = float2(v == 1 || v == 2 || v == 4 ? 1 : -1, v == 2 || v == 4 || v == 5 ? 1 : -1);
#ifndef SPLASH
    float3 at = SprayPoint(q), way = SprayWay(q);
    const float clear = 1.5;
#endif
    float distance = length(at);
    if (q.Size <= 0 || distance < 0.3)
    {
        o.Position = float4(2, 2, 2, 1);
        return o;
    }
    // Drawn out along the way it moves on the screen
    float3 to = at / distance;
    float3 along = way - to * dot(way, to);
    float speed = length(along);
    along = speed > 0.1 ? along / speed : normalize(cross(to, abs(to.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
#ifdef SPLASH
    float longer = q.Size + min(speed, 15) * 0.035;
#else
    float longer = q.Size + min(speed, 15) * 0.022;
#endif
    o.Position = mul(float4(at + along * (c.x * longer) + cross(along, to) * (c.y * q.Size), 1), ViewProj);
#ifdef SPLASH
    uint h = i * 31 + 7;        // its size changes: by that its picture would, too
    const float shown = 1;
#else
    uint h = i * 31 + asuint(q.Size);
    float shown = PatchParams.y;
#endif
    h ^= h >> 16; h *= 0x7feb352d; h ^= h >> 15; h *= 0x846ca68b; h ^= h >> 16;
    if (h & 16) c.y = -c.y;
    if (h & 32) c.x = -c.x;
    o.Seed = float2(h & 3, (h >> 2) & 3);
    o.Uv = c * 0.5 + 0.5;
    // Right in front of the lens a quad would fill the picture
    o.Amount.xy = q.Strength * shown * saturate((distance - 0.5) / clear) * q.Size / longer * float2(1, q.Mist);
    // The shade is looked up once for each, here: per pixel a hull's shadow had a hard edge in the spray, and what it fell on was as dark as the hull.
    // A cloud hands its light on, and the sea around it does: part of what a drop gets comes from some metres off, for each from another side.
    // Not through the walls of a room that runs full
    float turned = ((h >> 6) & 255) * (6.2832 / 256), sn, cs;
    sincos(turned, sn, cs);
    float3 over = -normalize(PlanetCenterRadius.xyz), aside = normalize(cross(over, abs(over.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
    o.Amount.z = SunShadowBeside(at, 0);
    [branch] if (RoomPlane.z <= 0)
        o.Amount.z = lerp(o.Amount.z, SunShadowBeside(at + (aside * cs + cross(over, aside) * sn) * 8 + over, 0), 0.25);
    return o;
}
