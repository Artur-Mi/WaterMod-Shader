// Water surface pixel shader: flat sea colour, N.L sun shading with the analytic swell normal.
#include "WaterCommon.hlsli"

float4 __pixel_shader(WaterVertexOut input) : SV_Target0
{
    float3 up = normalize(input.Normal);

    // Height gradient in metres per metre: d noise / d p * (noise units per metre) * amplitude.
    float3 grad = SwellNoise(input.NoiseCell, input.NoiseOffset).xyz * (WaveParams.z * WaveParams.x);
    float3 tangentGrad = grad - dot(grad, up) * up;
    float3 n = normalize(up - tangentGrad);

    float ndotl = saturate(dot(n, SunDirAmbient.xyz));
    float3 color = SeaColor.rgb * (SunColor.rgb * ndotl + SunDirAmbient.w);
    return float4(color, 1);
}
