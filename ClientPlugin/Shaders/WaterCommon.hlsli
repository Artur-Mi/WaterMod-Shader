// Shared declarations of the water surface pass.
// Compiled by the game's shader registry: entry points __vertex_shader (vs_5_0) and __pixel_shader (ps_5_0).
// Slots b8/b9 are above the game's reserved b0-b7, bound straight on the device context.
#ifndef WATER_COMMON_HLSLI
#define WATER_COMMON_HLSLI

#include "WaveNoise.hlsli"

#define MAX_INSTANCES 512
#define INSTANCE_STRIDE 7
#define CHOP_WAVES 8
#define RIPPLE_LAYERS 2

cbuffer WaterGlobals : register(b8)
{
    float4x4 ViewProj;        // ViewProjectionAt0 (camera at the origin), uploaded transposed
    float4 PlanetCenterRadius; // xyz planet centre relative to camera (low precision, unused for positions), w water radius
    float4 TideDirHeight;      // xyz tide direction (planet-local = world axes), w tide height
    float4 GridParams;         // x cells per patch side, y 1/x, z the quadtree's RangeFactor (MeshDetail), w unused
    float4 SunDirAmbient;      // xyz direction towards the sun, w ambient factor
    float4 SeaColor;           // rgb sea colour (linear), w unused
    float4 SunColor;           // rgb sun radiance used for N.L shading
    float4 WaveParams;         // x wave amplitude (WaveHeight * weather), y noise units per unit of direction (Radius * WaveScale * 0.01),
                               // z noise units per metre (WaveScale * 0.01), w 1 = waves on
    // M3 (pixel shader only)
    float4 DetailParams;       // x detail wave strength, y foam amount, z debug view, w sea state scale
    float4 ShadingParams;      // x albedo scale of the sea colour, y base slope variance, z foam albedo, w detail clock (s, wraps)
    // M4 (pixel shader only)
    float4 WaterParams;        // x refraction strength, y shore soft width (m), z shore foam width (m), w caustics on
    float4 Absorption;         // rgb Beer-Lambert absorption per metre
    float4 ScatterColor;       // rgb in-scattered albedo of the water body
    // M5 (pixel shader only)
    float4 QualityParams;      // x SSR linear steps (0 = off), y SSR max ray length (m), z sub-surface glow strength, w ripple layers on
    // M6 (underwater)
    float4 CameraCell;         // xyz swell noise lattice cell at the camera's direction (int bits), w camera height above radius + tide (m)
    float4 CameraFrac;         // xyz swell noise offset of the camera from that cell, w near clip distance (m)
    float4 UnderwaterParams;
    float4 UnderwaterColor;    // rgb in-scattered colour of the water body seen from inside (linear), w grey loss of daylight with depth (per m)   // x camera side (1 all above, -1 all below, 0 test per pixel), y meniscus darkening, z volume pass on, w underwater fog density multiplier (view-ray extinction)
    float4 ChopK[CHOP_WAVES];  // xyz wave vector (rad/m, world axes), w phase at the camera (incl. time)
    float4 ChopSlope[CHOP_WAVES / 4]; // slope amplitude (A*k) of each chop wave
    float4 RippleCell[RIPPLE_LAYERS];  // xyz integer noise cell at the camera (int bits), w noise units per metre
    float4 RippleFrac[RIPPLE_LAYERS];  // xyz noise offset of the camera from that cell, w height amplitude (m)
    float4 CausticCell[RIPPLE_LAYERS]; // as RippleCell, at the caustic scale (w noise units per metre)
    float4 CausticFrac[RIPPLE_LAYERS]; // as RippleFrac, at the caustic scale
    float4 ShoreCell[3];               // world-fixed lattice cells at the camera: [0] bubbles, [1] patches/warp, [2] fine bubbles (w units per metre)
    float4 ShoreFrac[3];               // offsets of the camera from those cells; [0].w foam pulse period (s)
    // M8 (dynamic waves, rich foam): written by WaterRenderer.WriteGlobals after the detail vectors
    float4 DynParams;                  // x 1 = dynamic waves on, y foam display strength, z 1 = FoamStyle Rich, w unused
    float4 DynAxisX;                   // xyz map-x metres per metre of camera-relative offset (tangent at the camera), w unused
    float4 DynAxisY;                   // xyz map-y metres per metre, w unused
    float4 DynCascadeA[3];             // xy storage texel coordinate of the camera's foot point, z texels per metre, w texture size
    float4 DynCascadeB[3];             // xy the foot point's offset from the window centre (texels), z fade end (texels), w 1 / fade width
    float4 FoamPast;                   // xyz swell noise offset to the time of the lingering whitecaps, w that time back (s; 0 = off)
};

// Per patch, INSTANCE_STRIDE float4:
//  [0] xyz the cube face's normal (a unit axis), w cube coordinate u0 of the patch corner along u
//  [1] xyz the face's u axis, w cube coordinate v0 along v
//  [2] xyz the face's v axis, w grid step in cube coordinates (patch size / cells)
//  (all exact in float: a vertex is at n + (u0 + i * step) * u + (v0 + j * step) * v)
//  [3] xyz camera-relative point on the sphere (radius only) at the frame's anchor (double on the CPU)
//  [4] xyz the anchor's unit direction: the camera's direction from the planet centre, rounded to float
//  [5] xyz integer noise lattice cell at the anchor (int bits, read with asint)
//  [6] xyz noise offset of the anchor from that cell (0..1)
//  [3]-[6] are the same for every patch (M7 fix), so patches sharing a vertex compute it from the same bits.
cbuffer WaterInstances : register(b9)
{
    float4 Instances[MAX_INSTANCES * INSTANCE_STRIDE];
};

#include "DynamicWaves.hlsli"

struct WaterVertexOut
{
    float4 Position : SV_Position;
    float3 Normal   : TEXCOORD0;   // radial up (sphere normal)
    float3 ViewPos  : TEXCOORD1;
    float3 NoiseOffset : TEXCOORD2; // noise-space offset from NoiseCell
    nointerpolation int3 NoiseCell : TEXCOORD3;
};

// Swell height above the radius (noise only; tide added separately).
float4 SwellNoise(int3 cell, float3 offset)
{
    return WaveParams.w > 0 ? WaveNoiseGrad(cell, offset) : float4(0, 0, 0, 0);
}

// M6: depth below the water surface (m; > 0 = under water) of a point d metres from the camera (camera-relative
// world). Used for each pixel's near-plane point, so a camera at the waterline splits the screen per pixel instead
// of flipping the whole frame. The swell is evaluated with a lattice split done in double at the camera on the CPU.
float DepthBelowSurfaceNearCamera(float3 d)
{
    float3 upC = -normalize(PlanetCenterRadius.xyz);
    float along = dot(upC, d);
    float height = CameraCell.w + along;
    float3 tangent = d - upC * along;
    float swell = SwellNoise(asint(CameraCell.xyz), CameraFrac.xyz + tangent * WaveParams.z).w * WaveParams.x;
    // M8: a wake or splash ring passing the camera lifts the waterline with it.
    return swell + DynamicHeightAt(d, float3(1, 1, 1)) - height;
}

#define WATER_IOR 1.33

// Unpolarised Fresnel reflectance for light leaving the water into the air (M6); 1 beyond the critical angle.
float FresnelWaterToAir(float cosI)
{
    float sinT2 = WATER_IOR * WATER_IOR * (1 - cosI * cosI);
    if (sinT2 >= 1)
        return 1;
    float cosT = sqrt(1 - sinT2);
    float rs = (WATER_IOR * cosI - cosT) / (WATER_IOR * cosI + cosT);
    float rp = (WATER_IOR * cosT - cosI) / (WATER_IOR * cosT + cosI);
    return saturate(0.5 * (rs * rs + rp * rp));
}

#endif
