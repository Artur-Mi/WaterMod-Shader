// The sun's shadow on what lies under the sea. The game works its shadows out as if there were no water: on the seabed a ship's had an edge like
// cut out. But every wave the light comes through bends it a little: long ones shift the edge to and fro, short ones spread it, both the more the
// further the light still goes. So this makes a new mask of shadows from the game's own, just before the game lights the scene with it
// (Render/SeabedShade.cs). Over the sea, and wherever no edge is near, it is the game's. Two steps: SEABED_EDGES finds out for squares of 8 x 8
// pixels whether there is one, which costs next to nothing, and the second looks closely only there.
#include <Frame.hlsli>
#include <Shadows/Csm.hlsli>
#define SEA_SAMPLER TextureSampler
#include "SeaWaves.hlsli"

cbuffer SeabedShade : register(b8)
{
    float4 Sea;             // xyz the planet's centre from the camera, w the sea's radius
    float4 Tide;            // xyz its direction, w its height
    float4 Waves;           // x how strong the waves' slopes are, y 1 = their map is there, z the variance of all their slopes at strength 1,
                            // w metres of water that hide everything
    float4 Rows[6], Tile, Rough;        // as SeaRows, SeaTile and SeaRough in WaterCommon.hlsli
};

Texture2D<float> Depth : register(t0);         // as the game has it bound there
#ifndef SEABED_EDGES
Texture2D<float> Mask : register(t20);
Texture2D<float> Edges : register(t21);
#endif

#define EDGE_CELL 8                     // SeabedShade.Cell
static const uint Looks = 20;
static const float Bend = 0.25;         // by how much of a wave's slope the light turns: 1 - 1 / 1.33

float3 InMap(float3 p, inout int map)
{
    float3 at = WorldToShadowmap(p, csm_.CascadeMatrix[map]);
    [loop] while (map < csm_.CascadeCount - 1 && any(at != saturate(at)))
    {
        map++;
        at = WorldToShadowmap(p, csm_.CascadeMatrix[map]);
    }
    return at;
}

float Lit(float3 p, int map)
{
    float3 at = InMap(p, map);
    return any(at != saturate(at)) ? 1 : CSM.SampleCmpLevelZero(ShadowmapSampler, float3(at.xy, map), at.z);
}

// How far towards the sun the thing is that shades this place, 0: none
float Blocker(float3 p, int map)
{
    float3 at = InMap(p, map);
    if (any(at != saturate(at)))
        return 0;
    matrix m = csm_.CascadeMatrix[map];
    return max(at.z - CSM.Load(int4(at.xy / csm_.ResolutionInv, map, 0)), 0) / length(float3(m._13, m._23, m._33));
}

float __pixel_shader(float4 position : SV_Position) : SV_Target0
{
#ifdef SEABED_EDGES
    const float old = 0;
    float2 pixel = min(floor(position.xy) * EDGE_CELL + EDGE_CELL / 2, frame_.Screen.resolution - 1) + 0.5;
#else
    float2 pixel = position.xy, cells;
    float old = Mask.Load(int3(pixel, 0));
    Edges.GetDimensions(cells.x, cells.y);
    [branch] if (!any(Edges.GatherRed(PointSampler, pixel / (EDGE_CELL * cells))))
        return old;
#endif
    float hw = Depth.Load(int3(pixel, 0));
    if (hw <= 0)
        return old;
    float3 ground = view_to_world(compute_screen_ray(pixel / frame_.Screen.resolution)) * compute_depth(hw), up = ground - Sea.xyz;
    float dist = length(ground), high = length(up);
    up /= high;
    float3 toSun = -frame_.Light.directionalLightVec;
    float deep = Sea.w + dot(up, Tide.xyz) * Tide.w - high, sunUp = dot(toSun, up), falls = max(-dot(ground, up) / dist, 0.02);
    [branch] if (deep < 0.3 || sunUp < 0.05 || deep + min(dist, deep / falls) > Waves.w)       // through this much water one sees it
        return old;

    // Up its ray to the surface, and what the waves are there: those longer than the light spreads, as slopes, the others as how rough they are
    float way = deep / max(sunUp, 0.2), variance = Waves.z * Waves.x * Waves.x;
    float3 u = normalize(cross(up, abs(up.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), v = cross(up, u), slope = 0;
    [branch] if (Waves.y > 0)
    {
        float grain = max(0.1 * way, 0.05);
        SeaWaves waves = SeaWavesAt(ground + toSun * way, u * grain, v * grain, Rows, Tile.xyz, Waves.x, Rough.xyz);
        slope = waves.Slope;
        variance = waves.Lost + Rough.w * Waves.x * Waves.x;
    }
    float spread = sqrt(0.5 * variance) * Bend * way, step = 2 * dist / (frame_.Environment.projection_matrix._22 * frame_.Screen.resolution.y);
    // Too far off to see it: less than a pixel
    float shown = saturate(spread / step - 1);
    [branch] if (shown <= 0)
        return old;

    int map = max(CalculateCascadeIndexFromSplitInternal(dist, ground) - 1, 0);
    [loop] while (map < csm_.CascadeCount - 1 && !IsValid(map))
        map++;
    matrix m = csm_.CascadeMatrix[map];
    float filter = 0.5 * csm_.ResolutionInv * max(csm_.CascadeScale[map].x, 1) / length(float3(m._11, m._21, m._31));      // about the game's own, m
    float3 shift = slope * (-Bend * way), from = ground * (1 - csm_.ZBias);
    float reach = length(shift) + 3.1 * sqrt(spread * spread + filter * filter), s, c;
#ifdef SEABED_EDGES
    reach += 0.7 * EDGE_CELL * step / max(falls, 0.15);
#endif

    // Nearly everywhere there is no edge near. What shades a place from close by throws a shadow as sharp and as still there as in air.
    // Looks start over the ground, the further they are from this place: a slope must not shade itself
    float near = 0, height = 0;
    [unroll] for (uint i = 0; i < 7; i++)
    {
        float3 off = 0;
        if (i < 6)
        {
            sincos(1.0472 * i, s, c);
            off = (u * c + v * s) * reach;
        }
        float h = Blocker(from + off + toSun * (0.1 + 0.7 * length(off)), map);
        near += h > 0;
        height += min(h, way);
    }
#ifdef SEABED_EDGES
    return near > 0 && near < 7 ? 1 : 0;
#else
    [branch] if (near < 1 || near > 6)
        return old;
    float part = height / (near * way);
    shift *= part;
    float wide = sqrt(spread * spread * part * part + filter * filter), lit = 0;
    [loop] for (uint k = 0; k < Looks; k++)
    {
        sincos(2.4 * k, s, c);
        float3 off = shift + (u * c + v * s) * (wide * sqrt(-2 * log(1 - (k + 0.5) / Looks)));
        lit += Lit(from + off + toSun * (0.1 + 0.7 * length(off)), map);
    }
    return lerp(old, lit / Looks, saturate((deep - 0.3) * 1.5) * shown);
#endif
}
