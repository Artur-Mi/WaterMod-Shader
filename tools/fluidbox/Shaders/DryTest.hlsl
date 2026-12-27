// The watertight rooms' walk along a ray at given rays (command "field", DryCheck.cs).
#define DRY_REG b1
#define DRY_CELLS t1
#include "DryRooms.hlsli"
StructuredBuffer<float4> Rays : register(t0);           // two per ray: start and length; direction
RWStructuredBuffer<float4> Answers : register(u0);

[numthreads(64, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    uint n, stride;
    Rays.GetDimensions(n, stride);
    if (2 * id.x >= n) return;
    float4 o = Rays[2 * id.x], d = Rays[2 * id.x + 1];
    float lead;
    float total = DryAlong(o.xyz, d.xyz, 0, o.w, lead);
    Answers[id.x] = float4(total, lead, DryAt(o.xyz) ? 1 : 0, 0);
}
