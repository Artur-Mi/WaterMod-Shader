// M8 step 7: a drop's share of a pixel, added up in a target of half the picture's size: how much, and that times the depth.
#include <Frame.hlsli>
#include "HullField.hlsli"

Texture2D<float2> SpraySprite : register(t8);       // 4 x 4 pictures; r: drops, g: mist (Render/SpraySprite.cs)
Texture2D<float> MainDepth : register(t22);

float2 __pixel_shader(float4 position : SV_Position, float2 uv : TEXCOORD0, nointerpolation float2 seed : TEXCOORD1, nointerpolation float2 amount : TEXCOORD2) : SV_Target0
{
    float hw = MainDepth.Load(int3(min(position.xy * 2, frame_.Screen.resolution - 1), 0));
    float behind = hw <= 0 ? 1e7 : compute_depth(hw);
    float soft = saturate((behind - position.w) / 0.25 + 0.4);
    clip(soft - 0.001);
    // Finer cells: more drops, each with less water
    float share = min(2, pow(BoxSize.y / 0.5, 3));
    float2 t = SpraySprite.Sample(LinearSampler, (seed + 0.02 + 0.96 * uv) / 4);
    float a = dot(t * float2(1.6, 0.05 * 3.0), amount) * (0.55 * share) * soft;
    return float2(a, a * position.w);
}
