// M8 step 7b: what FloodVS.hlsl hands to FloodPS.hlsl, and the height of a flooding room's water beside its holes
#ifndef FLOOD_MOUTHS_HLSLI
#define FLOOD_MOUTHS_HLSLI

#include "RoomMouth.hlsli"
#define FLOOD_MOST 16           // FloodLay.Most
#define FLOOD_MOUTHS 32         // FloodLay.MostMouths

// The pixels have the dry rooms at b11, and read the holes themselves: handed on from the vertices they cost four times as much
cbuffer FloodSquares : register(FLOOD_REG)
{
    // Four per room, metres from the camera, world axes: xyz its middle, w how stirred up it is; two sides from there, w the grid and the room's
    // number in it; xyz where the water comes in, w its first hole and, times 64, how many
    float4 Squares[FLOOD_MOST * 4];
    float4 Holes[FLOOD_MOUTHS * MOUTH_ROWS];        // RoomMouth.hlsli
};

struct FloodVertexOut
{
    float4 Position : SV_Position;
    float3 ViewPos : TEXCOORD0;
    float4 Slope : TEXCOORD1;                       // up the water, level; w: how high it is over the room's level
    nointerpolation float3 Up : TEXCOORD2;
    nointerpolation uint2 Room : TEXCOORD3;         // which of Squares; 1: of the patch at a hole
};

uint FirstHole(uint room) { return (uint)(Squares[4 * room + 3].w + 0.5) % 64; }
uint HoleCount(uint room) { return (uint)(Squares[4 * room + 3].w + 0.5) / 64; }
RoomMouth HoleOf(uint i) { return MouthOf(Holes[i * MOUTH_ROWS], Holes[i * MOUTH_ROWS + 1], Holes[i * MOUTH_ROWS + 2]); }

// Is p, a point of the room's level, where the patch of one of its holes is drawn?
bool AtMouth(uint room, float3 p)
{
    uint first = FirstHole(room), end = first + HoleCount(room);
    [loop] for (uint i = first; i < end; i++)
    {
        RoomMouth m = HoleOf(i);
        float x;
        [branch] if (FromMouth(m, p, x) < m.Reach)
            return true;
    }
    return false;
}

// How high the water is over the room's level at p, a point of that level
float RoomRise(uint room, float3 up, float3 p)
{
    float most = 0;
    uint first = FirstHole(room), end = first + HoleCount(room);
    [loop] for (uint i = first; i < end; i++)
    {
        RoomMouth m = HoleOf(i);
        float x, share = 1 - smoothstep(0, 1, FromMouth(m, p, x) / m.Reach);
        [branch] if (share > 0)
        {
            float rise = MouthHeight(m, x, dot(m.At + m.Along * x - Squares[4 * room].xyz, up)) * share;
            most = abs(rise) > abs(most) ? rise : most;
        }
    }
    return most;
}

#endif
