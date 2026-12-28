// The map of the air over the sky (SeaAirCS.hlsl): a square, its middle straight up, its edge the horizon, finer towards the horizon, where
// the air changes most.
#ifndef SEA_AIR_HLSLI
#define SEA_AIR_HLSLI

#define SEA_AIR_SIZE 128

// Any two level directions will do, as long as writing and reading agree
void SeaAirAxes(float3 up, out float3 x, out float3 y)
{
    x = normalize(cross(up, abs(up.x) < 0.7 ? float3(1, 0, 0) : float3(0, 0, 1)));
    y = cross(up, x);
}

float3 SeaAirDirection(float2 uv, float3 up)
{
    float2 q = uv * 2 - 1, p = float2(q.x + q.y, q.x - q.y) * 0.5;
    float l = max(length(p), 1e-6), t = (1 - abs(p.x) - abs(p.y)) / l, t2 = t * t;     // t: root of the height over the way out
    float z = t2 > 1e6 ? 1 : 2 * t2 / (1 + sqrt(1 + 4 * t2 * t2));
    float3 x, y;
    SeaAirAxes(up, x, y);
    return normalize((x * p.x + y * p.y) / l * sqrt(max(1 - z * z, 0)) + up * z);
}

float2 SeaAirPlace(float3 d, float3 up)
{
    float3 x, y;
    SeaAirAxes(up, x, y);
    float3 v = float3(dot(d, x), dot(d, y), sqrt(max(dot(d, up), 0)));
    v.xy /= abs(v.x) + abs(v.y) + v.z;
    return float2(v.x + v.y, v.x - v.y) * 0.5 + 0.5;
}

#ifndef SEA_AIR_MAP
Texture2D<float4> SeaAirMap : register(t19);

float3 SeaAirLight()
{
    return float3(SeaAirMap.Load(int3(0, 0, 0)).a, SeaAirMap.Load(int3(1, 0, 0)).a, SeaAirMap.Load(int3(2, 0, 0)).a);
}
#endif
#endif
