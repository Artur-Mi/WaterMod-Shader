// M8 step 7b (D22): the far sides of the box around the room that water bursts into. BurstPS.hlsl looks for the water in it.
#include "WaterCommon.hlsli"

struct BurstVertexOut
{
    float4 Position : SV_Position;
    float3 ViewPos : TEXCOORD0;
    nointerpolation float3 Outward : TEXCOORD1;
};

BurstVertexOut __vertex_shader(uint vertexId : SV_VertexID)
{
    static const float2 corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
    uint side = vertexId / 6, axis = side / 2;
    float2 c = corners[vertexId % 6]; float s = side & 1 ? 1 : -1;
    float3 at = axis == 0 ? float3(s, c.x, c.y) : axis == 1 ? float3(c.x, s, c.y) : float3(c.x, c.y, s);
    float3 out_ = axis == 0 ? float3(s, 0, 0) : axis == 1 ? float3(0, s, 0) : float3(0, 0, s);
    float3 p = lerp(RoomLow.xyz, RoomHigh.xyz, at * 0.5 + 0.5);
    p.y += RoomLow.w;
    BurstVertexOut o;
    o.ViewPos = BoxAxisX.xyz * (p.x - BoxAxisX.w) + BoxAxisY.xyz * (p.y - BoxAxisY.w) + BoxAxisZ.xyz * (p.z - BoxAxisZ.w);
    o.Outward = BoxAxisX.xyz * out_.x + BoxAxisY.xyz * out_.y + BoxAxisZ.xyz * out_.z;
    o.Position = mul(float4(o.ViewPos, 1), ViewProj);
    return o;
}
