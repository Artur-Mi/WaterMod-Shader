// The full-screen triangle of UnderwaterVS.hlsl for frames with watertight rooms near (the DRY_ROOMS shaders): with it comes how much sun gets into
// the flooded room the eye is in, or the nearest. Water glows by the light that reaches it. Taken for the open sea's, the water in a closed room
// shone like that, and covered the room's walls and the tint of its windows. Here it costs next to nothing: three corners, not a million pixels.
#include <Frame.hlsli>
#include <Shadows/Csm.hlsli>
#include "DryRooms.hlsli"

struct RoomCorner
{
    float4 Position : SV_Position;
    nointerpolation float Sun : ROOMSUN;
};

RoomCorner __vertex_shader(uint vertexId : SV_VertexID)
{
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    RoomCorner o;
    o.Position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    o.Sun = 1;
    uint number = (uint)LitLow.w, g = (uint)LitHigh.w;
    [branch] if (number > 1)
    {
        float3 x = DryRow[3 * g].xyz, y = DryRow[3 * g + 1].xyz, z = DryRow[3 * g + 2].xyz;
        float3 none = float3(DryRow[3 * g].w, DryRow[3 * g + 1].w, DryRow[3 * g + 2].w);
        float3x3 back = float3x3(x, y, z) * ((1 - csm_.ZBias) / dot(x, x));       // out of the grid's cells, to where the camera is the middle
        // The finest of the sun's maps that has the whole room: one for all, so that no look has to wait for the one before
        int map = 0;
        [loop] for (; map < csm_.CascadeCount; map++)
        {
            bool whole = IsValid(map);
            [unroll] for (uint c = 0; c < 8; c++)
            {
                float3 at = WorldToShadowmap(mul(lerp(LitLow.xyz, LitHigh.xyz, float3(c & 1, (c >> 1) & 1, c >> 2)) - none, back), csm_.CascadeMatrix[map]);
                whole = whole && all(at == saturate(at));
            }
            if (whole)
                break;
        }
        [branch] if (map < csm_.CascadeCount)
        {
            // 128 points that lie still in the room, evenly spread (Roberts' sequence), so that the light changes only with the sun and the ship.
            // Eight at a time: one by one the picture waited for them, 0.15 ms in every pass
            float2 sum = 0;
            [loop] for (uint i = 0; i < 128; i += 8)
            {
                [unroll] for (uint k = 0; k < 8; k++)
                {
                    float3 cell = lerp(LitLow.xyz, LitHigh.xyz, frac(0.5 + (i + k + 1) * float3(0.8191725134, 0.6710436067, 0.5497004779)));
                    float3 at = WorldToShadowmap(mul(cell - none, back), csm_.CascadeMatrix[map]);
                    float mine = DryNumber(g, (int3)floor(cell)) == number;
                    sum += mine * float2(CSM.SampleCmpLevelZero(ShadowmapSampler, float3(at.xy, map), at.z), 1);
                }
            }
            if (sum.y > 0)
                o.Sun = 1 - (1 - sum.x / sum.y) * (1 - frame_.Light.shadowFadeout);
        }
    }
    return o;
}
