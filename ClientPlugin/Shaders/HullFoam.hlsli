// M8 step 6: the foam a ship leaves on the sea. A map in world axes (Render/HullBox.cs places it, Render/HullFluid.cs fills
// it): the foam stays where it was left while the ship goes on, and fades. The look is the prototype's
// (tools/fluidbox/Shaders/Look.hlsl, FoamCover and WaterColour with GAME). Unbound, all of this reads zeros: no foam.
#ifndef HULL_FOAM_HLSLI
#define HULL_FOAM_HLSLI

#include "HullField.hlsli"

Texture2D<float2> HullFoamMap : register(t6);       // foam on the water, bubbles in it: 0..1
// The pattern of foam, made once (Render/FoamPattern.cs). It repeats every FOAM_TILE metres: needs SEA_SAMPLER, one that repeats
Texture2DArray<float4> FoamPattern : register(t1);
#define FOAM_TILE 20.0
#define FOAM_PATTERN_TEXELS 1024.0

uint FoamHash(uint x) { x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16; return x; }
float FoamRnd(uint s) { return (FoamHash(s) & 0xffffff) / 16777216.0; }
float FoamH21(int2 c) { return FoamRnd(asuint(c.x) * 73856093u ^ asuint(c.y) * 19349663u); }
// Value noise with its gradient (x: value -1..1, yz: gradient)
float3 FoamNoise(float2 p)
{
    int2 c = (int2)floor(p); float2 f = p - c;
    float2 u = f * f * f * (f * (f * 6 - 15) + 10), du = 30 * f * f * (f * (f - 2) + 1);
    float a = FoamH21(c), b = FoamH21(c + int2(1, 0)), d = FoamH21(c + int2(0, 1)), e = FoamH21(c + int2(1, 1));
    float k1 = b - a, k2 = d - a, k3 = a - b - d + e;
    return float3(2 * (a + k1 * u.x + k2 * u.y + k3 * u.x * u.y) - 1, 2 * du * float2(k1 + k3 * u.y, k2 + k3 * u.x));
}

// A point from the camera (m, world axes) in the map's texels
float2 HullFoamTexel(float3 P) { float4 q = float4(P, 1); return float2(dot(FoamAxisU, q), dot(FoamAxisV, q)); }
float2 HullFoamAt(float2 texel)
{
    // Nothing beyond the map: its last texels fade out
    float edge = min(min(texel.x, texel.y), min(FOAM_N - texel.x, FOAM_N - texel.y));
    return edge <= 0 ? 0 : HullFoamMap.SampleLevel(HULL_SAMPLER, texel / FOAM_N, 0) * (saturate(edge / 8) * FoamParams.x);
}
// How much thicker the foam gets within a texel, along the map's axes
float2 HullFoamRise(float2 texel)
{
    float2 at = texel / FOAM_N; const float h = 0.5 / FOAM_N;
    float edge = min(min(texel.x, texel.y), min(FOAM_N - texel.x, FOAM_N - texel.y));
    return float2(HullFoamMap.SampleLevel(HULL_SAMPLER, at + float2(h, 0), 0).x - HullFoamMap.SampleLevel(HULL_SAMPLER, at - float2(h, 0), 0).x,
        HullFoamMap.SampleLevel(HULL_SAMPLER, at + float2(0, h), 0).x - HullFoamMap.SampleLevel(HULL_SAMPLER, at - float2(0, h), 0).x) * (saturate(edge / 8) * FoamParams.x);
}
#ifdef SEA_SAMPLER
// w: metres, fixed in the world; footprint: a pixel's size there (m)
float FoamLevel(float footprint) { return log2(max(footprint * (FOAM_PATTERN_TEXELS / FOAM_TILE), 1e-3)); }
// The pattern there: threads between cells (0..1.15), fine noise (0..1), and of thick foam, which lies in heaps and hollows (without them a bow full
// of it is one flat white), 0 in a hollow to 1 on a heap; grain (-1..1)
float4 FoamPatternAt(float2 w, float footprint)
{
    return FoamPattern.SampleLevel(SEA_SAMPLER, float3(w / FOAM_TILE, 0), FoamLevel(footprint)) * float4(0.575, 0.5, 0.5, 1) + float4(0.575, 0.5, 0.5, 0);
}
// The slope of those heaps, along the map's axes
float2 FoamHeapSlope(float2 w, float footprint) { return FoamPattern.SampleLevel(SEA_SAMPLER, float3(w / FOAM_TILE, 1), FoamLevel(footprint)).xy * 0.7; }
// Ripples of churned water: the slope of a noise. p: as for FoamNoise; perMetre: how many of its cells go into a metre
float2 FoamRipple(float2 p, float perMetre, float footprint)
{
    return FoamPattern.SampleLevel(SEA_SAMPLER, float3(p / (4 * FOAM_TILE), 1), FoamLevel(footprint * perMetre / 4)).zw * 3;
}
// How much of a point foam covers: thick foam is closed, thinning foam opens into cells and then threads
static const float HULL_FOAM_LEAST = 0.10 / 1.45;       // up to here it covers nothing
float HullFoamCover(float4 pattern, float amount, float footprint)
{
    amount = saturate(amount * 1.45 - 0.10);  // the map spreads a fleck over half a metre: draw its edge in again
    float lace = pattern.x, fine = pattern.y, soft = 0.30 + saturate(footprint * 3) * 0.4;
    float thick = smoothstep(1 - amount * 1.35 - soft, 1 - amount * 1.35 + soft, lace), film = 0.30 * amount * (0.4 + 0.6 * fine);
    return saturate(amount * 1.25) * saturate(thick + film * (1 - thick));
}
#endif

#endif
