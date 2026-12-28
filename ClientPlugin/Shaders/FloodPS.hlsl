// M8 step 7b: where the water of a flooding room is on the screen, into the same two maps as the sea's first step (SeaPlacePS.hlsl). WaterPS.hlsl
// lights it with the sea.
#include "WaterCommon.hlsli"
#include "DryRooms.hlsli"

struct FloodVertexOut               // FloodVS.hlsl
{
    float4 Position : SV_Position;
    float3 ViewPos : TEXCOORD0;
    nointerpolation float3 Room : TEXCOORD1;
    nointerpolation float3 Inlet : TEXCOORD2;
};

struct SeaPlace
{
    float Depth : SV_Target0;
    float4 Swell : SV_Target1;
};

SeaPlace __pixel_shader(FloodVertexOut input, bool below : SV_IsFrontFace)
{
    uint g = (uint)(input.Room.x + 0.5), number = (uint)(input.Room.y + 0.5);
    // Asked 2 cm under the surface: the room's own cells, and those of its walls, in which it ends
    float3 up = DryUp[g].xyz / dot(DryUp[g].xyz, DryUp[g].xyz);         // a metre up, in cells / a cell's edge squared
    if (DryNumber(g, (int3)floor(DryPoint(g, input.ViewPos) - 0.02 * up)) != number)
        discard;
    float3 off = input.ViewPos - input.Inlet;
    SeaPlace o;
    o.Depth = below ? -input.Position.w : input.Position.w;
    // Most stirred up where the water comes in
    o.Swell = float4(input.Room.z * (0.3 + 0.7 * exp(-dot(off, off) / 14)), 0, g, ROOM_WATER);
    return o;
}
