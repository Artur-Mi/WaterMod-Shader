// The small copy of the screen that the sea's mirror looks into (SeaMirror.hlsli): only what stands above the water, half or a quarter of
// the screen's size, with ever smaller copies of itself made from it (mip levels). One look into a small copy is the mean of many
// pixels: leaves before a bright sky come out smooth, and where nothing stands one look says so.
#include <Frame.hlsli>

Texture2D<float4> ScreenColor : register(t0);       // the scene without the sea
Texture2D<float> ScreenDepth : register(t1);
RWTexture2D<float2> Things : register(u0);          // x share of the texel that is something above the water, y that times 1 / view depth
RWTexture2D<float4> ThingsLight : register(u1);     // rgb its light times that share, a the share

cbuffer SeaMirrorMap : register(b1)
{
    float4 RayCorner;       // xyz a point of the screen's upper left corner 1 m deep, from the camera; w the screen's width (px)
    float4 RayRight;        // xyz from there to the right border; w the screen's height
    float4 RayDown;         // xyz to the lower border; w pixels to a texel: 2 or 4
    float4 MapUp;           // xyz up at the camera; w its height above the calm sea (m)
    float4 MapFrom;         // x the least height above the calm sea that counts (m), y 1 / (2 x the sea's radius), z the least distance that counts (m)
};

static const uint Column[4] = { 1, 3, 0, 2 };

[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    uint size = (uint)RayDown.w;
    float2 screen = float2(RayCorner.w, RayRight.w);
    float3 q[4], light = 0;
    float4 depth = 0;
    [unroll] for (uint i = 0; i < 4; i++)
    {
        // All four pixels of a half-size texel; of a quarter-size one four that share no row and no column
        uint2 p = id.xy * size + (size == 2 ? uint2(i & 1, i >> 1) : uint2(Column[i], i));
        float2 uv = (p + 0.5) / screen;
        float hw = any((float2)p >= screen) ? 0 : ScreenDepth.Load(int3(p, 0));       // 0: the sky
        depth[i] = hw > 0 ? compute_depth(hw) : 0;
        q[i] = (RayCorner.xyz + RayRight.xyz * uv.x + RayDown.xyz * uv.y) * depth[i];
    }
    // The mirror shows what an eye as deep under the water as this one is above it would see: the sides of things, not a deck or a field
    // that lies there facing up. Only where the four points lie in one plane, as leaves face everywhere
    float shows = 1;
    [branch] if (all(depth > 0))
    {
        float3 n = cross(q[1] - q[0], q[2] - q[0]);
        n *= (dot(n, q[0]) > 0 ? -1 : 1) / max(length(n), 1e-9);
        float3 more = q[3] - q[0];
        if (abs(dot(n, more)) < 0.1 * length(more))
            shows = saturate(0.5 - 10 * dot(n, normalize(q[0] + 2 * MapUp.w * MapUp.xyz)));
    }
    // The mirror reaches 400 m: from the camera's height, the sea before things farther than this shows them less than a pixel high. An
    // island on the horizon, spread over the smallest copies, would send every ray of the open sea searching for it
    float reach = 400, most2 = max(4 * reach * reach, MapUp.w * reach * RayRight.w / length(RayDown.xyz));
    float2 things = 0;
    [unroll] for (uint k = 0; k < 4; k++)
    {
        uint2 p = id.xy * size + (size == 2 ? uint2(k & 1, k >> 1) : uint2(Column[k], k));
        // The sea falls away with the distance; what lies under it is not mirrored
        float up = dot(q[k], MapUp.xyz), far2 = dot(q[k], q[k]);
        if (depth[k] <= 0 || MapUp.w + up + (far2 - up * up) * MapFrom.y < MapFrom.x || far2 < MapFrom.z * MapFrom.z || far2 > most2)
            continue;
        things += float2(1, 1 / depth[k]);
        light += min(max(ScreenColor.Load(int3(p, 0)).rgb, 0), 1000);        // max: a pixel that holds no number is dark, not 1000
    }
    things *= shows;
    light *= shows;
    Things[id.xy] = things * 0.25;
    ThingsLight[id.xy] = float4(light, things.x) * 0.25;
}
