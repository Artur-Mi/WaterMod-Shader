// Shared declarations of the water surface pass (M1).
// Compiled by the game's shader registry: entry points __vertex_shader (vs_5_0) and __pixel_shader (ps_5_0).
// Slots b8/b9 are above the game's reserved b0-b7, bound straight on the device context.
#ifndef WATER_COMMON_HLSLI
#define WATER_COMMON_HLSLI

#define MAX_INSTANCES 512

cbuffer WaterGlobals : register(b8)
{
    float4x4 ViewProj;        // ViewProjectionAt0 (camera at the origin), uploaded transposed
    float4 PlanetCenterRadius; // xyz planet centre relative to camera (low precision, unused for positions), w water radius
    float4 TideDirHeight;      // xyz tide direction (planet-local = world axes), w tide height
    float4 GridParams;         // x cells per patch side, y 1/x
    float4 SunDirAmbient;      // xyz direction towards the sun, w ambient factor
    float4 SeaColor;           // rgb sea colour (linear), w unused
    float4 SunColor;           // rgb sun radiance used for N.L shading
};

// Per patch, 5 float4:
//  [0] xyz cube-space corner (u0,v0) of the patch, w morph start distance
//  [1] xyz cube-space edge along u (full patch size), w morph end distance
//  [2] xyz cube-space edge along v, w unused
//  [3] xyz camera-relative surface point of the patch centre (computed in double on the CPU)
//  [4] xyz unit direction of the patch centre
cbuffer WaterInstances : register(b9)
{
    float4 Instances[MAX_INSTANCES * 5];
};

struct WaterVertexOut
{
    float4 Position : SV_Position;
    float3 Normal   : TEXCOORD0;
    float3 ViewPos  : TEXCOORD1;
};

#endif
