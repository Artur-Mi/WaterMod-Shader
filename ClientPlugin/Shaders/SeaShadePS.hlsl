// The shade in the water: what shines out of the sea comes from metres below its surface, and how much sun gets there is worked out here, for each
// 8 x 8 pixels of the sea seen from above, between its two steps. A ship's shade stands in the water, from its outline on the surface to the one
// on the seabed, and gets paler with the depth. WaterPS.hlsl asked five places for each pixel, always the same five: each of them drew the ship's
// outline once more, beside its shadow. Here there is time for many, and what is left of their edges goes when the sea reads this between its texels.
#include <Frame.hlsli>
#include <Shadows/Csm.hlsli>
#include "WaterCommon.hlsli"
#include "SunBeside.hlsli"

Texture2D<float> SeaDepth : register(t4);           // SeaPlacePS.hlsl
Texture2D<float> SceneDepth : register(t21);        // before the sea; when SeaColor.w is 2, what SEA_BEHIND made of it
Texture2D<float4> SeaSwell : register(t22);

static const uint Looks = 12;
static const int2 Spots[5] = { int2(3, 3), int2(6, 5), int2(1, 6), int2(7, 0), int2(0, 1) };

#ifdef SEA_BEHIND
// The opaque sea of the Low preset has no copy of the scene's depth. This keeps one texel of it for each square, before the sea is drawn over it: without
// any the looks went on below the seabed, and shallow water lay in the seabed's own shade. The farthest, as the nearest may be a hull's.
float __pixel_shader(float4 position : SV_Position) : SV_Target0
{
    int2 size;
    SceneDepth.GetDimensions(size.x, size.y);
    float behind = 1;
    [unroll] for (uint i = 0; i < 5; i++)
        behind = min(behind, SceneDepth.Load(int3(min((int2)position.xy * SHADE_CELL + Spots[i], size - 1), 0)));
    return behind;
}
#else
float2 __pixel_shader(float4 position : SV_Position) : SV_Target0
{
    int2 pixel = 0;
    float depth = 0;
    [loop] for (uint i = 0; i < 5 && depth <= 0; i++)       // at a hull only some of the pixels are sea
    {
        pixel = (int2)position.xy * SHADE_CELL + Spots[i];
        depth = SeaDepth.Load(int3(pixel, 0));
    }
    if (depth <= 0 || SeaSwell.Load(int3(pixel, 0)).w > 8)      // none, or the water of a room (ROOM_WATER in DryRooms.hlsli): that has a light of its own
        return 0;
    float3 ray = view_to_world(compute_screen_ray((pixel + 0.5) / frame_.Screen.resolution)), P = ray * depth;
    float dist = length(P);
    float3 V = -P / dist, up = normalize(P - PlanetCenterRadius.xyz), toSun = -frame_.Light.directionalLightVec;
    if (dot(toSun, up) <= 0)
        return 1;
    float hw = SceneDepth.Load(int3(SeaColor.w > 1 ? (int2)position.xy : pixel, 0));
    float path = hw <= 0 ? 1e4 : max(compute_depth(hw) - depth, 0) * dist / depth;
    float seen = 3 / (Absorption.r + Absorption.g + Absorption.b);          // m, the mean way of the light in this water

    int map = max(CalculateCascadeIndexFromSplitInternal(dist, P) - 1, 0);
    [loop] while (map < csm_.CascadeCount - 1 && !IsValid(map))
        map++;
    // Along the view, by how much of the light comes from there; and sideways, out of the lit water around: right beside a hull the way down stays
    // in its shade, and the strip along the waterline was nearly black
    float3 away = normalize(up * dot(toSun, up) - toSun + V * 1e-3), side = cross(away, up);
    float along = 0, around = 0, r = 1.3 * min(seen, 8);
    // Most of the sea is all lit, and the sea behind a hill all dark: then the first looks agree, spread over the whole reach, and are enough
    uint looks = 0;
    float dark = 6 * frame_.Light.shadowFadeout + 0.01;         // what six looks without any sun add up to
    [loop] while (looks < Looks && (looks != 3 || (along + around > dark && along + around < 6)))
    {
        uint k = (looks * 5 + 11) % Looks;
        looks++;
        float share = (k + 0.5) / Looks, s, c;
        sincos(2.4 * k, s, c);
        along += SunShadowBeside(P - V * min(-log(1 - share) * seen, share * path), map);
        around += SunShadowBeside(P + (away * c + side * s) * (r * sqrt(share)), map);
    }
    return float2(1 - (1 - along / looks) * (1 - 0.6 * around / looks), 1);
}
#endif
