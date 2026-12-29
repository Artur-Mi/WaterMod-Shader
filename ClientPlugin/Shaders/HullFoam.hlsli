// M8 step 6: the foam a ship leaves on the sea. A map in world axes (Render/HullBox.cs places it, Render/HullFluid.cs fills
// it): the foam stays where it was left while the ship goes on, and fades. The look is the prototype's
// (tools/fluidbox/Shaders/Look.hlsl, FoamCover and WaterColour with GAME). Unbound, all of this reads zeros: no foam.
#ifndef HULL_FOAM_HLSLI
#define HULL_FOAM_HLSLI

#include "HullField.hlsli"

Texture2D<float2> HullFoamMap : register(t6);       // foam on the water, bubbles in it: 0..1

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
// Cells of foam: 0 at the walls between bubbles' cells, up to 1 in their middle
float FoamCells(float2 p)
{
    int2 c = (int2)floor(p); float2 f = p - c; float d1 = 9, d2 = 9;
    [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++)
    {
        int2 o = int2(x, y); float2 q = o + float2(FoamH21(c + o), FoamH21(c + o + 911)) - f; float d = dot(q, q);
        if (d < d1) { d2 = d1; d1 = d; } else if (d < d2) d2 = d;
    }
    return saturate(sqrt(d2) - sqrt(d1));
}

// A point from the camera (m, world axes) in the map's texels
float2 HullFoamTexel(float3 P) { float4 q = float4(P, 1); return float2(dot(FoamAxisU, q), dot(FoamAxisV, q)); }
float2 HullFoamAt(float2 texel)
{
    // Nothing beyond the map: its last texels fade out
    float edge = min(min(texel.x, texel.y), min(FOAM_N - texel.x, FOAM_N - texel.y));
    return edge <= 0 ? 0 : HullFoamMap.SampleLevel(HULL_SAMPLER, texel / FOAM_N, 0) * (saturate(edge / 8) * FoamParams.x);
}
// Thick foam lies in heaps and hollows: without them a bow full of it is one flat white. x: 0 in a hollow, 1 on a heap; yz: slope
// along the map's axes
float3 HullFoamRelief(float2 w, float footprint)
{
    float3 a = FoamNoise(w * 0.9 + 7), b = FoamNoise(w * 2.7 + 17), c = FoamNoise(w * 7.1 + 5) * saturate(1.2 - footprint * 8);
    return float3(saturate(0.5 + 0.45 * a.x + 0.3 * b.x + 0.2 * c.x), a.yz * 0.09 + b.yz * 0.095 + c.yz * 0.057);
}
// How much of a point foam covers: thick foam is closed, thinning foam opens into cells and then threads. w: metres, fixed in
// the world; footprint: a pixel's size there (m)
static const float HULL_FOAM_LEAST = 0.10 / 1.45;       // up to here it covers nothing
float HullFoamCover(float2 w, float amount, float footprint)
{
    amount = saturate(amount * 1.45 - 0.10);  // the map spreads a fleck over half a metre: draw its edge in again
    float2 warp = FoamNoise(w * 0.9).yz * 0.10;
    float big = FoamCells((w + warp) * 1.5), small = FoamCells((w + warp) * 4.3 + 31), fine = FoamNoise(w * 9).x * 0.5 + 0.5;
    float lace = (1 - smoothstep(0.0, 0.55, big)) * 0.55 + (1 - smoothstep(0.0, 0.5, small)) * 0.35 + fine * 0.10;
    float soft = 0.30 + saturate(footprint * 3) * 0.4;
    lace *= 0.80 + 0.35 * fine;
    float thick = smoothstep(1 - amount * 1.35 - soft, 1 - amount * 1.35 + soft, lace), film = 0.30 * amount * (0.4 + 0.6 * fine);
    return saturate(amount * 1.25) * saturate(thick + film * (1 - thick));
}

#endif
