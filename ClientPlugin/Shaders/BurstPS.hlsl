// M8 step 7b (D22): where the simulated water of a room is on the screen, into the same two maps as the sea's first step (SeaPlacePS.hlsl) and
// the main depth. WaterPS.hlsl lights it with the sea.
#include <Frame.hlsli>
#define HULL_SAMPLER LinearSampler
#define SHUT_REG t9
#include "WaterCommon.hlsli"
#include "HullRoom.hlsli"
#include "DryRooms.hlsli"

Texture3D<float> RoomField : register(t8);          // m to the surface, less than 0 in the water
Texture2D<float> SceneDepth : register(t21);        // of the scene before the sea; unbound (nothing is refracted) it reads 0, the sky

struct BurstVertexOut               // BurstVS.hlsl
{
    float4 Position : SV_Position;
    float3 ViewPos : TEXCOORD0;
    nointerpolation float3 Outward : TEXCOORD1;
};

struct BurstPlace
{
    float Depth : SV_Target0;
    float4 Swell : SV_Target1;
    float Main : SV_Depth;
};

float Surface(float3 p) { return RoomField.SampleLevel(LinearSampler, p / float3(BoxSize.x * BoxSize.y, RoomPlane.w, BoxSize.z * BoxSize.y), 0); }

BurstPlace __pixel_shader(BurstVertexOut input)
{
    // The far sides only: they are there when the camera is in the box, too, and there is one of them on each ray
    if (dot(input.Outward, input.ViewPos) < 0)
        discard;
    // Box metres without the swell, a metre of view depth at a time
    float3 ray = input.ViewPos / input.Position.w;
    float3 o = float3(BoxAxisX.w, BoxAxisY.w - RoomLow.w, BoxAxisZ.w), d = float3(dot(BoxAxisX.xyz, ray), dot(BoxAxisY.xyz, ray), dot(BoxAxisZ.xyz, ray));
    d = abs(d) < 1e-6 ? 1e-6 : d;
    float3 a = (RoomLow.xyz - o) / d, b = (RoomHigh.xyz - o) / d, near = min(a, b), far = max(a, b);
    float hw = SceneDepth.Load(int3(input.Position.xy, 0));
    float t0 = max(max(near.x, max(near.y, near.z)), CameraFrac.w), t1 = min(min(far.x, min(far.y, far.z)), hw <= 0 ? 1e7 : compute_depth(hw));
    float metre = 1 / length(d), most = 0.98 * BoxSize.y;       // the volume holds distances up to a cell
    float t = t0, before = t0, hit = -1;
    bool wasAir = Surface(o + d * t0) > 0, air = wasAir;
    [loop] for (int i = 0; i < 200 && t < t1; i++)
    {
        float s = Surface(o + d * t);
        air = s > 0;
        [branch] if (air != wasAir)
        {
            float u = before, v = t;
            [loop] for (int j = 0; j < 6; j++)
            {
                float m = 0.5 * (u + v);
                if (Surface(o + d * m) > 0 == wasAir) u = m;
                else v = m;
            }
            // Only in the room: where its hole ends, the sea begins
            float3 p = o + d * v;
            if (v < t1 && ShutSdf(p + float3(0, RoomLow.w, 0)) < 0.02) { hit = v; break; }
            wasAir = air;
        }
        before = t;
        s = abs(s);
        t += (s >= most ? most : max(0.8 * s, 0.05 + 0.002 * t)) * metre;
    }
    if (hit < 0)
        discard;
    float3 at = o + d * hit;
    const float e = 0.2;
    float3 n = float3(Surface(at + float3(e, 0, 0)) - Surface(at - float3(e, 0, 0)), Surface(at + float3(0, e, 0)) - Surface(at - float3(0, e, 0)),
        Surface(at + float3(0, 0, e)) - Surface(at - float3(0, 0, e)));
    n = normalize(n + float3(0, 1e-4, 0));
    float4 place = mul(float4(ray * hit, 1), ViewProj);
    BurstPlace r;
    r.Depth = wasAir ? hit : -hit;
    r.Swell = float4(BoxAxisX.xyz * n.x + BoxAxisY.xyz * n.y + BoxAxisZ.xyz * n.z, BURST_WATER);
    r.Main = place.z / place.w;
    return r;
}
