// Water surface vertex shader: cube-sphere CDLOD patch, instanced, no vertex buffer.
// Height = the Water Mod's surface (WaterComponent.GetClosestSurfacePointFromNormalLocal):
// noise((n * R + WaveTimer) * WaveScale) * WaveHeight * weather + dot(n, TideDir) * TideHeight.
#include "WaterCommon.hlsli"


WaterVertexOut __vertex_shader(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    uint b = instanceId * INSTANCE_STRIDE;
    float4 i0 = Instances[b + 0];
    float4 i1 = Instances[b + 1];
    float4 i2 = Instances[b + 2];
    float3 originRel = Instances[b + 3].xyz;
    float3 nodeDir = Instances[b + 4].xyz;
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
    float3 approx = originRel + (dir - nodeDir) * radius;

    // CDLOD morph window (see OceanQuadtree.RangeFactor), from this level's patch edge at this vertex: the
    // cube-sphere's stretch at the point times the patch size. A function of the vertex alone, so neighbours of the
    // same level agree; quantised to 1/256 so the tiny difference in their distances (rounding) cannot split them.
    float2 ab2 = ab * ab;
    float p2 = 1 + ab2.x + ab2.y;
    float edge = radius * step * cells * sqrt(1 + max(ab2.x, ab2.y)) / p2;
    float morphStart = (rangeFactor + 1.8) * edge;
    float morphEnd = max(1.9 * rangeFactor * edge, morphStart + 1e-3);
    float morph = saturate((length(approx) - morphStart) / (morphEnd - morphStart));
    morph = round(morph * 256) / 256;

    // Odd grid vertices slide onto the parent's (2x coarser) grid: exact at morph 0 and 1.
    ab -= frac(grid * 0.5) * 2.0 * morph * step;
    dir = normalize(faceN + ab.x * faceU + ab.y * faceV);

    // Noise point relative to the patch centre's lattice cell: small floats only.
    float3 noiseOffset = cellOffset + (dir - nodeDir) * WaveParams.y;
    float swell = SwellNoise(cell, noiseOffset).w * WaveParams.x;
    float height = swell + dot(dir, TideDirHeight.xyz) * TideDirHeight.w;

    // Offsets from the patch centre keep the numbers small near the camera.
    float3 pos = originRel + (dir - nodeDir) * radius + dir * height;

    WaterVertexOut o;
    o.Position = mul(float4(pos, 1), ViewProj);
    o.Normal = dir;
    o.ViewPos = pos;
    o.NoiseOffset = noiseOffset;
    o.NoiseCell = cell;
    return o;
}
