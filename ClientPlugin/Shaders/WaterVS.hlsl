// Water surface vertex shader: cube-sphere CDLOD patch, instanced, no vertex buffer.
// Height = the Water Mod's surface (WaterComponent.GetClosestSurfacePointFromNormalLocal):
// noise((n * R + WaveTimer) * WaveScale) * WaveHeight * weather + dot(n, TideDir) * TideHeight.
// M8: the game's wrap sampler at s3, for the dynamic-wave cascades (WaterRenderer.Begin binds it on the vertex stage).
SamplerState DynWaveSamplerVS : register(s3);
#define DYN_SAMPLER DynWaveSamplerVS
#include "WaterCommon.hlsli"


WaterVertexOut __vertex_shader(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    uint b = instanceId * INSTANCE_STRIDE;
    float4 i0 = Instances[b + 0];
    float4 i1 = Instances[b + 1];
    float4 i2 = Instances[b + 2];
    float3 originRel = Instances[b + 3].xyz;
    float3 anchorDir = Instances[b + 4].xyz;    // the same for every patch (OceanQuadtree.Select)
    int3 cell = asint(Instances[b + 5].xyz);
    float3 cellOffset = Instances[b + 6].xyz;

    float cells = GridParams.x;
    float rangeFactor = GridParams.z;
    float radius = PlanetCenterRadius.w;
    float3 faceN = i0.xyz, faceU = i1.xyz, faceV = i2.xyz;
    float step = i2.w;

    // Indexed draw (M5): the vertex id is the grid point, (cells + 1)^2 per patch, shared by its quads.
    uint row = (uint)cells + 1;
    float2 grid = float2(vertexId % row, vertexId / row);

    // Cube coordinates of the grid point: exact in float, so two patches sharing an edge vertex compute the same
    // bits for it, and so does everything below that depends only on them (M7 fix).
    float2 ab = float2(i0.w, i1.w) + grid * step;
    float3 dir = normalize(faceN + ab.x * faceU + ab.y * faceV);

    // CDLOD morph window (see OceanQuadtree.RangeFactor), from this level's patch edge at this vertex: the
    // cube-sphere's stretch at the point times the patch size. Everything here is a function of the vertex's bits and
    // per-frame constants only, so every patch sharing the vertex gets the same morph: the distance is taken from the
    // planet centre (a few mm of rounding, the same for all), not from the patch's own origin.
    float2 ab2 = ab * ab;
    float p2 = 1 + ab2.x + ab2.y;
    float edge = radius * step * cells * sqrt(1 + max(ab2.x, ab2.y)) / p2;
    float morphStart = (rangeFactor + 1.8) * edge;
    float morphEnd = max(1.9 * rangeFactor * edge, morphStart + 1e-3);
    float morph = saturate((length(dir * radius + PlanetCenterRadius.xyz) - morphStart) / (morphEnd - morphStart));

    // Odd grid vertices slide onto the parent's (2x coarser) grid, towards the face's centre lines (smaller |a|, |b|):
    // two faces meeting at a cube edge can number that edge in opposite directions, and sliding "down" the grid there
    // moved a shared vertex two ways (M7 fix). Odd vertices never sit on a centre line; exact at morph 0 and 1.
    ab -= sign(ab) * frac(grid * 0.5) * 2.0 * morph * step;
    dir = normalize(faceN + ab.x * faceU + ab.y * faceV);

    // Noise point relative to the anchor's lattice cell: small floats near the camera.
    float3 noiseOffset = cellOffset + (dir - anchorDir) * WaveParams.y;
    float swell = SwellNoise(cell, noiseOffset).w * WaveParams.x;
    float height = swell + dot(dir, TideDirHeight.xyz) * TideDirHeight.w;

    // Offsets from the anchor (the camera's direction) keep the numbers small near the camera; one anchor for all
    // patches gives a shared vertex the same bits in each (M7 fix).
    float3 pos = originRel + (dir - anchorDir) * radius + dir * height;

    // M8: dynamic waves (wakes, splash rings) where the mesh is fine enough for them: a cascade moves the vertex fully up
    // to a vertex spacing of 2 of its texels and not at all from 4. Finer detail stays in the pixel shader's normals.
    float spacing = edge / cells;
    float3 texel = 1 / float3(DynCascadeA[0].z, DynCascadeA[1].z, DynCascadeA[2].z);
    pos += dir * DynamicHeightAt(pos, saturate(2 - spacing / (2 * texel)));

    WaterVertexOut o;
    o.Position = mul(float4(pos, 1), ViewProj);
    o.Normal = dir;
    o.ViewPos = pos;
    o.NoiseOffset = noiseOffset;
    o.NoiseCell = cell;
    return o;
}
