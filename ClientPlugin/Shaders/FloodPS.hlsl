// M8 step 7b: where the water of a flooding room is on the screen, into the same two maps as the sea's first step (SeaPlacePS.hlsl). WaterPS.hlsl
// lights it with the sea.
#define FLOOD_REG b13
#include "FloodMouths.hlsli"
#include "DryRooms.hlsli"

struct SeaPlace
{
    float Depth : SV_Target0;
    float4 Swell : SV_Target1;
};

SeaPlace __pixel_shader(FloodVertexOut input, bool below : SV_IsFrontFace)
{
    uint room = input.Room.x, g = (uint)(Squares[4 * room + 1].w + 0.5), number = (uint)(Squares[4 * room + 2].w + 0.5);
    // Asked 2 cm under the surface: the room's own cells, and those of its walls, in which it ends
    float3 up = DryUp[g].xyz / dot(DryUp[g].xyz, DryUp[g].xyz);         // a metre up, in cells / a cell's edge squared
    if (DryNumber(g, (int3)floor(DryPoint(g, input.ViewPos) - 0.02 * up)) != number)
        discard;
    // The level square ends where a hole's patch begins, which bends away from it
    [branch] if (input.Room.y == 0)
        if (AtMouth(room, input.ViewPos))
            discard;
    float3 off = input.ViewPos - Squares[4 * room + 3].xyz, s, t;
    LevelAxes(g, input.Up, s, t);
    SeaPlace o;
    o.Depth = below ? -input.Position.w : input.Position.w;
    // Most stirred up where the water comes in, and where it runs down from a hole
    float churn = Squares[4 * room].w * (0.3 + 0.7 * exp(-dot(off, off) / 14));
    churn = max(churn, 0.8 * smoothstep(0.35, 0.9, length(input.Slope.xyz)));
    o.Swell = float4(dot(input.Slope.xyz, s), dot(input.Slope.xyz, t), g + 0.9 * churn, ROOM_WATER + clamp(input.Slope.w, 0, 7));
    return o;
}
