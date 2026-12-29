// M8 step 7b: where the water of a flooding room meets the sea, or the water of the next room, in a hole of a wall. A room's water has one level, the
// sea has its waves, and a room that fills stands far lower: without this the sea ended in the hole as if cut with a knife, over a dark gap.
// In the hole the room's water is as high as what is behind it, and from there it runs into the room's own.
#ifndef ROOM_MOUTH_HLSLI
#define ROOM_MOUTH_HLSLI

#include "WaterCommon.hlsli"
#define ROOM_MOUTHS 8           // FloodLay.Mouths
#define MOUTH_ROWS 3            // FloodLay.MouthRows, which says what is in them

struct RoomMouth
{
    float3 At, Along, In;       // the hole's middle (m from the camera), along it and into the room (length 1, level)
    float Half, Reach;          // from its middle to its side, how far the slope goes (m)
    float High, Low, There;     // its top and its sill over the room's level, and what is behind it (m, 1e9: the sea)
};

RoomMouth MouthOf(float4 a, float4 b, float4 c)
{
    RoomMouth m;
    m.At = a.xyz; m.High = a.w;
    m.Half = max(length(b.xyz), 1e-3); m.Along = b.xyz / m.Half; m.Low = b.w;
    m.Reach = max(length(c.xyz), 1e-3); m.In = c.xyz / m.Reach; m.There = c.w;
    return m;
}

// How high the water stands in the hole over the room's level, at a point of its middle line, x from the middle (m). level: that point's height over the
// room's level
float MouthHeight(RoomMouth m, float x, float level)
{
    float3 p = m.At + m.Along * x;
    float there = m.There < 1e8 ? m.There : DepthUnderSea(p) + level;
    // Not through the wall over the hole, nor less than its sill; as it begins to come over that, little by little
    return clamp(there, m.Low, max(m.High, 0)) * (m.Low > 0 ? saturate((there - m.Low) / 0.15) : 1);
}

// How far a point is from the hole on the level, on the room's side of it (m). Along the wall it counts more: the water runs in, not sideways
float FromMouth(RoomMouth m, float3 p, out float x)
{
    float3 off = p - m.At;
    x = dot(off, m.Along);
    float beside = max(abs(x) - m.Half, 0) * 2.5, into = max(dot(off, m.In), 0);
    x = clamp(x, -m.Half, m.Half);
    return sqrt(beside * beside + into * into);
}

#endif
