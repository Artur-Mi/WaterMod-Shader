// M8 step 7: spray. The kernels (HullFluidCS.hlsl, K_SPRAYLIST) put every drop in the air, and water that left the surface, into
// one list after a step; HullSprayVS/PS.hlsl draw a textured quad for each at half the picture's size, and WaterPS.hlsl with
// WATER_SPRAY lights the sum. The look is the prototype's (tools/fluidbox/Shaders/Look.hlsl, SPRAYQUADS).
#ifndef HULL_SPRAY_HLSLI
#define HULL_SPRAY_HLSLI

#include "HullField.hlsli"

#define SPRAY_MOST 16384
#define SPRAY_STEP (1.0 / 30)       // s between two lists

// Box metres with the swell on them (y from the box's floor), m/s against the ship; 36 bytes
struct Drop { float3 Pos; float Strength; float3 Vel; float Size; float Mist; };

// Where a drop is in this frame, from the camera (m, world axes): the sea shows the time between the last two steps
float3 SprayPoint(Drop d)
{
    float3 p = d.Pos + d.Vel * ((PatchParams.x - 1) * SPRAY_STEP);
    return BoxAxisX.xyz * (p.x - BoxAxisX.w) + BoxAxisY.xyz * (p.y - BoxAxisY.w) + BoxAxisZ.xyz * (p.z - BoxAxisZ.w);
}
float3 SprayWay(Drop d) { return BoxAxisX.xyz * d.Vel.x + BoxAxisY.xyz * d.Vel.y + BoxAxisZ.xyz * d.Vel.z; }

#endif
