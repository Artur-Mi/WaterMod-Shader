// The air over the whole sky as one sees it, for the sea to mirror: the game's own atmosphere shader, run once for every direction
// above the horizon. The game's sky maps will not do: what is within 130 m of the camera covers the sky in them, so out of a room or a
// cockpit the sea mirrored black, and they hold the air weaker and greyer than one sees it.
// Read by SeaAir.hlsli. The alpha of the first three texels holds the light of the sky on the water, at the strength of the game's maps.

// The game's function gives up on a direction with these two, which a compute shader does not know
#define discard return 0
#define clip(x)
#include <Transparent/Atmosphere/AtmosphereCommon.hlsli>
#undef discard
#undef clip
#define SEA_AIR_MAP
#include "SeaAir.hlsli"

TextureCube<float4> Skybox : register(t10);
RWTexture2D<float4> AirMap : register(u0);

// Behind the game's AtmosphereConstants (144 bytes) in the same buffer
cbuffer SeaAirConstants : register(b2)
{
    float4 AirUp : packoffset(c9);      // xyz up at the camera, w steps along a ray, as the game's own pass takes
    float4 AirDim : packoffset(c10);    // the air in the game's maps: x how much of this strength, y grey mixed in
};

float3 AirIn(float3 d)
{
    // 1e7 m on: the function stops where the air ends
    return max(ComputeAtmosphere(-d, d * 1e7, frame_.Light.directionalLightVec, 1e7, 0, (int)AirUp.w).rgb, 0);
}

float3 SkyboxIn(float3 d)
{
    float3 v = mul(float4(d, 0), frame_.Environment.background_orientation).xyz;
    v.z *= -1;
    uint w, h, levels;
    Skybox.GetDimensions(0, w, h, levels);
    return Skybox.SampleLevel(TextureSampler, v, max(log2((float)w) - 2, 0)).rgb;
}

// What level water gathers from the whole sky, as the last level of the game's maps, with no ship in the way. The skybox as strong as one
// sees it: the maps hold it 5 times stronger, and the sea glowed blue at night.
float3 LightFromSky()
{
    float3 x, y, sum = 0;
    SeaAirAxes(AirUp.xyz, x, y);
    for (uint i = 0; i < 64; i++)
    {
        float r2 = (i + 0.5) / 64, a = i * 2.39996323;       // even over the disc: weighted by the cosine
        float3 d = (x * cos(a) + y * sin(a)) * sqrt(r2) + AirUp.xyz * sqrt(1 - r2);
        float3 air = AirIn(d);
        sum += lerp(air, ToGrayScale(air), AirDim.y) * AirDim.x + SkyboxIn(d) * frame_.Light.skyboxBrightness;
    }
    return sum / 64;
}

[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    float light = 0;
    [branch] if (id.y == 0 && id.x < 3)
        light = LightFromSky()[id.x];
    AirMap[id.xy] = float4(min(AirIn(SeaAirDirection((id.xy + 0.5) / SEA_AIR_SIZE, AirUp.xyz)), 1000), light);
}
