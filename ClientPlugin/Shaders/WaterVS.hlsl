// Water surface vertex shader (M1): cube-sphere CDLOD patch, instanced, no vertex buffer.
#include "WaterCommon.hlsli"

static const float2 QuadCorners[6] =
{
    float2(0, 0), float2(1, 0), float2(0, 1),
    float2(0, 1), float2(1, 0), float2(1, 1)
};

float WaterHeight(float3 dir)
{
    // M1: sphere at the water radius plus tide (WaterComponent.GetClosestSurfacePointFromNormalLocal
    // without waves). Returned relative to the radius, to keep the float math small.
    return dot(dir, TideDirHeight.xyz) * TideDirHeight.w;
}

WaterVertexOut __vertex_shader(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    float4 i0 = Instances[instanceId * 5 + 0];
    float4 i1 = Instances[instanceId * 5 + 1];
    float4 i2 = Instances[instanceId * 5 + 2];
    float3 originRel = Instances[instanceId * 5 + 3].xyz;
    float3 nodeDir = Instances[instanceId * 5 + 4].xyz;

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

    // Offsets from the patch centre keep the numbers small near the camera.
    float3 pos = originRel + (dir - nodeDir) * radius + dir * WaterHeight(dir) - nodeDir * WaterHeight(nodeDir);

    WaterVertexOut o;
    o.Position = mul(float4(pos, 1), ViewProj);
    o.Normal = dir;
    o.ViewPos = pos;
    return o;
}
