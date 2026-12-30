// M8 step 5: the simulated water around a ship as part of the sea. A height patch over the simulation's box (Render/
// HullFluid.cs) that rides with the ship; the vertices take its height, the pixels its slope. Unbound, all of this reads
// zeros and the sea is the plain one.
#ifndef HULL_PATCH_HLSLI
#define HULL_PATCH_HLSLI

#include "HullField.hlsli"
#include "HullRing.hlsli"

Texture2D<float4> HullPatchMap : register(t5);      // height over the sea (m), its slope along the box's x and z

// P: from the camera (m, world axes). x: height (m), yz: slope along the box's x and z. It is 0 at the box's edge, but for a ship that
// fell into the sea: its wave runs on.
float4 HullPatchAt(float3 P)
{
    [branch] if (PatchParams.y <= 0)
        return 0;
    float4 q = float4(P, 1);
    // In texels, half a cell wide. By hand where there is no sampler: the vertex stage has none bound.
    float2 b = float2(dot(BoxAxisX, q), dot(BoxAxisZ, q)), t = b * (2 / BoxSize.y) - 0.5;
    int2 c = (int2)floor(t), size = (int2)BoxSize.xz * 2;
    [branch] if (any(c < 0) || any(c >= size - 1))
    {
#ifndef NO_FALLS
        [branch] if (RINGS)
            return float4(RingAt(HullPatchMap, b) * PatchParams.y, 0);
#endif
        return 0;
    }
#ifdef HULL_PATCH_SAMPLER
    float2 whole;
    HullPatchMap.GetDimensions(whole.x, whole.y);
    return HullPatchMap.SampleLevel(HULL_PATCH_SAMPLER, (t + 0.5) / whole, 0);
#else
    float2 f = t - c;
    return lerp(lerp(HullPatchMap.Load(int3(c, 0)), HullPatchMap.Load(int3(c + int2(1, 0), 0)), f.x),
        lerp(HullPatchMap.Load(int3(c + int2(0, 1), 0)), HullPatchMap.Load(int3(c + 1, 0)), f.x), f.y);
#endif
}

#endif
