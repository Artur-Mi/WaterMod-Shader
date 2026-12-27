// The height patch (and with FOAM_TEST the foam map) as the sea's shaders look it up, at points from the camera in world axes (command "field", PatchCheck.cs).
#include "HullPatch.hlsli"
#include "HullFoam.hlsli"
StructuredBuffer<float4> Points : register(t0);
RWStructuredBuffer<float4> Answers : register(u0);      // height; slope as a vector in world axes

[numthreads(64, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    uint n, stride;
    Points.GetDimensions(n, stride);
    if (id.x >= n) return;
#if defined(FOAM_TEST)
    float2 t = HullFoamTexel(Points[id.x].xyz);
    Answers[2 * id.x] = float4(HullFoamAt(t), t * FOAM_TEXEL + FoamParams.yz);
    Answers[2 * id.x + 1] = 0;
    return;
#endif
    float4 h = HullPatchAt(Points[id.x].xyz);
    Answers[2 * id.x] = h;
    Answers[2 * id.x + 1] = float4(BoxAxisX.xyz * h.y + BoxAxisZ.xyz * h.z, 0);
}
