// Water surface pixel shader (M1): flat sea colour with simple N.L sun shading.
#include "WaterCommon.hlsli"

float4 __pixel_shader(WaterVertexOut input) : SV_Target0
{
    float3 n = normalize(input.Normal);
    float ndotl = saturate(dot(n, SunDirAmbient.xyz));
    float3 color = SeaColor.rgb * (SunColor.rgb * ndotl + SunDirAmbient.w);
    return float4(color, 1);
}
