// M8 step 7: a drop's share of a pixel, added up in a target of half the picture's size: how much, that times the depth, times the sun's light on it.
#include <Frame.hlsli>
#include "HullField.hlsli"

Texture2D<float2> SpraySprite : register(t8);       // 4 x 4 pictures; r: drops, g: mist (Render/SpraySprite.cs)
Texture2D<float> MainDepth : register(t22);

float4 __pixel_shader(float4 position : SV_Position, float2 uv : TEXCOORD0, nointerpolation float2 seed : TEXCOORD1, nointerpolation float3 amount : TEXCOORD2) : SV_Target0
{
    float hw = MainDepth.Load(int3(min(position.xy * 2, frame_.Screen.resolution - 1), 0));
    float behind = hw <= 0 ? 1e7 : compute_depth(hw);
    float soft = saturate((behind - position.w) / 0.25 + 0.4);
    clip(soft - 0.001);
    // Finer cells: more drops, each with less water
#ifdef SPLASH
    const float share = 1;
#else
    float share = min(2, pow(BoxSize.y / 0.5, 3));
#endif
    // At half the picture's size the mip levels blur the drops into smoke: take finer ones, and only what stands out as a drop
    float2 at = (seed + 0.02 + 0.96 * uv) / 4;
    float drops = SpraySprite.SampleBias(LinearSampler, at, -1.5).x, mist = SpraySprite.Sample(LinearSampler, at).y;
    drops = saturate(drops * 1.5 - 0.12);
    float a = dot(float2(drops * 1.6, mist * 0.05 * 1.5), amount.xy) * (0.55 * share) * soft;
    return float4(a, a * position.w, a * amount.z, 0);
}
