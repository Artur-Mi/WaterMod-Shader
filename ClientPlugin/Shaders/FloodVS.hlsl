// M8 step 7b: the water in the flooding rooms of ships and bases, a level square each (Render/FloodSurfaces.cs). FloodPS.hlsl keeps of it what
// lies in the room.
#include "WaterCommon.hlsli"
#define FLOOD_MOST 16           // FloodSurfaces.Most

cbuffer FloodSquares : register(b11)
{
    // Four per room, metres from the camera, world axes: xyz its middle, w how stirred up it is; two sides from there, w the grid and the room's
    // number in it; xyz where the water comes in
    float4 Squares[FLOOD_MOST * 4];
};

struct FloodVertexOut
{
    float4 Position : SV_Position;
    float3 ViewPos : TEXCOORD0;
    nointerpolation float3 Room : TEXCOORD1;        // grid, number, churn
    nointerpolation float3 Inlet : TEXCOORD2;
};

FloodVertexOut __vertex_shader(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    // Counter-clockwise from above, as the sea's own triangles: Squares' sides and up make a right-handed system
    static const float2 corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
    float2 c = corners[vertexId];
    float4 middle = Squares[4 * instanceId], u = Squares[4 * instanceId + 1], v = Squares[4 * instanceId + 2];
    FloodVertexOut o;
    o.ViewPos = middle.xyz + u.xyz * c.x + v.xyz * c.y;
    o.Position = mul(float4(o.ViewPos, 1), ViewProj);
    o.Room = float3(u.w, v.w, middle.w);
    o.Inlet = Squares[4 * instanceId + 3].xyz;
    return o;
}
