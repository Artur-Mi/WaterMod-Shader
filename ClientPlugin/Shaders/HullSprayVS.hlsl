// M8 step 7: one quad for each drop of the list, no vertex buffer.
#include "WaterCommon.hlsli"
#include "HullSpray.hlsli"

StructuredBuffer<Drop> Drops : register(t0);

struct SprayVertex
{
    float4 Position : SV_Position;      // w: the view depth
    float2 Uv : TEXCOORD0;
    nointerpolation float2 Seed : TEXCOORD1;
    nointerpolation float2 Amount : TEXCOORD2;
};

SprayVertex __vertex_shader(uint v : SV_VertexID, uint i : SV_InstanceID)
{
    SprayVertex o = (SprayVertex)0;
    Drop q = Drops[i];
    float2 c = float2(v == 1 || v == 2 || v == 4 ? 1 : -1, v == 2 || v == 4 || v == 5 ? 1 : -1);
    float3 at = SprayPoint(q), way = SprayWay(q);
    float distance = length(at);
    if (q.Size <= 0 || distance < 0.3)
    {
        o.Position = float4(2, 2, 2, 1);
        return o;
    }
    // Drawn out along the way it moves on the screen
    float3 to = at / distance;
    float3 along = way - to * dot(way, to);
    float speed = length(along);
    along = speed > 0.1 ? along / speed : normalize(cross(to, abs(to.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
    float longer = q.Size + min(speed, 15) * 0.022;
    o.Position = mul(float4(at + along * (c.x * longer) + cross(along, to) * (c.y * q.Size), 1), ViewProj);
    uint h = i * 31 + asuint(q.Size);
    h ^= h >> 16; h *= 0x7feb352d; h ^= h >> 15; h *= 0x846ca68b; h ^= h >> 16;
    if (h & 16) c.y = -c.y;
    if (h & 32) c.x = -c.x;
    o.Seed = float2(h & 3, (h >> 2) & 3);
    o.Uv = c * 0.5 + 0.5;
    // Right in front of the lens a quad would fill the picture
    o.Amount = q.Strength * PatchParams.y * saturate((distance - 0.5) / 1.5) * q.Size / longer * float2(1, q.Mist);
    return o;
}
