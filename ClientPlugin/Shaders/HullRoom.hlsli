// M8 step 7b (D22): the water that bursts into a room, as a surface in three dimensions. A height per place, as at the bow, cannot show a
// jet from a hole in a wall. The kernels (HullFluidCS.hlsl, K_ROOM...) make a volume of distances to the water's surface on a grid twice as
// fine as the simulation's, as the film of the prototype does (tools/fluidbox/Shaders/Look.hlsl, K_SPLAT and K_FIELD); BurstPS.hlsl
// follows each pixel's ray through it and puts what it meets into the sea's own two maps.
#ifndef HULL_ROOM_HLSLI
#define HULL_ROOM_HLSLI

#include "HullField.hlsli"

// The room with its walls and holes as one solid piece, laid out as HullDistance: less than 0 in the room and in its walls, more in the sea outside
#ifndef SHUT_REG
#define SHUT_REG t10
#endif
Texture3D<float> RoomShut : register(SHUT_REG);

// p: box metres with the swell on them
float ShutSdf(float3 p)
{
    float4 h = float4(p, 1);
    float3 q = float3(dot(FieldX, h), dot(FieldY, h), dot(FieldZ, h)), c = clamp(q, 0.5, FieldSize.xyz - 0.5);
    return RoomShut.SampleLevel(HULL_SAMPLER, c / FieldSize.xyz, 0) * HullAt0.w + length(q - c) * FieldSize.w;
}

#endif
