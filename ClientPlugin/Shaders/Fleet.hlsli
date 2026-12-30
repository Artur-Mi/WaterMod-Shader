// The light water of ships (docs/milestones/contact.md, C10): each has waves and foam of its own (Render/LightShip.cs), in one layer of two stacks of
// pictures. Here all of them become one sea: small waves run through each other and add up, and of the foam the thickest shows.
// Which ships there are stands behind the simulated one's constants (HullField.hlsli). Unbound, that reads zeros: none.
#ifndef FLEET_HLSLI
#define FLEET_HLSLI

#include "HullField.hlsli"

Texture2DArray<float4> FleetPatches : register(t32);    // as HullPatchMap
Texture2DArray<float2> FleetFoams : register(t33);      // as HullFoamMap
#define FLEET_PATCH 256                 // texels each way, half a cell wide; a ship's box takes a part of them
#define FLEET(i, part) FleetShips[6 * (i) + (part)]

// P: from the camera (m, world axes). The height of all their waves over the sea (m). By hand: the vertex stage has no sampler, as in HullPatch.hlsli
float FleetHeightAt(float3 P)
{
    float sum = 0; float4 q = float4(P, 1);
    [loop] for (uint i = 0; i < (uint)FleetHead.x; i++)
    {
        float4 box = FLEET(i, 2); float2 t = float2(dot(FLEET(i, 0), q), dot(FLEET(i, 1), q)) * box.x - 0.5;
        [branch] if (box.w > 0 && all(t >= 0) && all(t < box.yz - 1))
        {
            int2 c = (int2)floor(t); float2 f = t - c;
            sum += lerp(lerp(FleetPatches.Load(int4(c, i, 0)).x, FleetPatches.Load(int4(c + int2(1, 0), i, 0)).x, f.x),
                lerp(FleetPatches.Load(int4(c + int2(0, 1), i, 0)).x, FleetPatches.Load(int4(c + 1, i, 0)).x, f.x), f.y);
        }
    }
    return sum;
}

float2 FleetFoamLoad(float2 texel, uint i, float left)
{
    float edge = min(min(texel.x, texel.y), min(FOAM_N - texel.x, FOAM_N - texel.y));
    return edge <= 0 ? 0 : FleetFoams.SampleLevel(HULL_SAMPLER, float3(texel / FOAM_N, i), 0) * (saturate(edge / 8) * left);
}

#ifdef HULL_PATCH_SAMPLER
struct FleetSea
{
    float3 Slope;           // of all waves, along the world's axes
    float2 Foam;            // foam, bubbles: the most of any ship's
    float2 At;              // where in the pattern of foam: texels of the map it is from
    uint Ship;              // whose map that is
};

// All of it for the sea's pixels, in one go over the ships
FleetSea FleetSeaAt(float3 P)
{
    FleetSea o = (FleetSea)0;
    float4 q = float4(P, 1);
    [loop] for (uint i = 0; i < (uint)FleetHead.x; i++)
    {
        float4 u = FLEET(i, 3), v = FLEET(i, 4); float2 texel = float2(dot(u, q), dot(v, q));
        // Its box lies in its foam map
        [branch] if (all(texel > 0) && all(texel < FOAM_N))
        {
            float4 x = FLEET(i, 0), z = FLEET(i, 1), box = FLEET(i, 2); float left = FLEET(i, 5).x;
            float2 t = float2(dot(x, q), dot(z, q)) * box.x, foam = FleetFoamLoad(texel, i, left), at = texel;
            [branch] if (box.w > 0 && all(t >= 0.5) && all(t < box.yz - 0.5))
            {
                float2 w = FleetPatches.SampleLevel(HULL_PATCH_SAMPLER, float3(t / FLEET_PATCH, i), 0).yz;
                float3 slope = x.xyz * w.x + z.xyz * w.y; float steep = length(w);
                o.Slope += slope;
                // Steep water carries the foam of the crest it falls from, as at the simulated ship (WaterPS.hlsl)
                [branch] if (steep > 0.05)
                {
                    float2 perMetre = float2(dot(u.xyz, slope), dot(v.xyz, slope)) / steep; float carried = min(steep * 0.9, 1.0);
                    at += perMetre * carried;
                    foam = max(foam, FleetFoamLoad(at, i, left));
                    float2 crestFoam = max(foam, FleetFoamLoad(texel + perMetre * 2, i, left));
                    foam = max(foam, smoothstep(0.35, 1.0, steep) * smoothstep(0.03, 0.25, crestFoam.x) * float2(0.6, 0.7));
                }
            }
            // The pattern is that of the thickest
            [flatten] if (foam.x + 0.01 * foam.y > o.Foam.x + 0.01 * o.Foam.y) { o.At = at; o.Ship = i; }
            o.Foam = max(o.Foam, foam);
        }
    }
    return o;
}

// As HullFoamRise
float2 FleetFoamRise(float3 P, uint i)
{
    float4 q = float4(P, 1); float2 texel = float2(dot(FLEET(i, 3), q), dot(FLEET(i, 4), q));
    float3 at = float3(texel / FOAM_N, i); const float h = 0.5 / FOAM_N;
    float edge = min(min(texel.x, texel.y), min(FOAM_N - texel.x, FOAM_N - texel.y));
    return float2(FleetFoams.SampleLevel(HULL_SAMPLER, at + float3(h, 0, 0), 0).x - FleetFoams.SampleLevel(HULL_SAMPLER, at - float3(h, 0, 0), 0).x,
        FleetFoams.SampleLevel(HULL_SAMPLER, at + float3(0, h, 0), 0).x - FleetFoams.SampleLevel(HULL_SAMPLER, at - float3(0, h, 0), 0).x) * (saturate(edge / 8) * FLEET(i, 5).x);
}
#endif

#endif
