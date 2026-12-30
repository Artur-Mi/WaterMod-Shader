// M8 step 6: a bubble's share of a pixel, added up in a small target (HullBubblesVS.hlsl: a quarter of the picture a side, SINGLE: half): how much,
// that times its depth, times the sun's light on it, times the sky's. WaterPS.hlsl with WATER_BUBBLES lights the sum.
#include <Frame.hlsli>
#include "HullField.hlsli"

Texture2D<float2> SpraySprite : register(t8);       // the spray's pictures: drops (here single bubbles) and mist (here a puff of fine ones)
Texture2D<float> MainDepth : register(t22);

float4 __pixel_shader(float4 position : SV_Position, float2 uv : TEXCOORD0, float2 corner : TEXCOORD1, nointerpolation float2 seed : TEXCOORD2, nointerpolation float3 amount : TEXCOORD3) : SV_Target0
{
    float round_ = 1 - dot(corner, corner);
    clip(round_);
#ifdef SINGLE
    const float pixels = 2, thick = 0.12;
#else
    const float pixels = 4, thick = 0.5;
#endif
    float hw = MainDepth.Load(int3(min(position.xy * pixels, frame_.Screen.resolution - 1), 0));
    float soft = saturate(((hw <= 0 ? 1e7 : compute_depth(hw)) - position.w) / thick + 0.3);
    clip(soft - 0.001);
    float2 at = (seed + 0.02 + 0.96 * uv) / 4;
#ifdef SINGLE
    // Two handfuls in one. A bubble glints, also in the shade of others
    float2 again = (3 - seed + 0.02 + 0.96 * uv.yx) / 4;
    float a = SpraySprite.SampleBias(LinearSampler, at, -1.2).x + SpraySprite.SampleBias(LinearSampler, again, -1.2).x;
    a = saturate(a * 1.6 - 0.12) * amount.x * soft * 1.2;
    float2 lit = 0.4 + 0.9 * amount.yz;
    lit.x *= amount.y > 0 ? amount.y / amount.z : 0;
#else
    // Each puff is brighter on top: together they make the heaps and hollows of a cloud
    float a = SpraySprite.Sample(LinearSampler, at).y * amount.x * 0.27 * saturate(round_ * 2) * soft;
    float2 lit = amount.yz * (0.72 + 0.5 * corner.y);
#endif
    return float4(a, a * position.w, a * lit);
}
