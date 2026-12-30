// M8 step 6: the bubbles in a ship's water, for an eye in it (Render/HullBubbles.cs): quads for the simulation's own bubbles (HullFluidCS.hlsl,
// K_SPRAYLIST SOURCE 2), so the cloud they make has a shape of its own from every side. No vertex buffer. Drawn twice: some of them as soft
// puffs of haze, large, in few pixels; with SINGLE others as a handful of single bubbles, small, near the eye only.
#include <Frame.hlsli>
#include "WaterCommon.hlsli"
#include <Shadows/Csm.hlsli>
#include "SunBeside.hlsli"
#include "HullSpray.hlsli"

StructuredBuffer<Drop> Bubbles : register(t0);      // Mist: its own number, and behind the point how much daylight the bubbles over it leave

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
    Drop q = Bubbles[i];
    uint h = (uint)q.Mist, kind = h & 3;            // 0: haze, 1 and 2: single ones
    h += 77;
    h ^= h >> 16; h *= 0x7feb352d; h ^= h >> 15; h *= 0x846ca68b; h ^= h >> 16;
    float3 at = SprayPoint(q);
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
    o.Amount.x = 3 * q.Strength * saturate((distance - 0.6) / 2.5);         // right in front of the lens one would fill the picture
#endif
    o.Amount.x *= PatchParams.y;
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
