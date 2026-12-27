// The simulated hull at given points of the box (command "field", FieldCheck.cs): distance, swell and velocity.
#include "HullField.hlsli"
StructuredBuffer<float4> Points : register(t0);         // box metres
RWStructuredBuffer<float4> Answers : register(u0);      // two per point

[numthreads(64, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    uint n, stride;
    Points.GetDimensions(n, stride);
    if (id.x >= n) return;
    float3 p = Points[id.x].xyz;
    Answers[2 * id.x] = float4(HullSdf(p), SwellAt(p.xz).x, 0, 0);
    Answers[2 * id.x + 1] = float4(HullVelAt(p), 0);
}
