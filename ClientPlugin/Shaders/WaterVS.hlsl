// Water surface vertex shader: cube-sphere CDLOD patch, instanced, no vertex buffer.
// Height = the Water Mod's surface (WaterComponent.GetClosestSurfacePointFromNormalLocal):
// noise((n * R + WaveTimer) * WaveScale) * WaveHeight * weather + dot(n, TideDir) * TideHeight.
#include "WaterCommon.hlsli"

static const float2 QuadCorners[6] =
{
    float2(0, 0), float2(1, 0), float2(0, 1),
    float2(0, 1), float2(1, 0), float2(1, 1)
};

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
    float invCells = GridParams.y;
    float radius = PlanetCenterRadius.w;

    uint quad = vertexId / 6;
    float2 grid = float2(quad % (uint)cells, quad / (uint)cells) + QuadCorners[vertexId % 6];

    // Unmorphed position, only for the morph distance.
    float3 dir = normalize(i0.xyz + grid.x * invCells * i1.xyz + grid.y * invCells * i2.xyz);
    float3 approx = originRel + (dir - nodeDir) * radius;
    float morph = saturate((length(approx) - i0.w) / max(i1.w - i0.w, 1e-3));

    // CDLOD: odd grid vertices slide onto the parent's (2x coarser) grid.
    grid -= frac(grid * 0.5) * 2.0 * morph;
    dir = normalize(i0.xyz + grid.x * invCells * i1.xyz + grid.y * invCells * i2.xyz);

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
