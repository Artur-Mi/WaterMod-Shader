// Water surface pixel shader (M3): the game's own sun, cascaded shadows, IBL and fog
// (the recipe of Lighting/LightDir.hlsl), visual-only detail normals, gloss from slope
// variance and lit crest foam.
// Permutations: NO_SHADOWS, or the shadow gather defines of Shadows/Shadows.hlsl
// (ENABLE_PCF, PoissonSamplesNum, HIGHER_CASCADE_PREFERENCE, ENABLE_CASCADE_BLEND, ENABLE_DISTORTION).
#include <Frame.hlsli>
#include <Lighting/LightingModel.hlsli>
#include <Lighting/EnvAmbient.hlsli>
#ifndef NO_SHADOWS
#include <Shadows/Csm.hlsli>
#endif
#define HULL_SAMPLER LinearSampler
#define HULL_PATCH_SAMPLER LinearSampler
#include "WaterCommon.hlsli"
#define SEA_SAMPLER TextureSampler
#include "SeaWaves.hlsli"
#include "SeaAir.hlsli"

// M8 step 7b: the water shaded now is a flooding room's. The game's own maps then stand for its sky: they are taken where the camera is, with the
// room around it.
static bool Indoors = false;
#ifdef DRY_ROOMS
// How much sun gets into the flooded room the eye is in, or the nearest (RoomLightVS.hlsl)
static float RoomSun = 1;
#endif

// The light of the whole sky on water that lies level, ships and rooms around the camera left out where the map of the air is there.
float3 SkyLight(float3 up, float farFactor)
{
    [branch] if (AirUp.w > 0 && !Indoors)
        return SeaAirLight();
    return AmbientDiffuse(1, up, farFactor);
}
#include "HullFoam.hlsli"
#ifndef NO_SHIP
#include "Splash.hlsli"
#endif

// The last word on what goes into the picture. One pixel that holds no number (0 / 0) or an endless one, and the game's glow makes a black octagon of
// it, a third of the picture high. max and min give the other side for no number
float4 Whole(float4 c, float least) { return min(max(c, least), 6e4); }
#include "WaterLights.hlsli"
#ifdef DRY_ROOMS
#include "DryRooms.hlsli"
#endif

#define DEBUG_NONE 0
#define DEBUG_LIGHTING 1
#define DEBUG_SHADOW 2
#define DEBUG_NORMALS 3
#define DEBUG_GLOSS 4
#define DEBUG_FOAM 5
#define DEBUG_THICKNESS 6
#define DEBUG_REFRACTION 7
#define DEBUG_CAUSTICS 8
#define DEBUG_REFLECTIONS 9
#define DEBUG_UNDERWATER 10
#define DEBUG_LOCAL_LIGHTS 11
#define DEBUG_HULL_WATER 12

#ifndef WATER_VOLUME
// How much of the sun's light gets into the water that is seen at a place, times y; y: how much sea there is (SeaShadePS.hlsl)
Texture2D<float2> SeaShade : register(t3);

// The same as a share. shadow: the one on the surface there, for where the map has no sea
float SunInWater(float2 pixel, float shadow)
{
    float2 wide;
    SeaShade.GetDimensions(wide.x, wide.y);
    float2 shade = SeaShade.SampleLevel(LinearSampler, pixel / (SHADE_CELL * wide), 0);
    return shade.y > 0 ? shade.x / shade.y : shadow;
}
#endif

#ifdef WATER_REFRACTION
// Copies of the lit opaque scene and its depth, taken just before the sea is drawn (PLAN 5.5, 5.7).
Texture2D<float4> SceneColor : register(t20);
Texture2D<float> SceneDepth : register(t21);
#ifdef WATER_VOLUME
// The main depth after the sea was drawn (M6 volume pass): the first thing each view ray meets, sea surface included.
Texture2D<float> MainDepth : register(t22);
#elif defined(DRY_ROOMS)
// The nearest dark pane, a window or a canopy seen from its dark side (GlassMap.cs); 0: none. The game draws glass after the sea, so where a room's
// water stands before it, its tint is up to this shader.
Texture2D<float> PaneDepth : register(t31);
// How much light such a pane lets through, a constant of the game's in any light: measured in its pictures with the pane and without it.
static const float PaneLight = 0.067;
#endif

#define SKY_THICKNESS 10000.0

// Linear view depth of the scene copy (reversed-Z, infinite far plane: sky = 0 -> very deep).
float SceneViewDepth(float hw)
{
    return hw <= 0 ? 1e7 : compute_depth(hw);
}

// Screen uv (0..1 over the rendered resolution) to the scene copies' uv. The copies have the LBuffer's size,
// which can be larger than the rendered area (dynamic resolution); sampling them with screen uv scaled the
// image and drew offset ghosts of nearby objects (M5 fix). Clamped to the rendered area.
float2 CopyUv(float2 screenUv)
{
    float w, h;
    SceneColor.GetDimensions(w, h);
    float2 res = frame_.Screen.resolution;
    float2 px = clamp(screenUv * res, 0.5, res - 0.5);
    return px / float2(w, h);
}

// Scene copy at screen uv: linear view depth, and the vertical depth of that scene point below the water
// surface plane through P (metres; negative above the surface, very negative for the sky).
float SceneVerticalDepth(float2 uv, float3 P, float3 up, out float viewDepth, out float3 q)
{
    viewDepth = SceneViewDepth(SceneDepth.SampleLevel(PointSampler, CopyUv(uv), 0));
    q = view_to_world(compute_screen_ray(uv)) * min(viewDepth, 1e6);
    return dot(P - q, up);
}

float2 ProjectToUv(float3 q, out float viewDepth)
{
    float4 clip = mul(float4(q, 1), ViewProj);
    viewDepth = -world_to_view(q).z;
    float2 ndc = clip.xy / max(clip.w, 1e-4);
    return float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
}

// How a point's place on the screen changes, one at uv and 1 m deep, that moves by d
float2 TurnToUv(float3 d, float2 uv)
{
    float3 clip = mul(float4(d, 0), ViewProj).xyw;
    return 0.5 * float2(clip.x, -clip.y) - (uv - 0.5) * clip.z;
}

// The small copy of what stands above the water (SeaMirrorCS.hlsl, Render/SeaMirrorMap.cs)
Texture2D<float2> MirrorThings : register(t12);
Texture2D<float4> MirrorLight : register(t13);
#define MIRROR_SAMPLER LinearSampler
#include "SeaMirror.hlsli"
#endif

#ifndef NO_SHADOWS
// Which of the game's filter points to look at first: the outer ones and one in the middle. On open water they nearly always agree, all lit
// or all dark, and then so do the others: only a shadow's edge needs them all.
#if PoissonSamplesNum == 8
static const uint FirstTaps = 4, TapOrder[8] = { 6, 7, 4, 3, 0, 1, 2, 5 };
#elif PoissonSamplesNum == 12
static const uint FirstTaps = 5, TapOrder[12] = { 7, 8, 9, 10, 0, 1, 2, 3, 4, 5, 6, 11 };
#else
static const uint FirstTaps = 5, TapOrder[16] = { 11, 12, 13, 15, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 14 };
#endif

float ShadowPoint(float3 at, int cascade, uint i, float2 size, uint2 turn)
{
    float2 offset = PoissonSamplesArray[i];
#ifdef ENABLE_DISTORTION
    float2 t = RandomRotation[turn.y * 4 + turn.x];
    offset = float2(dot(offset, float2(t.x, -t.y)), dot(offset, t.yx));
#endif
    return CSM.SampleCmpLevelZero(ShadowmapSampler, float3(at.xy + offset * size, cascade), at.z);
}

// The game's filter (SampleShadowCascade): the same points in another order, and no more of them than it takes
float ShadowFilter(float3 at, int cascade, uint2 turn)
{
    float2 size = max(csm_.CascadeScale[cascade].xy, 1) * csm_.ResolutionInv;
    float sum = 0;
    [unroll] for (uint i = 0; i < FirstTaps; i++)
        sum += ShadowPoint(at, cascade, TapOrder[i], size, turn);
    [branch] if (sum > 0 && sum < FirstTaps)
    {
        [unroll] for (uint k = FirstTaps; k < PoissonSamplesNum; k++)
            sum += ShadowPoint(at, cascade, TapOrder[k], size, turn);
        sum = pow(sum / PoissonSamplesNum, 4) * FirstTaps;
    }
    return sum / FirstTaps;
}

// The same with the first half of the points, as the game does where two of its maps meet
float ShadowFilterHalf(float3 at, int cascade, uint2 turn)
{
    float2 size = max(csm_.CascadeScale[cascade].xy, 1) * csm_.ResolutionInv;
    float sum = 0;
    [unroll] for (uint i = 0; i < PoissonSamplesNum / 2; i++)
        sum += ShadowPoint(at, cascade, i, size, turn);
    return pow(sum / (PoissonSamplesNum / 2), 4);
}
#endif

// map: the first of the shadow maps that reaches here, for SunShadowBeside
float SunShadow(float3 worldPosition, uint2 pixel, out int map)
{
    map = 0;
#ifdef NO_SHADOWS
    return 1;
#else
    // Same as the game's main-view shadow gather (Shadows/Shadows.hlsl).
    worldPosition *= 1 - csm_.ZBias;
    float3 shadowmapPosition;
    float distance = length(worldPosition);
    int cascadeIndex = CalculateCascadeIndexFromSplit(distance, worldPosition, shadowmapPosition);
    // M7 fix: a cascade the game skipped this frame (it saw no opaque pixels in it, e.g. open water) keeps an old map
    // under new matrices: step to the next valid one. ShadowCascadeSkipPatch normally keeps them all valid while the
    // sea is drawn; this only matters if that patch is off.
    [loop] while (cascadeIndex < csm_.CascadeCount - 1 && !IsValid(cascadeIndex))
    {
        cascadeIndex++;
        shadowmapPosition = WorldToShadowmap(worldPosition, csm_.CascadeMatrix[cascadeIndex]);
    }
    map = cascadeIndex;
    if (cascadeIndex >= csm_.CascadeCount)
        return 1;
#ifdef HIGHER_CASCADE_PREFERENCE
    uint cascade = cascadeIndex;
    GetHigherCascadeShadow(worldPosition, cascade, shadowmapPosition);
    cascadeIndex = cascade;
#endif
    // The game writes this into a unorm texture, which clamps it; the cascade blend can return up to 2.
    float shadow;
    uint2 turn = pixel % 4;
#ifdef ENABLE_CASCADE_BLEND
    float3 at = shadowmapPosition;
    float edge = min(min(min(at.x, at.y), min(1 - at.x, 1 - at.y)), (1 - at.z) * 6250 * pow(0.2, cascadeIndex)) / CASCADE_BLEND_THRESHOLD;
    [branch] if (edge < 1 && cascadeIndex < csm_.CascadeCount - 1)
        shadow = 2 * lerp(ShadowFilterHalf(WorldToShadowmap(worldPosition, csm_.CascadeMatrix[cascadeIndex + 1]), cascadeIndex + 1, turn),
            ShadowFilterHalf(at, cascadeIndex, turn), edge);
    else
#endif
        shadow = ShadowFilter(shadowmapPosition, cascadeIndex, turn);
    shadow = saturate(shadow);
    return 1 - (1 - shadow) * (1 - frame_.Light.shadowFadeout);
#endif
}

float SunShadow(float3 worldPosition, uint2 pixel)
{
    int map;
    return SunShadow(worldPosition, pixel, map);
}

#include "SunBeside.hlsli"

// Light the water body scatters towards the eye along a ray under water (M6). The light from above at depth z is
// E0 * exp(-K z) (K = absorption), so the radiance of an endless water body there is S * E0 * exp(-K z); along the ray
// it fades with the extinction sigma (absorption + out-scattering) and the depth changes as z(t) = z0 - mu * t
// (mu = cosine of the ray to the up direction). Integrated exactly, so rays slightly above and slightly below the
// horizontal meet in the same colour, and the surface seen from below (its reflected ray) uses the same law.
float3 DaylightLoss()
{
    return Absorption.rgb + UnderwaterColor.w;
}

float3 WaterInScatter(float3 E0, float z0, float mu, float len)
{
    // Daylight from above fades per channel (absorption) and evenly (UnderwaterColor.w: particles), so the deep sea
    // goes from blue to black.
    float3 K = DaylightLoss();
    float3 sigma = (Absorption.rgb + Absorption.w) * UnderwaterParams.w;
    // A rising ray leaves the water at the surface.
    if (mu > 1e-3)
        len = min(len, max(z0, 0) / mu);
    float3 k = sigma - K * mu;
    k = abs(k) < 1e-4 ? 1e-4 : k;
    return UnderwaterColor.rgb * E0 * exp(-K * max(z0, 0)) * sigma * (1 - exp(-k * len)) / k;
}

float ChopSlopeAmp(uint i)
{
    return ChopSlope[i / 4][i % 4];
}

// Noise that repeats every CAUSTIC_CELLS cells (Render/CausticNoise.cs)
#define CAUSTIC_CELLS 16
Texture3D<float> CausticNoise : register(t14);

#ifndef NO_SHADOWS
// The game's mask of the sun's shadows as SeabedShadePS.hlsl softened it, when SkyParams.y is 1
#ifdef WATER_VOLUME
Texture2D<float> SunMask : register(t12);
#else
Texture2D<float> SunMask : register(t2);
#endif
#endif

// Caustics: two drifting layers of noise; light focuses where both pass through zero.
float CausticPattern(float3 q)
{
    float c = 1;
    [unroll]
    for (uint r = 0; r < RIPPLE_LAYERS; r++)
    {
        float3 at = (asint(CausticCell[r].xyz) & (CAUSTIC_CELLS - 1)) + CausticFrac[r].xyz + q * CausticCell[r].w;
        float n = CausticNoise.SampleLevel(SEA_SAMPLER, at / CAUSTIC_CELLS + 0.5 / 128, 0);
        c *= saturate(1 - abs(n) * 3.5);
    }
    return c * c * 4;
}

// Integer hash -> three values in [0, 1).
float3 Hash3(int3 c)
{
    uint h = (uint)c.x * 73856093u ^ (uint)c.y * 19349663u ^ (uint)c.z * 83492791u;
    h = (h ^ (h >> 13)) * 1274126177u;
    uint3 v = uint3(h, h * 747796405u + 2891336453u, h * 2654435769u + 1013904223u);
    v ^= v >> 16;
    return (v & 0xFFFFu) / 65536.0;
}

// Cellular noise: distances to the nearest and second-nearest feature point (lattice split like the ripples).
float2 Worley(int3 cell, float3 offset)
{
    int3 c = cell + (int3)floor(offset);
    float3 f = frac(offset);
    float d1 = 9, d2 = 9;
    [unroll] for (int z = -1; z <= 1; z++)
    [unroll] for (int y = -1; y <= 1; y++)
    [unroll] for (int x = -1; x <= 1; x++)
    {
        int3 o = int3(x, y, z);
        float3 d = o + Hash3(c + o) - f;
        float dd = dot(d, d);
        if (dd < d1) { d2 = d1; d1 = dd; }
        else if (dd < d2) d2 = dd;
    }
    return sqrt(float2(d1, d2));
}

#ifndef NO_SHIP
// M8 step 7d (D27): what the splashes near a point do to the sea there: rings of waves, foam where the drops fell and air comes up
struct SplashWater
{
    float3 Slope; float Lost;       // of the rings, along the world's axes; slope variance too short to draw
    float2 Foam, At;                // foam, bubbles; metres in the pattern of the foam
    float3 U, V;                    // the two axes of At
};
SplashWater SplashesAt(float3 P, float3 up, float footprint)
{
    SplashWater o = (SplashWater)0;
    [loop] for (uint i = 0; i < (uint)SplashHead.x; i++)
    {
        Splash s = Splashes[i];
        float3 d = P - s.Pos;
        d -= up * dot(d, up);
        float r2 = dot(d, d), a = 1.3 * s.Size, foamReach = 1.2 * s.Size + 0.15 * s.Throw;      // Splash.FoamReach, RingReach
        float reach = 1.5 * foamReach + 0.5 * s.Age * sqrt(SPLASH_G * a / 0.7);
        [branch] if (r2 > reach * reach)
            continue;
        // Waves of a stone on deep water: at r after t those of wave number g t^2 / 4 r^2 pass by, the long ones first. How high they are goes with
        // how much of them the hole had, which is a wide and as deep as the water was thrown fast
        float r = sqrt(max(r2, 1e-4)), k = SPLASH_G * s.Age * s.Age / (4 * max(r2, 0.04)), ka = k * a;
        float high = 0.9 * s.Size * min(0.35 * s.Throw / sqrt(SPLASH_G * s.Size), 1.2);
        float steep = high * ka * ka * ka * ka * exp(-0.5 * ka * ka) / max(r, 0.5 * a) * exp(-0.22 * s.Age) * s.Much * saturate((reach - r) / (0.2 * reach)) * saturate(3 - s.Age * (3 / 1.6) / s.Foam);
        steep = min(steep, 0.45);
        float kf = k * footprint, filt = exp(-kf * kf * 0.5);
        o.Slope += d * (steep * filt * sin(k * r) / r);
        o.Lost += 0.5 * steep * steep * (1 - filt * filt);
        // The foam: where the crown comes down first, then all of the patch, wider and thinner
        float3 V = cross(up, s.U);
        float2 at = float2(dot(d, s.U), dot(d, V));
        float grown = foamReach * (0.55 + 0.45 * saturate(s.Age * s.Throw / (2 * foamReach))) + 0.18 * s.Size * sqrt(s.Age);
        float ragged = r * (1 + 0.38 * FoamNoise(at * (1.6 / (foamReach + 0.4)) + s.Seed * 0.37).x + 0.16 * FoamNoise(at * (4.5 / (foamReach + 0.4)) + s.Seed).x) / grown;
        [branch] if (ragged < 1.25)
        {
            float left = saturate(1 - s.Age / s.Foam), comes = saturate(s.Age / 0.12);
            float inside = 1 - smoothstep(0.55, 1.2, ragged), rim = exp(-18 * (ragged - 0.85) * (ragged - 0.85));
            float foam = s.Much * comes * (inside * lerp(0.12, 0.66, left * left) + rim * 0.35 * left * left) * (0.75 + 0.5 * FoamNoise(at * 2.1 + s.Seed * 1.3).x) * saturate(left * 3);
            float bubbles = s.Much * comes * (1 - smoothstep(0.3, 1.25, ragged)) * saturate(1.3 * left);
            o.Foam.y = max(o.Foam.y, bubbles);
            [flatten] if (foam > o.Foam.x) { o.Foam.x = foam; o.At = at + s.Seed * 3.7; o.U = s.U; o.V = V; }
        }
    }
    return o;
}
#endif

// Shore foam at a point with the given vertical water depth. The waterline itself is the mod's: it moves
// only as the mod's swell and tide move the surface. Returns the foam amount.
float ShoreFoam(float3 P, float vertical, float footprint, float seaState)
{
    // Surf scales with the sea: calm water keeps only a faint line at the edge.
    float surf = saturate((seaState - 0.3) / 0.7) * min(seaState, 1.5);
    float width = 0.1 + 0.25 * surf;          // foam zone, metres of vertical depth
    float band = 1 - saturate(vertical / width);
    float atEdge = smoothstep(0, 0.006, vertical);

    // Thin bright line right at the waterline.
    float line0 = atEdge * exp(-vertical / 0.035) * (0.35 + 0.65 * surf);
    if (band <= 0 || surf <= 0)
        return saturate(line0);

    // Patches (~3 m) break the band up; their noise also warps the bubbles so no cell shape shows.
    float4 patchNoise = WaveNoiseGrad(asint(ShoreCell[1].xyz), ShoreFrac[1].xyz + P * ShoreCell[1].w);
    float patches = saturate(0.75 + 1.2 * patchNoise.w);

    // A gentle pulse, out of step along the shore.
    float t = ShadingParams.w / ShoreFrac[0].w;
    float pulse = 0.75 + 0.25 * sin(6.2831853 * (t + patchNoise.w * 1.5));

    float density = band * patches * pulse * saturate(surf * 1.3);

    // Bubbly foam: cellular noise read as holes (the cells) in a foam sheet; the holes shrink where the foam
    // is dense and open up where it thins. Two scales, warped.
    float3 warp = patchNoise.xyz * 0.6;
    float f1 = Worley(asint(ShoreCell[0].xyz), ShoreFrac[0].xyz + P * ShoreCell[0].w + warp).x;
    float f2 = Worley(asint(ShoreCell[2].xyz), ShoreFrac[2].xyz + P * ShoreCell[2].w + warp * 2.3).x;
    float hole = lerp(0.7, 0.05, saturate(density * 1.6));
    float sheet = smoothstep(hole - 0.12, hole + 0.08, f1);
    float fine = smoothstep(hole * 0.9 - 0.1, hole * 0.9 + 0.1, f2);
    float bubbles = sheet * lerp(1, fine, 0.6);

    // Far away the bubbles would alias: fade to their average coverage.
    float detail = saturate(1.5 - footprint * ShoreCell[2].w * 2);
    float coverage = lerp(saturate(density * 1.4) * 0.75, bubbles * saturate(density * 3), detail);

    return saturate(line0 + coverage * atEdge);
}

// Blinn-Phong exponent of the game's SpecularPhong, inverted: gloss for a given total slope variance
// (Beckmann m^2 = slope variance, Blinn-Phong n = 2/m^2 - 2).
float GlossFromVariance(float variance)
{
    float n = max(2.0 / max(variance, 1e-6) - 2.0, 1.0);
    return saturate((exp2(-10.0 / sqrt(n)) - 0.03) / 0.968);
}

// M8 step 3: the simulated hull and its box on the sea. P: from the camera (m, world axes).
//   red      the simulation has ship here. The real ship must cover all of it
//   yellow   within 0.5 m of the simulated hull: must touch the real ship all round
//   green    the box, a stripe per metre of distance to the hull; paler at the box's edge
//   magenta  the simulation's swell is more than 0.15 m off the drawn one
//   grey     the sea outside the box
float3 HullWaterView(float3 P)
{
    float4 q = float4(P, 1);
    float3 p = float3(dot(BoxAxisX, q), dot(BoxAxisY, q), dot(BoxAxisZ, q));
    float2 size = BoxSize.xz * BoxSize.y;
    if (BoxSize.y <= 0 || any(p.xz < 0) || any(p.xz > size))
        return 0.08;
    if (abs(p.y - BoxSize.w - SwellAt(p.xz).x) > 0.15)
        return float3(1, 0, 1);
    float d = HullSdf(float3(p.x, BoxSize.w, p.z));
    if (d < 0) return float3(1, 0, 0);
    if (d < 0.5) return float3(1, 0.8, 0);
    float2 edge = min(p.xz, size - p.xz);
    return lerp(float3(0, 0.35, 0.12), float3(0, 0.6, 0.25), frac(d) < 0.5) + (min(edge.x, edge.y) < 0.5 ? 0.4 : 0);
}

// The sky in direction R as one sees it: the skybox, and over it the air (SeaAirCS.hlsl). Not from the game's sky maps: they hold the
// skybox 5 times too strong and the air too weak and grey, times 2.4 for all mirrors, and in place of the sky any ship or room around
// the camera. gloss 1: sharp; a rough sea mirrors a wide part of the sky, a smaller level of the maps.
float3 MirroredSky(float3 R, float gloss, float farFactor)
{
    uint w, h, levels, boxW, boxH, boxLevels;
    SkyboxIBLCloseTex.GetDimensions(0, w, h, levels);
    float level = max((1 - gloss) * (levels - frame_.Light.SkipIBLevels), 0) + frame_.Light.SkipIBLevels;
    [branch] if (AirUp.w < 0 || Indoors)
    {
        float3 around = SampleIBL(float3(-R.x, R.y, R.z), level, farFactor) * frame_.Light.ambientSpecularFactor;
#ifdef DRY_ROOMS
        // Under a closed ceiling there is steel up there, not that sky
        [branch] if (Indoors)
            around = lerp(AmbientDiffuse(1, R, farFactor) * (frame_.Light.ambientDiffuseFactor * 0.12), around, RoomSky());
#endif
        return around;
    }
    SkyboxTex.GetDimensions(0, boxW, boxH, boxLevels);
    float3 box = SkyboxTex.SampleLevel(TextureSampler, ApplySkyboxOrientation(-R), level + max(log2((float)boxW / w), 0)).rgb * frame_.Light.skyboxBrightness;
    [branch] if (AirUp.w > 0)
        box += SeaAirMap.SampleLevel(LinearSampler, SeaAirPlace(R, AirUp.xyz), max(level - 1, 0)).rgb;
    return box;
}

#ifdef DRY_ROOMS
// Light that comes out of water into air spreads: what the water itself shines with is 1 / 1.333^2 as bright to an eye behind a
// window as to one in the water. Seen from above it is dimmed for the same reason (BodyLight in WaterRenderer.cs); without this the
// water below the line on a window outshone the sea above it, which looked like a dark strip.
static const float OutOfWater = 1 / (WATER_IOR * WATER_IOR);
#endif

// The sea leaves out the code of what a part of the screen has none of (SeaParts in Render/ShaderSet.cs): the card runs a shader the slower
// the more it could do, also what it skips. NO_SHIP: a ship's waves and foam. NO_FALLS: the rings and foam of what
// falls into the sea. NO_LAMPS: WaterLights.hlsli. NO_DEBUG: the debug views.
// NO_FLOOD: with DRY_ROOMS, the water in a flooding room.

// The first step of the sea (SeaPlacePS.hlsl): how far ahead it is, 0: not here, less than 0: seen from below; the swell there
#ifdef WATER_VOLUME
Texture2D<float> SeaDepth : register(t18);
#else
Texture2D<float> SeaDepth : register(t4);
Texture2D<float4> SeaSwell : register(t22);

// At a crest, or where the sea ends, the next pixel shows another place: that says nothing about how this one changes.
float3 ToNext(float3 change, bool same) { return same ? change : 0; }

float4 WaterSurfacePS(float4 position)
{
    float placed = SeaDepth.Load(int3(position.xy, 0)), depth = abs(placed);      // linear view depth, as compute_depth()
    float4 swell = SeaSwell.Load(int3(position.xy, 0));
    if (depth <= 0)
        discard;
    float3 ray = view_to_world(compute_screen_ray(position.xy / frame_.Screen.resolution)), P = ray * depth;
    float dist = length(P);
    float3 V = -P / max(dist, 1e-4);
    float3 up = normalize(P - PlanetCenterRadius.xyz);
    float strength = DetailParams.x;
    float seaState = DetailParams.w;
    float3 burstSlope = 0, burstShape = 0;
#ifdef DRY_ROOMS
    // M8 step 7b: the water in a flooding room (FloodPS.hlsl). No swell, only what the water coming in stirs up.
    float churned = 0, roomRise = 0;        // m over the room's level
    float2 churnedAt = 0;       // metres along two axes of the grid, for the foam to lie still in it
    bool burst = false;         // the simulation's water in it (BurstPS.hlsl), with its own shape and foam
#ifndef NO_FLOOD
    [branch] if (swell.w > 0.5 * ROOM_WATER)
    {
        Indoors = RoomWater = true;
        RoomWaterAt = P;
        RoomWaterUp = up;
        burst = swell.w > 1.5 * ROOM_WATER;
        [branch] if (burst)
        {
            // Steeper than 80 degrees, and overhanging, it is lit as if it were that steep
            burstShape = normalize(swell.xyz);
            burstSlope = up - burstShape / max(dot(burstShape, up), 0.17);
#ifndef NO_SHIP
            strength *= lerp(0.6, 0.12, RoomHigh.w);
#endif
        }
        else
        {
            uint g = (uint)swell.z;
            churned = saturate((swell.z - g) / 0.9);
            // It slopes where it meets the sea in a hole
            float3 s, t;
            LevelAxes(g, up, s, t);
            burstSlope = s * swell.x + t * swell.y;
            roomRise = swell.w - ROOM_WATER;
            float3 q = DryPoint(g, P) / length(DryRow[3 * g].xyz), a = abs(DryUp[g].xyz);
            churnedAt = a.y >= max(a.x, a.z) ? q.xz : a.x >= a.z ? q.yz : q.xy;
            strength *= lerp(0.12, 0.9, churned);
        }
        swell = 0;
        seaState = 1;
    }
#endif
#endif

#ifdef NO_DEBUG
    static const uint debugView = DEBUG_NONE;
#else
    uint debugView = (uint)DetailParams.z;
#endif
    uint2 pixel = (uint2)position.xy;
    float2 pixelF = position.xy;
    float3 localDebug = 0;
    // Seen from above or below, per pixel (M6): with the camera at the waterline the screen splits cleanly; a passing crest wets only
    // part of it. The drawn sea says which side of it is seen. (Asking the exact waves at the near plane shaded a strip of its underside
    // as if seen from the air, with a straight edge: the drawn sea is a few centimetres off them.)
    // The CPU says when the whole frame is on one side.
    bool above = abs(UnderwaterParams.x) < 0.5 ? placed > 0 : UnderwaterParams.x > 0;
    [branch] if (abs(UnderwaterParams.x) < 0.5 && dist > 10)
    {
        float under = DepthBelowSurfaceNearCamera(ray * CameraFrac.w);
        if (WavesTellSide(dist, under))
            above = under <= 0;
    }
#ifdef DRY_ROOMS
    // Seen out of a dry room, the waterline is on the window: both sides can show, wherever the camera is.
    if (DryHead.y > 0 || Indoors)
        above = placed > 0;
#endif
#ifndef NO_DEBUG
    [branch] if (debugView == DEBUG_HULL_WATER)
        return float4(HullWaterView(P), 1);
#endif

    // Thickness: water along the view ray, from the surface to the scene behind it.
    float thickness = 1e4;
    float calm = 1;
#ifdef WATER_REFRACTION
    float sceneDepth0 = SceneViewDepth(SceneDepth.Load(int3(pixel, 0)));
    thickness = min(max(sceneDepth0 - depth, 0) * dist / max(depth, 1e-3), SKY_THICKNESS);
    // Vertical water depth at the point behind.
    float3 bed0 = P * (min(sceneDepth0, 1e6) / max(depth, 1e-3));
    float vertical0 = max(dot(P - bed0, up), 0);
#endif

    // Swell (physics surface): exact analytic gradient.
    float3 grad = swell.xyz * (WaveParams.z * WaveParams.x) + burstSlope;
#ifdef NO_SHIP
    float3 hullGrad = 0;
#else
    float4 hullWater = Indoors ? 0 : HullPatchAt(P);
    float3 hullGrad = BoxAxisX.xyz * hullWater.y + BoxAxisZ.xyz * hullWater.z;
    float hullSteep = dot(hullWater.yz, hullWater.yz);
    FleetSea fleet = (FleetSea)0;       // the ships with light water
    [branch] if (FleetHead.x > 0 && !Indoors)
    {
        fleet = FleetSeaAt(P);
        [flatten] if (any(fleet.Slope != 0)) { hullGrad += fleet.Slope; hullSteep = dot(hullGrad, hullGrad); }
    }
#endif

    // Metres covered by one pixel, for filtering the detail waves: the next pixels' rays on the plane that lies on the sea here.
    float3 plane = up - (grad - dot(grad, up) * up) - hullGrad;
    float2 pixelSize = 2 / (float2(frame_.Environment.projection_matrix._11, frame_.Environment.projection_matrix._22) * frame_.Screen.resolution);
    float3 rayX = view_to_world(float3(pixelSize.x, 0, 0)), rayY = view_to_world(float3(0, -pixelSize.y, 0));
    float toPlane = dot(ray, plane), flat = 0.001 * length(ray);
    toPlane = toPlane < 0 ? min(toPlane, -flat) : max(toPlane, flat);
    float3 dPdx = (rayX - ray * (dot(rayX, plane) / toPlane)) * depth, dPdy = (rayY - ray * (dot(rayY, plane) / toPlane)) * depth;
    float footprint = max(length(dPdx), length(dPdy));
#ifndef NO_SHIP
    float foamPrint = sqrt(length(dPdx) * length(dPdy));     // at a flat angle the pattern of foam, read as coarse as a pixel is long, loses its threads
#endif
    float3 offX = ddx(P) - dPdx, offY = ddy(P) - dPdy;
    bool sameX = dot(offX, offX) < 4 * dot(dPdx, dPdx), sameY = dot(offY, offY) < 4 * dot(dPdy, dPdy);
    float crest = swell.w * WaveParams.x;

    float lostVariance = 0;
    float rippleBreakup = 0;

    // The FFT waves; without them the directional chop: sines with phases anchored at the camera in double on the CPU.
    bool fft = SeaTile.w > 0;
    SeaWaves sea = (SeaWaves)0;
    [branch] if (fft)
    {
        float scale = sqrt(seaState) * strength;
        sea = SeaWavesAt(P, dPdx, dPdy, SeaRows, SeaTile.xyz, scale, SeaRough.xyz);
        grad += sea.Long;
        lostVariance = sea.Lost + SeaRough.w * scale * scale;
        rippleBreakup = sea.Break * 0.7;
        crest += sea.Break * 0.3 * scale;
    }
    else
    [unroll]
    for (uint i = 0; i < CHOP_WAVES; i++)
    {
        float3 k = ChopK[i].xyz;
        float kl = length(k);
        float3 kh = k / kl;
        float tangential = 1 - dot(kh, up) * dot(kh, up);
        float s = ChopSlopeAmp(i) * strength * tangential;
        float kf = kl * footprint;
        float filt = exp(-kf * kf * 0.5);
        float ph = dot(k, P) + ChopK[i].w;
        float sn, cs;
        sincos(ph, sn, cs);
        grad += kh * (s * filt * cs);
        crest += (s / kl) * filt * sn;
        lostVariance += 0.5 * s * s * (1 - filt * filt);
    }

#ifndef NO_SHIP
    // M8 step 5: the water a ship pushes. Its shape is known in half a cell; from afar it turns into roughness.
    [branch] if (hullSteep > 0)
    {
        float filt = exp(-4 * footprint * footprint);
        grad += hullGrad * filt;
        lostVariance += 0.5 * hullSteep * (1 - filt * filt);
    }
#endif

#if !defined(NO_SHIP) && !defined(NO_FALLS)
    SplashWater splash = (SplashWater)0;
    [branch] if (SplashHead.x > 0 && !Indoors)
    {
        splash = SplashesAt(P, up, footprint);
        grad += splash.Slope;
        lostVariance += splash.Lost;
    }
#endif

    // Slope for the refraction shift: swell, chop (the longest FFT tile) and a ship's waves only, never calmed. The ripples change it from pixel to
    // pixel and tore submerged objects into fragments; the calming switches off at the outline of anything just
    // under the surface and made the shift jump there (M5 fix). The shift still fades at the shore through depth.
    float3 refractGrad = grad - dot(grad, up) * up;

#ifndef NO_SHIP
    // M8 step 6: the foam a ship leaves behind, and the churned water under it.
    float2 hullFoam = 0, foamAt = 0, foamRough = 0;     // foam, bubbles; metres in the world; slope
    float3 foamU = 0, foamV = 0;                        // of a room's water only: the two axes of foamAt
    [branch] if (FoamParams.x > 0)
    {
        float2 texel = HullFoamTexel(P);
        [branch] if (all(texel > 0) && all(texel < FOAM_N))
        {
            hullFoam = HullFoamAt(texel);
            foamAt = texel * FOAM_TEXEL + FoamParams.yz;
#ifdef DRY_ROOMS
            [branch] if (burst)
            {
                // The map lies level: on water that stands upright its foam's pattern would run down in streaks. There it takes the height for one
                // of its axes, from a ragged line on.
                float3 a = abs(float3(dot(BoxAxisX.xyz, burstShape), dot(BoxAxisY.xyz, burstShape), dot(BoxAxisZ.xyz, burstShape)));
                hullFoam *= 0.52;       // seen from close by, and all of the water breaks: a web on it, closed only where it crashes
                a *= 1 + 0.35 * FoamNoise(foamAt * 1.7 + 3).x * float3(1, -1, 1);
                foamU = FoamAxisU.xyz * FOAM_TEXEL; foamV = FoamAxisV.xyz * FOAM_TEXEL;
                [flatten] if (a.y < 0.8 * max(a.x, a.z))
                {
                    foamU = a.x > a.z ? BoxAxisZ.xyz : BoxAxisX.xyz; foamV = BoxAxisY.xyz;
                    foamAt = float2(a.x > a.z ? dot(BoxAxisZ, float4(P, 1)) : dot(BoxAxisX, float4(P, 1)), dot(BoxAxisY, float4(P, 1)));
                }
            }
            else
#endif
            [branch] if (RoomPlane.z > 0 && RoomPlane.z < 1 && RoomPlane.y > 0)
            {
                // The foam in a hold lies in the same map. The sea that has closed over its deck shows none of it
                float2 b = float2(dot(BoxAxisX, float4(P, 1)), dot(BoxAxisZ, float4(P, 1))), beside = max(RoomLow.xz - b, b - RoomHigh.xz);
                hullFoam *= lerp(RoomPlane.z, 1, saturate(max(beside.x, beside.y) / 0.75 + 0.5));
            }
            // Water that curls over is drawn as a steep front here: it carries the foam of the crest it falls from. Not before a room's hole: there the
            // sea is steep where it runs in smoothly, and was a white line along the hole's edge.
            float steepWater = RoomPlane.z > 0 ? 0 : length(hullWater.yz);
            [branch] if (steepWater > 0.05)
            {
                float3 uphill = (BoxAxisX.xyz * hullWater.y + BoxAxisZ.xyz * hullWater.z) / steepWater;
                float2 perMetre = float2(dot(FoamAxisU.xyz, uphill), dot(FoamAxisV.xyz, uphill));
                float carried = min(steepWater * 0.9, 1.0);
                foamAt += perMetre * (carried * FOAM_TEXEL);
                hullFoam = max(hullFoam, HullFoamAt(texel + perMetre * carried));
                float2 crestFoam = max(hullFoam, HullFoamAt(texel + perMetre * 2));     // a steep face under a white crest is breaking
                hullFoam = max(hullFoam, smoothstep(0.35, 1.0, steepWater) * smoothstep(0.03, 0.25, crestFoam.x) * float2(0.6, 0.7));
            }
            [branch] if (any(hullFoam > 0.002))
            {
                // Churned water is rough: short steep ripples where foam and bubbles are
                float churn = saturate(hullFoam.x * 0.9 + hullFoam.y * 0.8), clock = ShadingParams.w;
                foamRough = FoamRipple(foamAt * 2.3 + clock * float2(0.7, -0.5), 2.3, foamPrint) * 0.10
                    + FoamRipple(foamAt * 5.9 - clock * float2(0.6, 0.9), 5.9, foamPrint) * 0.06;
#ifdef DRY_ROOMS
                [branch] if (burst)
                    grad += (foamU * foamRough.x + foamV * foamRough.y) * churn;
                else
#endif
                grad += (FoamAxisU.xyz * foamRough.x + FoamAxisV.xyz * foamRough.y) * (FOAM_TEXEL * churn);
                lostVariance += 0.01 * churn;
            }
        }
    }
    // And that of the ships with light water: where it is thicker, with the pattern of its own map
    bool ofFleet = any(fleet.Foam > max(hullFoam, 0.002));
    [branch] if (ofFleet)
    {
        float4 map = FLEET(fleet.Ship, 5);
        hullFoam = max(hullFoam, fleet.Foam);
        foamAt = fleet.At * map.w + map.yz; foamU = FLEET(fleet.Ship, 3).xyz * map.w; foamV = FLEET(fleet.Ship, 4).xyz * map.w;
        float churn = saturate(hullFoam.x * 0.9 + hullFoam.y * 0.8), clock = ShadingParams.w;
        foamRough = FoamRipple(foamAt * 2.3 + clock * float2(0.7, -0.5), 2.3, foamPrint) * 0.10
            + FoamRipple(foamAt * 5.9 - clock * float2(0.6, 0.9), 5.9, foamPrint) * 0.06;
        grad += (foamU * foamRough.x + foamV * foamRough.y) * churn;
        lostVariance += 0.01 * churn;
    }
#ifndef NO_FALLS
    bool splashed = splash.Foam.x > hullFoam.x || splash.Foam.y > hullFoam.y;
    [branch] if (splashed)
    {
        hullFoam = max(hullFoam, splash.Foam);
        [flatten] if (splash.Foam.x > 0) { foamAt = splash.At; foamU = splash.U; foamV = splash.V; }
        float churn = saturate(hullFoam.x * 0.9 + hullFoam.y * 0.8), clock = ShadingParams.w;
        foamRough = FoamRipple(foamAt * 2.3 + clock * float2(0.7, -0.5), 2.3, footprint) * 0.10
            + FoamRipple(foamAt * 5.9 - clock * float2(0.6, 0.9), 5.9, footprint) * 0.06;
        grad += (foamU * foamRough.x + foamV * foamRough.y) * churn;
        lostVariance += 0.01 * churn;
    }
#endif
#endif

#ifdef DRY_ROOMS
    [branch] if (churned > 0.01)
    {
        // Short steep ripples, as in the water a ship churns up
        float clock = ShadingParams.w;
        float2 rough = FoamNoise(churnedAt * 1.3 + clock * float2(1.1, -0.8)).yz * 0.16 + FoamNoise(churnedAt * 3.7 - clock * float2(0.9, 1.4)).yz * 0.08 * saturate(1 - footprint * 3);
        float3 side = normalize(cross(up, abs(up.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
        grad += (side * rough.x + cross(up, side) * rough.y) * churned;
        lostVariance += 0.015 * churned;
    }
#endif

#ifdef WATER_REFRACTION
    // Refraction (M5 rework): one uniform shift for the whole surface, from the smooth slope (swell + chop) and the
    // surface's own distance only, so it is continuous across the screen and a submerged object moves as one piece
    // with the seabed around it. Earlier versions scaled the shift by the depth behind each pixel; that jumps at
    // every object outline and drew two sliced copies of characters and blocks. A sample is rejected (this pixel's
    // own scene is used) only if it lies in front of the water or above the surface. Everything else that depends
    // on what is behind the water (calming, soft edge, absorption path, caustics) is taken from this sample, so
    // none of it outlines an object at its unshifted place.
    float2 res = frame_.Screen.resolution;
    float2 uv0 = position.xy / res;
    float2 shift = 0;
    bool reject = true;
    float sceneDepth = sceneDepth0;               // linear view depth of what this pixel shows through the water
    float3 behind = bed0;                         // that point, camera-relative world
    float verticalBehind = vertical0;             // its depth below the surface
    float3 sceneRaw = 0;                          // its colour (scene copy), before any water effect
    if (above)
    {
        float3 slopeView = world_to_view(normalize(up - refractGrad) - up);
        // Shift (uv) = slope x WaterParams.x metres, projected at the surface's distance; the distance is floored
        // and the shift capped so water right in front of the lens does not swim (M5 fix).
        shift = float2(slopeView.x, -slopeView.y) * (WaterParams.x * 0.5)
            * float2(frame_.Environment.projection_matrix._11, frame_.Environment.projection_matrix._22) / max(depth, 1.5);
        float len = length(shift);
        shift *= min(1, 0.04 / max(len, 1e-6));
#ifdef DRY_ROOMS
        // Water that bursts in clings to the wall beside its hole as a film, steep and thin: the hole stood shifted on that wall, bright and ragged
        [flatten] if (burst)
            shift *= saturate(sceneDepth0 - depth);
#endif
        float2 uv = saturate(uv0 + shift);
        float shiftedDepth;
        float3 q;
        float dShifted = SceneVerticalDepth(uv, P, up, shiftedDepth, q);
        reject = shiftedDepth < depth || dShifted < 0.02;
        if (reject)
            sceneRaw = SceneColor.Load(int3(pixel, 0)).rgb;
        else
        {
            sceneRaw = SceneColor.SampleLevel(LinearSampler, CopyUv(uv), 0).rgb;
            sceneDepth = shiftedDepth;
            behind = q;
            verticalBehind = dShifted;
        }
    }
    // Water along the refracted view path, from the surface to what is seen behind it.
    float pathBehind = min(sceneDepth >= 1e6 ? SKY_THICKNESS : length(behind - P), SKY_THICKNESS);
#ifdef DRY_ROOMS
    // The part inside a watertight room is no water (seen from above through a window or a hatch of glass).
    float3 intoWater = normalize(behind - P + V * -1e-4);
    float unusedLead;
    // Where it slopes up to a hole it stands over its room's level: down to that all is water, though the room's cells say air
    float raisedPath = roomRise > 0 ? min(roomRise / max(-dot(intoWater, up), 0.05), pathBehind) : 0;
    bool behindDry = !burst && raisedPath < pathBehind && DryAt(behind - intoWater * 0.02);
    [branch] if (!burst && raisedPath < pathBehind)
        pathBehind = max(pathBehind - DryAlong(P, intoWater, raisedPath, pathBehind, unusedLead), 0);
#endif
    // Calm the shallows: normals and specular settle where the water thins to nothing.
    calm = above ? saturate(pathBehind / (WaterParams.y * 2.5)) : 1;
#endif

    // Two scrolling procedural ripple layers (3D gradient noise, lattice split at the camera).
    grad += sea.Slope - sea.Long;
    [branch] if (QualityParams.w > 0 && !fft)
    [unroll]
    for (uint r = 0; r < RIPPLE_LAYERS; r++)
    {
        float f = RippleCell[r].w;
        float h = RippleFrac[r].w * strength;
        float kf = f * footprint * 2.0;
        float filt = exp(-kf * kf * 0.5);
        float slope = h * f * 2.0;
        lostVariance += 0.5 * slope * slope * (1 - filt * filt);
        // Far away the layer is filtered out entirely: skip its noise (M5 cost).
        [branch] if (filt > 0.01)
        {
            float4 g = WaveNoiseGrad(asint(RippleCell[r].xyz), RippleFrac[r].xyz + P * f);
            grad += g.xyz * (f * h * filt);
            rippleBreakup += g.w;
        }
    }

    grad *= calm;
    float3 tangentGrad = grad - dot(grad, up) * up;
    float3 n = normalize(up - tangentGrad);

    // From below the surface, shade the side facing the camera.
    if (!above)
    {
        n = -n;
        up = -up;
    }

    // Gloss: base roughness + unresolved detail + how much the normal changes across the pixel.
    // Not the FFT waves': what a pixel cannot show of those is known (sea.Lost).
    float3 shape = fft ? refractGrad * calm : n, dnx = ToNext(ddx(shape), sameX), dny = ToNext(ddy(shape), sameY);
    float pixelVariance = 0.5 * (dot(dnx, dnx) + dot(dny, dny));
    float variance = ShadingParams.y + lostVariance + pixelVariance;
    float gloss = GlossFromVariance(variance);

    // A crest higher than the eye shows its near side, but the smooth normal can still point away from the viewer there.
    // Then Fresnel is 1 and the mirrored ray runs below the horizon, where there is no sky to mirror. Turn such a normal
    // just far enough to face the viewer. After the gloss, which must not see the bend.
    if (above)
        n = normalize(n + V * max(0.02 - dot(n, V), 0));

    float ambientFarFactor = GetAmbientFarFactor(depth);
    int shadowMap;
    float shadow = SunShadow(P, pixel, shadowMap);

    // Water body: a dark dielectric with the mod's sea colour as albedo.
    SurfaceInterface surface = (SurfaceInterface)0;
    float3 albedo = SeaColor.rgb * ShadingParams.x;
    if (debugView == DEBUG_LIGHTING)
        albedo = 0.5;
    surface.base_color = albedo;
    surface.albedo = albedo;
    surface.metalness = 0;
    surface.f0 = 0.02;
    surface.gloss = gloss;
    surface.ao = 1;
    surface.ao_original = 1;
    surface.position = P;
    surface.N = n;
    surface.V = V;
    surface.depth = depth;

    // M7: local light on foam, for both foams; filled with the highlights (one spot-shadow lookup per light for both).
    float3 localFoam = 0, lampGlow = 0;
    // Foam from below is lit through itself, and by the water under it
    float3 upAir = above ? up : -up, waterOnFoam = 0;
    float3 shaded = 0;
    float3 debugOut = -1;
    float edgeWeight = 1;
    float3 sceneBehind = 0;
#ifdef WATER_REFRACTION
    // Ships, cliffs and shores in the mirror (PLAN 5.8, M5), rgb already times a. Out here, as the change of the normal to the next pixel
    // needs all four pixels of a square. Looking steeply down almost nothing is mirrored: no need to look.
    float mirrors = SeaMirrors(dot(n, V), variance);
    float3 facing = SeaFacing(n, V, variance), facingX = ToNext(ddx_fine(facing), sameX), facingY = ToNext(ddy_fine(facing), sameY);
    float4 mirrored = 0;
    [branch] if (above && QualityParams.x > 0 && mirrors > 0.025 && !Indoors)
    {
        MirrorLevel level = { (uint)QualityParams.x, (uint)SkyParams.x, QualityParams.y, MirrorPlace.xy, MirrorPlace.zw };
        mirrored = SeaMirror(P, V, facing, facingX, facingY, up, variance, level) * saturate((mirrors - 0.025) / 0.01);
    }

    if (above && debugView != DEBUG_LIGHTING)
    {
        // Light reaching into the water body: sun x shadow on the surface plus sky light (PLAN 5.7).
        float3 toSun = -frame_.Light.directionalLightVec;
        float sunUp = saturate(dot(toSun, up));
        float3 sunLight = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow;
        float3 bodyLight = sunLight * sunUp / M_PI + SkyLight(up, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;
        // What shines out of the water comes from metres below, where sunlight that went in beside a shadow arrives too: a
        // ship's shadow on deep water is only a little darker, a mountain's as dark as ever (SeaShadePS.hlsl).
        float3 waterLight = bodyLight;
        float ownPath = pathBehind;         // of that, in the water this is the surface of
#ifdef DRY_ROOMS
        float pane = 1;                     // what a window behind this water lets through
        float3 air = 0;                     // the game lays the sky's air over the picture after the sea, so not behind this water
        // Through a room's hole one looks on into the sea: that part shines as in the window beside it (UnderwaterVolumePS)
        float3 beyond = 0;
        [branch] if (Indoors)
        {
            float3 on = normalize(behind - P - V * 1e-4);
            float s0 = 0, s1 = min(0.98 * pathBehind, 40);
            [branch] if (!RoomAt(P + on * s1))
            {
                [loop] for (int i = 0; i < 7; i++)
                {
                    float m = 0.5 * (s0 + s1);
                    if (RoomAt(P + on * m)) s0 = m;
                    else s1 = m;
                }
                ownPath = s1;
                // Out over the sea it is air first, and a view that rises leaves the sea again
                float deepOut = UnderwaterParams.y - dot(up, P + on * s1), climb = dot(on, up), sea = pathBehind - s1;
                if (deepOut < 0)
                    sea = climb < -1e-3 ? max(sea + deepOut / -climb, 0) : 0;
                else if (climb > 1e-3)
                    sea = min(sea, deepOut / climb);
                pathBehind = s1 + sea;
                // From under the sea's surface the sky shows only steeply up; flatter, that mirrors the water
                float open = deepOut < 0 ? 1 : saturate((climb - 0.6) * 5);
                [branch] if (sceneDepth >= 1e6 && AirUp.w > 0 && climb > 0 && open > 0)
                    air = open * SeaAirMap.SampleLevel(LinearSampler, SeaAirPlace(on, AirUp.xyz), 0).rgb;
                float3 daylight = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * sunUp / M_PI + SkyLight(up, 1) * frame_.Light.ambientDiffuseFactor;
                beyond = WaterInScatter(daylight, max(deepOut, 0), climb, sea) * OutOfWater * exp(-Absorption.rgb * s1);
            }
            sceneRaw += air;
            float paneAt = SceneViewDepth(PaneDepth.Load(int3(reject ? pixel : (uint2)(saturate(uv0 + shift) * res), 0)));
            if (paneAt > depth && paneAt < sceneDepth)
                pane = PaneLight;
            beyond *= pane;
            // A room's water shines by the sun that gets into the room, as seen from under it (UnderwaterVolumePS). The points beside this one, as
            // for the open sea, found a sunlit window sill metres off and drew its shape on the water.
            waterLight = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * (RoomSun * sunUp / M_PI)
                + SkyLight(up, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;
        }
#endif
        float inShade = 1 - shadow;         // what the water here is short of light
#ifndef NO_SHADOWS
        [branch] if (!Indoors && SeaColor.w > 0 && sunUp > 0)
        {
            // One place in the water after another, not the surface's own shadow: that is one more outline, beside the one on the seabed
            float lit = SunInWater(position.xy, shadow);
            waterLight += frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * ((lit - shadow) * 0.95 * sunUp / M_PI);
            inShade = 1 - lit;
        }
#endif

        // Deep water: nothing behind survives the absorption (< 0.1 %): skip the seabed and caustics (M5 cost).
        float minSigma = min(Absorption.r, min(Absorption.g, Absorption.b));
        float path = pathBehind;
        bool deep = minSigma * path > 7;
        float3 refracted = deep ? 0 : sceneRaw;
        float3 bed = behind;
        float vertical = max(verticalBehind, 0);

        // Caustics on the sunlit seabed, projected along the sun, faded with depth and distance.
        float caustic = 0;
        // Only where the seabed still shows through (light down and back up loses < 99 %).
#ifdef DRY_ROOMS
        [branch] if (!behindDry && WaterParams.w > 0 && !deep && path < 60 && minSigma * (path + vertical) < 4.6 && dist < 300 && sunUp > 0.05)
#else
        [branch] if (WaterParams.w > 0 && !deep && path < 60 && minSigma * (path + vertical) < 4.6 && dist < 300 && sunUp > 0.05)
#endif
        {
            float3 entry = bed + toSun * (vertical / max(sunUp, 0.2));
            caustic = CausticPattern(entry) * exp(-vertical / 5) * saturate(vertical / 0.3)
                * saturate(1 - dist / 300) * sunUp;
            // Shadowed only by the seabed's own shadow lookup: its sun ray is what reaches the bed. The shadow
            // at the viewed surface point is on a different ray and drew a second, offset silhouette (M5 fix).
            [branch] if (caustic > 0.01)
            {
#ifndef NO_SHADOWS
                [branch] if (SkyParams.y > 0)
                    caustic *= (reject ? SunMask.Load(int3(pixel, 0)) : SunMask.SampleLevel(LinearSampler, CopyUv(saturate(uv0 + shift)), 0));
                else
#endif
                    caustic *= SunShadowBeside(bed, shadowMap);
            }
            refracted *= 1 + caustic * 1.5;
        }

#ifdef DRY_ROOMS
        refracted *= pane;
#endif
        // Beer-Lambert over the view path, plus the vertical path of the light reaching the seabed.
        float3 transmit = exp(-Absorption.rgb * path);
        float3 seabedLight = exp(-Absorption.rgb * vertical);
        // What stands in the shade under water still gets the light of the water around it (0.4: a painted hull). Not at the
        // waterline itself, or it would part from the dry hull above.
        float bounced = min(0.6 * inShade, 0.4) * saturate(vertical * 3);
        float3 body = refracted * seabedLight * transmit + ScatterColor.rgb * SkyParams.z * waterLight * (1 - (ownPath < pathBehind ? exp(-Absorption.rgb * ownPath) : transmit * (1 - bounced)));
#ifdef DRY_ROOMS
        body += beyond;
#endif
        // M7: light of the local lights scattered by the water under the surface, along the straight view ray (the seabed
        // and the lamps are drawn at their true place, PLAN 16.3 D3).
        float3 glow = LocalLightsInScatter(P, P / dist, min(pathBehind, 200), pixelF);
        body += glow;
        lampGlow = glow;
        localDebug += glow;

        // Surface reflection on top, weighted by what a sea this rough mirrors. The body loses this much and no more, or light
        // goes missing (a dark strip along the horizon).
        float F = mirrors;
        SurfaceInterface specSurface = surface;
        specSurface.albedo = 0;
        specSurface.base_color = 0;
        specSurface.gloss = lerp(saturate(gloss * 0.6), gloss, calm);
        // A mirrored ray that dives meets the next wave, which mirrors the sky low over the horizon: keep it above the water
        // (below the horizon the sky map holds the dark ground).
        float3 R = reflect(-V, facing);
        R = normalize(R + up * max(0.02 - dot(R, up), 0));
        float3 skyReflection = MirroredSky(R, specSurface.gloss, ambientFarFactor) * F;
        // Ships and shores stand before that sky
        skyReflection = skyReflection * (1 - mirrored.a) + mirrored.rgb * F;
        float3 reflection = skyReflection + sunLight * SeaGlitter(n, V, toSun, variance);
        // M7: highlights of the local lights, stretched by the waves like the sun's.
        float3 lightSpec = LocalLightsSurfaceAndFoam(specSurface, variance, up, pixelF, localFoam);
        reflection += lightSpec;
        localDebug += lightSpec;
        shaded = body * (1 - F) + reflection;

        // Shore foam (PLAN 5.7, 5.9), measured by the vertical water depth at the unshifted point behind, a
        // property of the world point. On a beach that varies slowly; on a vertical face (hull, block, rock) it
        // grows at once below the waterline, so faces get only a thin line.
        // Looking level through a wave, the point behind can be an island a kilometre on, or a beach far beyond the wave: its foam was drawn on
        // that wave, as a white line at eye level. After a long way through the water, take the depth right here: the bed seen half a metre
        // under this point, and how it rises from there to the point behind.
        float shoal = vertical0, longWay = saturate(thickness / max(4, 0.5 * dist) - 1);
        [branch] if (longWay > 0 && vertical0 < 0.5)
        {
            float unusedDepth;
            float3 bedBelow;
            float2 uvBelow = saturate(ProjectToUv(P - up * 0.5, unusedDepth));
            float deepBelow = SceneVerticalDepth(uvBelow, P, up, unusedDepth, bedBelow), wayBelow = dot(P - bedBelow, V);
            float rise = max(deepBelow - dot(P - bed0, up), 0) / max(thickness - wayBelow, 1);
            shoal = lerp(vertical0, max(deepBelow + rise * wayBelow, 0), longWay);
        }
        float foamAmount = Indoors ? 0 : ShoreFoam(P, shoal, footprint, seaState) * saturate(DetailParams.y);
        float3 foamLit = ShadingParams.z * (bodyLight + localFoam);
        shaded = lerp(shaded, foamLit, foamAmount);

        // Soft edge (applied after fog, since the scene copy is already fogged): fade to the unshifted
        // scene at the waterline and where the view-ray thickness goes to zero.
        // A ray that climbs through a crest above the eye has no seabed behind it but the sky, at no depth at all: there the
        // way through the water counts, or the crest is drawn as clear as the last film on a beach (M8: a black band at eye
        // level, the raw sky without its air).
        float edgeV = smoothstep(0, 0.02, max(vertical, path * 0.02));
        float edgeT = saturate(path / WaterParams.y);
        edgeWeight = edgeV * edgeT * edgeT * (3 - 2 * edgeT);
        // What the fade reveals: the refracted scene, going to the unshifted one in the last 10 cm of depth so a
        // beach meets the dry land without a seam.
#ifdef DRY_ROOMS
        sceneBehind = lerp(SceneColor.Load(int3(pixel, 0)).rgb + air, sceneRaw, saturate(vertical / 0.1)) * pane;
#else
        sceneBehind = lerp(SceneColor.Load(int3(pixel, 0)).rgb, sceneRaw, saturate(vertical / 0.1));
#endif
        if (debugView == DEBUG_THICKNESS)
            debugOut = float3(saturate(thickness / 2), saturate(thickness / 10), saturate(thickness / 50));
        else if (debugView == DEBUG_REFRACTION)
            debugOut = reject ? float3(1, 0, 0) : float3(0, saturate(length(shift * res) / 20), deep ? 0.3 : 0);
        else if (debugView == DEBUG_CAUSTICS)
            debugOut = caustic;
        else if (debugView == DEBUG_REFLECTIONS)
            debugOut = QualityParams.x > 0 ? float3(mirrored.a, mirrored.a > 0 ? 0.25 : 0, mirrored.a > 0 ? 0 : 0.35) : float3(0.3, 0, 0.3);
    }
    else if (!above && debugView != DEBUG_LIGHTING)
    {
        // The surface seen from below (M6). n and up point down, into the water and towards the camera.
        // Seen from below, refraction near the critical angle magnifies every tilt of the surface: the window's edge
        // breaks up and wobbles with the waves, and patches outside it let light through. Tilt the normal more than
        // from above so the window is alive, not a clean circle.
        float3 nb = -normalize(upAir - tangentGrad * (fft ? 1.4 : 2.5));      // the FFT waves are steeper
        float cosI = saturate(dot(nb, V));
        float3 T = refract(-V, nb, WATER_IOR);   // into the air; zero beyond the critical angle (~48.6 deg): Snell's window
        bool tir = dot(T, T) < 1e-6;
        // Rough water spreads the window's edge: average the Fresnel term over the spread of surface tilts in the pixel.
        float spread = min(0.06 + 2 * sqrt(variance), 0.25);
        float F = (FresnelWaterToAir(saturate(cosI - spread)) + FresnelWaterToAir(cosI) + FresnelWaterToAir(saturate(cosI + spread))) / 3;
        // Just outside the window, the light that still gets through comes from the horizon, along the surface.
        if (tir)
            T = normalize(-V + cosI * nb + upAir * 0.02);
        float3 toSun = -frame_.Light.directionalLightVec;
        float3 sunHere = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor, sunLight = sunHere * shadow;
        // Outside the window (and the Fresnel part inside it) the surface mirrors the water body below: the M4
        // in-scattered sea colour, lit by the sun through the surface and the sky. That is a lot of water: what shades this point of the
        // surface does not shade it, as in the volume pass, which draws the same water beside it. (A dark band beside a wall or a hull.)
        float bodySun = 1;
#ifdef DRY_ROOMS
        if (Indoors)
            bodySun = RoomSun;
#endif
        float3 bodyLight = sunHere * bodySun * saturate(dot(toSun, upAir)) / M_PI
            + SkyLight(upAir, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;
        // The reflected ray runs down into an endless water body from depth 0.
        float3 R = reflect(-V, nb);
        float3 waterBody = WaterInScatter(bodyLight, Indoors ? max(UnderwaterParams.y - dot(upAir, P), 0) : 0, min(dot(R, upAir), 0), 1e4);
#ifdef DRY_ROOMS
        [branch] if (DryAt(V * -CameraFrac.w))
            waterBody *= OutOfWater;    // seen out of a room, as the water before it
#endif
        waterOnFoam = waterBody;
        float3 through = 0;
        float copyWeight = 0;
        [branch] if (F < 0.999)
        {
            // Inside the window: the world above the water along the refracted ray. The sky comes from the game's
            // sky probes (the scene copy is taken before the atmosphere, so its sky is not the final one); the shore
            // and anything else above the water from the scene copy, where the ray lands on screen.
            float3 airView = MirroredSky(T, 1, ambientFarFactor);
            float projDepth;
            float2 uvT = ProjectToUv(P + T * 60, projDepth);
            [branch] if (projDepth > 0 && all(uvT > 0) && all(uvT < 1))
            {
                float vd;
                float3 qs;
                float below = SceneVerticalDepth(uvT, P, upAir, vd, qs);
                float2 edge = saturate(min(uvT, 1 - uvT) / 0.05);
                copyWeight = (below < -0.05 && vd < 1e6) ? edge.x * edge.y : 0;
                airView = lerp(airView, SceneColor.SampleLevel(LinearSampler, CopyUv(uvT), 0).rgb, copyWeight);
            }
            // The sun seen through the surface: a lobe around the refracted ray, as sharp as the surface is smooth.
            float spec = clamp(2 / max(variance, 1e-6) - 2, 4, 4000);
            float sunLobe = pow(saturate(dot(T, toSun)), spec) * (spec + 2) / (2 * M_PI);
            // M7: lamps above the water, seen through the window the same way.
            float3 lampsAbove = LocalLightsThroughWindow(P, T, spec, pixelF);
            through = airView + sunLight * sunLobe + lampsAbove;
            localDebug += lampsAbove * (1 - F);
        }
        shaded = through * (1 - F) + waterBody * F;
        // M7: lamps under the water mirror in the underside (water-to-air Fresnel: total internal reflection outside the window).
        SurfaceInterface underside = surface;
        underside.N = nb;
        underside.albedo = 0;
        underside.base_color = 0;
        bool foamThere = seaState > 0.3;
#ifndef NO_SHIP
        foamThere = foamThere || hullFoam.x > HULL_FOAM_LEAST;
#endif
        float3 lampsBelow = LocalLightsUnderside(underside, up, pixelF, foamThere, localFoam);
        shaded += lampsBelow;
        localDebug += lampsBelow;
        if (debugView == DEBUG_UNDERWATER)
            debugOut = float3(F, copyWeight, 1);
    }
    else
#endif
    {
        shaded += albedo * SkyLight(n, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;
        if (debugView == DEBUG_LIGHTING)
            shaded += MainDirectionalLight(surface) * shadow;
        else
        {
            // The same light as above, without what shows through. What the water sends back comes from metres below here, too: with the surface's
            // own shadow a ship's was a dark blue patch, cut out sharp
            float3 toSun = -frame_.Light.directionalLightVec;
            float3 sunLight = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow;
            float3 sunBelow = sunLight;
#ifndef NO_SHADOWS
            [branch] if (!Indoors && SeaColor.w > 0 && dot(toSun, up) > 0)
                sunBelow = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * lerp(shadow, SunInWater(position.xy, shadow), 0.95);
#endif
            float F = SeaMirrors(dot(n, V), variance);
            float3 R = reflect(-V, SeaFacing(n, V, variance));
            R = normalize(R + up * max(0.02 - dot(R, up), 0));
            shaded = (shaded + albedo * sunBelow * saturate(dot(toSun, n)) / M_PI) * (1 - F)
                + MirroredSky(R, gloss, ambientFarFactor) * F + sunLight * SeaGlitter(n, V, toSun, variance);
        }
        // M7: highlights of the local lights on the opaque sea.
        float3 lights = LocalLightsSurfaceAndFoam(surface, variance, up, pixelF, localFoam);
        shaded += lights;
        localDebug += lights;
    }

    // Crest foam: high and steep swell + chop, broken up by the ripples. Lit diffusely only.
    float chopAmp = 0;
    [unroll]
    for (uint c = 0; c < CHOP_WAVES; c++)
        chopAmp += ChopSlopeAmp(c) * strength / length(ChopK[c].xyz);
    float crestNorm = crest / max(WaveParams.x + chopAmp, 0.05);
    if (fft)
        chopAmp = 0.8 * strength * sqrt(seaState);
    float steep = length(fft ? refractGrad * calm : tangentGrad);
    float foam = smoothstep(0.35, 0.8, crestNorm) * saturate(0.4 + steep * 4);
    foam *= saturate(0.45 + 0.9 * rippleBreakup);
    foam *= DetailParams.y * saturate(seaState - 0.3) * calm;
    foam = Indoors ? 0 : saturate(foam);

    // Sub-surface glow (PLAN 5.9): sunlight passing through a backlit crest towards the eye. Strongest
    // looking towards a low sun, on the upper part of high and steep crests; lit by sun x shadow, tinted by the sea
    // colour, leaving the water through the surface (1 - Fresnel).
    // M7 fix: the first form (a cos^4 lobe, the upper half of every wave, boosted at grazing angles, tint pushed towards
    // green) lit most of the sea in front of a low sun, far brighter than the water body there: a green haze over the
    // waves at dusk instead of glowing crests.
    [branch] if (above && QualityParams.z > 0 && debugView != DEBUG_LIGHTING && !Indoors)
    {
        float3 toSunG = -frame_.Light.directionalLightVec;
        float back = saturate(dot(-V, toSunG));
        back *= back; back *= back; back *= back;                // ~cos^8 lobe around the sun direction
        float sunAboveHorizon = saturate(dot(toSunG, up) * 5 + 0.2);
        float lowSun = 1 - 0.6 * saturate(dot(toSunG, up));     // a high sun shines down, not through
        float crestShape = smoothstep(0.25, 0.75, crestNorm) * saturate(steep * 6);
        float exitF = 0.02 + 0.98 * pow(1 - saturate(dot(n, V)), 5);
        float3 tint = SeaColor.rgb / max(max(SeaColor.r, SeaColor.g), max(SeaColor.b, 1e-3));
        float3 sunL = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor;
        float glow = QualityParams.z * back * sunAboveHorizon * lowSun * crestShape * (1 - exitF) * calm;
        shaded += sunL * shadow * tint * glow * 0.06 * (1 - foam);
    }

    if (foam > 0)
    {
        float3 foamAlbedo = ShadingParams.z;
        float ln = saturate(dot(-frame_.Light.directionalLightVec, upAir)), lets = above ? 1 : FOAM_LETS;
        float3 foamLit = foamAlbedo * lets / M_PI * ln * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow
            + foamAlbedo * lets * SkyLight(upAir, ambientFarFactor) * frame_.Light.ambientDiffuseFactor
            + foamAlbedo * (localFoam + waterOnFoam);
        shaded = lerp(shaded, foamLit, foam);
    }

#ifndef NO_SHIP
    [branch] if (any(hullFoam > 0.002) && debugView != DEBUG_LIGHTING)
    {
        float3 sunE = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow / M_PI;
        float3 skyE = SkyLight(upAir, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;
        // Bubbles under the surface scatter light back before the water can swallow it: paler water, in the sea's own tint
        float3 pale = lerp(SeaColor.rgb / max(max(SeaColor.r, SeaColor.g), max(SeaColor.b, 1e-3)), 1, 0.25) * 0.14;
        // (From below they are between the surface and the eye: HullBubbles.)
        if (above)
            shaded += pale * (hullFoam.y * saturate(DetailParams.y)) * (sunE * saturate(dot(-frame_.Light.directionalLightVec, up)) + skyE + localFoam);
        // Thinner than this it covers nothing, and its pattern is most of what foam costs
        [branch] if (hullFoam.x > HULL_FOAM_LEAST)
        {
        float4 pattern = FoamPatternAt(foamAt, foamPrint);
        float cover = HullFoamCover(pattern, hullFoam.x, footprint) * saturate(DetailParams.y);
        float grain = 0.86 + 0.14 * pattern.w, heap = saturate(hullFoam.x * 1.6 - 0.2);
        float3 white;
        // From below the light comes through it: a thread glows brighter than the sky through the waves, a heap is grey. Its hollows and heaps are on the other side
        [branch] if (!above)
            white = ShadingParams.z * grain * (lerp(1, 0.3, heap) * (sunE * saturate(dot(-frame_.Light.directionalLightVec, upAir)) + skyE) + localFoam + waterOnFoam);
        else
        {
        // Foam is a thick layer: it shades itself
        float2 here = HullFoamTexel(P);
        float2 rise = HullFoamRise(here);
        [branch] if (ofFleet)
            rise = FleetFoamRise(P, fleet.Ship);
        rise = rise * 0.8 + 0.35 * foamRough + FoamHeapSlope(foamAt, foamPrint) * heap;
        float3 fn = normalize(n - (FoamAxisU.xyz * rise.x + FoamAxisV.xyz * rise.y) * FOAM_TEXEL);
        [flatten] if (ofFleet)
            fn = normalize(n - foamU * rise.x - foamV * rise.y);
#ifndef NO_FALLS
        [flatten] if (splashed)
            fn = normalize(n - foamU * rise.x - foamV * rise.y);
#endif
#ifdef DRY_ROOMS
        [branch] if (burst)
            fn = normalize(burstShape - foamU * rise.x - foamV * rise.y);
#endif
#ifdef DRY_ROOMS
        [branch] if (burst)
            pattern.z = 0.6 + 0.4 * pattern.z;
#endif
        // Closed foam is wet: less white than a thread on dark water, its hollows more so, with some of the water's blue
        float3 tone = lerp(1, lerp(float3(0.35, 0.40, 0.42), 0.88, pattern.z), heap);
        // Lamps' light in the water comes up through it: against a lamp it lay on the glowing sea like dirt
        white = ShadingParams.z * grain * (tone * (sunE * saturate(dot(-frame_.Light.directionalLightVec, fn)) + skyE + localFoam) + lampGlow);
        }
        shaded = lerp(shaded, white, cover);
        foam = max(foam, cover);
        }
    }
#endif

#ifdef DRY_ROOMS
    [branch] if (churned > 0.02 && debugView != DEBUG_LIGHTING)
    {
        foam = HullFoamCover(FoamPatternAt(churnedAt, footprint), churned * 0.5, footprint) * saturate(DetailParams.y);
        shaded = lerp(shaded, ShadingParams.z * (SkyLight(upAir, ambientFarFactor) * frame_.Light.ambientDiffuseFactor * (above ? 1 : FOAM_LETS) + localFoam + waterOnFoam), foam);
    }
#endif

    if (debugView == DEBUG_LOCAL_LIGHTS)
        return float4(localDebug, 1);
    if (debugOut.x >= 0)
        return float4(debugOut, 1);
    if (debugView >= DEBUG_THICKNESS && debugView != DEBUG_UNDERWATER)
        return float4(0.3, 0, 0.3, 1); // view needs Refraction (and the camera above the water)
    if (debugView == DEBUG_SHADOW)
        return float4(shadow.xxx, 1);
    if (debugView == DEBUG_NORMALS)
        return float4(n * 0.5 + 0.5, 1);
    if (debugView == DEBUG_GLOSS)
        return float4(gloss.xxx, 1);
    if (debugView == DEBUG_FOAM)
        return float4(foam.xxx, 1);

    return float4(lerp(sceneBehind, Fog(shaded, depth), edgeWeight), 1);
}
#endif

#ifdef WATER_VOLUME
#include <GBuffer/GBuffer.hlsli>
// M7: the LBuffer copy taken before the game's directional pass: the point and spot light only (LocalLightSplit.cs).
Texture2D<float4> WaterLocalLight : register(t31);

// Underwater volume pass (M6): a full-screen pass right after the atmosphere. For every pixel whose near-plane point
// is under the water: absorption and in-scattering over the water along the view ray, from the camera to what the
// ray meets first (the seabed, an object, or the sea surface from below, which the surface pass already shaded).
// Underwater scene points also lose the light on its way down from the surface and get caustics. Output with
// dual-source blending: LBuffer = LBuffer * Transmit + InScatter.
struct VolumeOut
{
    float4 InScatter : SV_Target0;
    float4 Transmit : SV_Target1;
};

VolumeOut UnderwaterVolumePS(float4 position)
{
    VolumeOut o;
    o.InScatter = 0;
    o.Transmit = 1;
    uint2 pixel = (uint2)position.xy;
    float2 uv = position.xy / frame_.Screen.resolution;
    uint debugView = (uint)DetailParams.z;
    float3 ray = view_to_world(compute_screen_ray(uv)); // camera-relative, per metre of view depth
    float3 upC = -normalize(PlanetCenterRadius.xyz);
#ifdef WATER_GLASS
    // Once more after the game drew its glass, for the water before that alone (WaterRenderer.DrawBeforeGlass): the main depth is then the glass's.
    // A shader of its own, so that it fails alone. It needs no shadows.
    static const bool glass = true;
    {
        float paneAt = SceneViewDepth(MainDepth.Load(int3(pixel, 0))), seaAt = abs(SeaDepth.Load(int3(pixel, 0)));
        [branch] if (paneAt > SceneViewDepth(SceneDepth.Load(int3(pixel, 0))) || seaAt > 0 && paneAt > seaAt)
            return o;       // behind something: not in the picture
    }
#else
    static const bool glass = false;
#endif
#ifdef DRY_ROOMS
    // M8 step 4: out of a watertight room the water begins where the view leaves it, at the window's glass, if that point
    // is under the sea there. So the waterline is a line on the window: air above it, water below.
    float tNear = CameraFrac.w * length(ray);
    float tHit = max(SceneViewDepth(MainDepth.Load(int3(pixel, 0))) * length(ray), tNear);
    float3 dir = ray / length(ray);
    // An eye over the sea looks down into an open hold and out of its window under water: the sea is cut out in there, so nothing on the way
    // shows that the water begins. It does where the view leaves the hold, as for an eye in it. from: where the view is as deep as the sea is high.
    float from = tNear, down = -dot(dir, upC);
    [branch] if (DryHead.w == 0 && down > 1e-3 && UnderwaterParams.x > -0.5 && SeaDepth.Load(int3(pixel, 0)) == 0)
    {
        float over = -UnderwaterParams.y - down * tNear;
        [branch] if (UnderwaterParams.x < 0.5)
            over = -DepthBelowSurfaceNearCamera(dir * tNear);
        float at = tNear + over / down;
        [branch] if (over > 0 && at < tHit)
        {
            at -= DepthUnderSea(dir * at) / down;
            // A hand before that, too: the drawn sea is a few centimetres off, and at the window it may be this side of the glass or that
            [loop] for (int i = 0; i < 2 && from == tNear && at < tHit; i++)
            {
                float t = max(at - (1 - i) * 0.1 / down, tNear);
                if (DryAt(dir * t))
                    from = t;
            }
        }
    }
    bool hold = from > tNear;
    [branch] if (!hold) FindBurst(dir * tNear);
    // All the rest of what an eye over the sea sees has no water before it that the sea's surface does not draw
    [branch] if (!hold && DryHead.w == 0 && BurstSide <= 0 && UnderwaterParams.x > 0.5)
        return o;
    float lead;
    float dryPath = DryAlong(0, dir, from, min(tHit, SKY_THICKNESS), lead);
    float tStart = from + lead;
    // The view ends inside the room: no water on the way at all.
    // The water in a flooding room ends the view, too, as exactly as the depth map knows it.
    bool allDry = lead > 0 && tHit - tStart < 0.01 + (DryHead.z > 0 ? 0.01 * tHit : 0);
    [branch] if (allDry && tHit < SKY_THICKNESS && debugView == DEBUG_NONE)
    {
        [branch] if (glass)
            return o;
        // So do most views in there: only less daylight the deeper the point is. What follows would come to the same at twice the cost.
        float deep = UnderwaterParams.y - dot(upC, dir * tHit);
        [branch] if (deep > 0)
        {
            float dim = exp(-UnderwaterColor.w * deep);
            float3 kept = 0;
            [branch] if (LightParams.w > 0 && SeaDepth.Load(int3(pixel, 0)) == 0)
            {
                // Lamps and what glows keep their light (the maps know nothing of the water in a room)
                SurfaceInterface g = read_gbuffer(pixel);
                kept = WaterLocalLight.Load(int3(pixel, 0)).rgb + g.albedo * g.emissive * frame_.Post.BloomEmissiveness;
            }
            o.InScatter = float4(kept * (1 - dim), 0);
            o.Transmit = float4(dim.xxx, 1);
        }
        return o;
    }
    float s = 1;
    [branch] if (!allDry)
    {
        s = hold ? DepthUnderSea(dir * tStart) : DepthBelowSurfaceNearCamera(dir * tStart);
        if (hold && s > -0.15)
            s = max(s, 1e-4);       // no sea was drawn on the way, so it is under it
        if (BurstSide > 0)
            s = max(s, 1e-4);
    }
#else
    // The CPU knows how deep the eye is; the waves over the near plane only matter where it may be on both sides of them
    float s = UnderwaterParams.y - dot(upC, ray * CameraFrac.w);
    [branch] if (UnderwaterParams.x > -0.5)
        s = DepthBelowSurfaceNearCamera(ray * CameraFrac.w);
#endif
    float hw = MainDepth.Load(int3(pixel, 0));
    bool sky = hw <= 0;
    float viewDepth = SceneViewDepth(hw);
    float sceneDepth = SceneViewDepth(SceneDepth.Load(int3(pixel, 0)));
    // The sea surface was drawn in front of the scene copy's depth there.
    bool surface = !glass && !sky && sceneDepth - viewDepth > 0.01 + viewDepth * 1e-3;
    float3 q = ray * min(viewDepth, 1e5);
    float rayLen = length(ray);
    float rising = dot(ray, upC) / rayLen;

    // The drawn sea is a few centimetres off the exact waves of the test above, and has the last word: where it is in view, the side it
    // shows says whether the view goes through water.
    float seen = SeaDepth.Load(int3(pixel, 0));
#ifdef DRY_ROOMS
    if (allDry)
        seen = 0;
#endif
#ifdef DRY_ROOMS
    // A room's own water says nothing about the sea's sides.
    bool told = DryHead.y <= 0 && WavesTellSide(abs(seen) * rayLen, s) || DryHead.z > 0 && seen != 0 && RoomAt(ray * abs(seen) - upC * 0.02);
#else
    bool told = WavesTellSide(abs(seen) * rayLen, s);
#endif
    if (seen != 0 && !told)
        s = seen < 0 ? max(s, 1e-4) : min(s, 0);
    else [branch] if (seen == 0 && s <= 0 && s > -0.3 && !surface && rising < -0.01)
    {
        // A view that goes down without meeting the sea started under it.
        bool deep = sky || DepthBelowSurfaceNearCamera(q) - dot(q, q) * 0.5 / PlanetCenterRadius.w > 0.1;
#ifdef DRY_ROOMS
        deep = deep && !DryAt(q - dir * 0.02);
#endif
        if (deep)
            s = 1e-4;
    }
#ifdef DRY_ROOMS
    if (BurstSide > 0)
        s = max(s, 1e-4);
#endif

    if (s <= 0)
        return o;

    float path = max(sky ? SKY_THICKNESS : (viewDepth - CameraFrac.w) * rayLen, 0);
#ifdef DRY_ROOMS
    path = allDry ? 0 : max(path - (from - tNear) - dryPath, 0);
    bool pointDry = !surface && !sky && DryAt(q - dir * 0.02);
#endif
    // A ray that rises leaves the water, also where no surface was drawn: the drawn one is a mesh, and at the waterline a pixel
    // can fall between it and the exact waves of the test above. Without this the sky there lost all its light and got none
    // from the water: black dashes along the waterline, in a window and when the head goes under.
#ifdef DRY_ROOMS
    [branch] if (BurstSide <= 0)     // in a room it ends at the ceiling
#endif
    if (!surface && rising > 1e-3)
        path = min(path, s / rising);

    float3 toSun = -frame_.Light.directionalLightVec;
    float sunUp = saturate(dot(toSun, upC));
    // Depth below the surface at the camera and at the point (flat over the distances that stay visible). Where the view ends at the sea
    // from below, that is where it leaves the water: with the eye just under a trough the next wave stands higher, and light must come in
    // along the whole way that takes it. Without this: a dark strip at eye level.
    float zCam = surface ? max(s, rising * path) : s;
    float zPoint = max(zCam - dot(upC, q), 0);
#ifdef DRY_ROOMS
    zPoint = max(UnderwaterParams.y - dot(upC, q), 0);
    float3 waterStart = dir * tStart;
#else
    float3 waterStart = ray * CameraFrac.w;
#endif

    float3 sunLight = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor;
    float3 bodyLight = sunLight * sunUp / M_PI + SkyLight(upC, 1) * frame_.Light.ambientDiffuseFactor;
    // Extinction along the view ray: absorption plus out-scattering (grey), so everything fades into the water colour.
    float3 extinction = (Absorption.rgb + Absorption.w) * UnderwaterParams.w;
    float3 transmit = exp(-extinction * path);
    float3 inScatter = WaterInScatter(bodyLight, zCam, dot(upC, ray) / rayLen, path);
#ifdef DRY_ROOMS
    [branch] if (RoomSpan.y > RoomSpan.x)
    {
        // The part of the way in a room's water glows by the light in that room only
        float3 own = sunLight * (RoomSun * sunUp / M_PI) + AmbientDiffuse(1, upC, 0) * frame_.Light.ambientDiffuseFactor;
        float in_ = clamp(RoomSpan.x - tStart, 0, path), out_ = clamp(RoomSpan.y - tStart, in_, path);
        inScatter = WaterInScatter(bodyLight, zCam, rising, in_)
            + exp(-extinction * in_) * WaterInScatter(own, zCam - rising * in_, rising, out_ - in_)
            + exp(-extinction * out_) * WaterInScatter(bodyLight, zCam - rising * out_, rising, path - out_);
    }
    if (lead > 0)
        inScatter *= OutOfWater;
#endif
    // M7: light of the local lights scattered towards the camera along the view ray, from the near plane on.
    float3 lightScatter = LocalLightsInScatter(waterStart, ray / rayLen, path, position.xy);
    inScatter += lightScatter;

    float3 viewTransmit = transmit;
    float3 localFix = 0;
    float3 localShown = 0;
    float caustic = 0;
    [branch] if (!surface && !sky && !glass)
    {
        // The scene was lit by the full sun and sky: take off what the water above it absorbs on the way down.
#ifdef DRY_ROOMS
        // In a dry room daylight only gets darker with depth: no water tints what stands in air.
        transmit *= pointDry ? exp(-UnderwaterColor.w * zPoint).xxx : exp(-DaylightLoss() * zPoint);
#else
        transmit *= exp(-DaylightLoss() * zPoint);
#endif
        // Caustics on the sunlit seabed (M4 pattern), only where the seabed's own shadow lookup sees the sun.
        float minSigma = min(extinction.r, min(extinction.g, extinction.b));
#ifdef DRY_ROOMS
        if (pointDry)
            minSigma = 1e6;     // no caustics in air
#endif
        [branch] if (WaterParams.w > 0 && sunUp > 0.05 && path < 300 && minSigma * (path + zPoint) < 4.6)
        {
            float3 entry = q + toSun * (zPoint / max(sunUp, 0.2));
            caustic = CausticPattern(entry) * exp(-zPoint / 5) * saturate(zPoint / 0.3) * saturate(1 - path / 300) * sunUp;
            [branch] if (caustic > 0.01)
            {
#ifndef NO_SHADOWS
                [branch] if (SkyParams.y > 0)
                    caustic *= SunMask.Load(int3(pixel, 0));
                else
#endif
                    caustic *= SunShadow(q, pixel);
            }
            transmit *= 1 + caustic * 1.5;
        }

        // M7: transmit now dims daylight (sun and sky light) by the water above the point. The game added the local lights
        // to this pixel before its directional pass, and the copy taken then (t31) holds exactly them: give them their own
        // loss (the water between each light and the point, then the view path), and keep emissive surfaces bright.
        [branch] if (LightParams.w > 0)
        {
            float3 local = WaterLocalLight.Load(int3(pixel, 0)).rgb;
            SurfaceInterface g = read_gbuffer(pixel);
#ifdef DRY_ROOMS
            // A room's lamps shine through its air.
            float3 localTransmit = viewTransmit * (pointDry ? 1 : LocalLightLoss(q, g.N, position.xy, viewTransmit));
#else
            float3 localTransmit = viewTransmit * LocalLightLoss(q, g.N, position.xy, viewTransmit);
#endif
            float3 emissive = g.albedo * g.emissive * frame_.Post.BloomEmissiveness;
            localFix = local * (localTransmit - transmit) + emissive * (viewTransmit - transmit);
            localShown = local * localTransmit;
        }
    }

    // localFix can be negative (local light dimmed more than daylight): never clamp it. The blend computes
    // LBuffer x transmit + InScatter = daylight x transmit + local x localTransmit + emissive x viewTransmit.
    o.InScatter = float4(inScatter + localFix, 0);
    o.Transmit = float4(transmit, 1);
    if (debugView == DEBUG_UNDERWATER)
    {
        // red: under water at the near plane; green: light left after the view path; blue: ray ends at the surface;
        // yellow tint: caustics.
        float t = dot(exp(-extinction * path), 1.0 / 3);
#ifdef DRY_ROOMS
        if (allDry)
        {
            o.InScatter = 0;    // the room as it is
            o.Transmit = 1;
            return o;
        }
#endif
        o.InScatter = float4(float3(0.6, t, surface ? 1 : 0) + caustic * float3(0.5, 0.5, 0), 0);
        o.Transmit = 0;
    }
    if (debugView == DEBUG_LOCAL_LIGHTS)
    {
        o.InScatter = float4(lightScatter + localShown, 0);
        o.Transmit = 0;
    }
    return o;
}

#ifdef DRY_ROOMS
VolumeOut __pixel_shader(float4 position : SV_Position, nointerpolation float roomSun : ROOMSUN)
{
    RoomSun = roomSun;
#else
VolumeOut __pixel_shader(float4 position : SV_Position)
{
#endif
    VolumeOut o = UnderwaterVolumePS(position);
    o.InScatter = Whole(o.InScatter, -6e4);     // it takes light away, too
    o.Transmit = Whole(o.Transmit, 0);
    return o;
}
#elif defined(WATER_BUBBLES)
// M8 step 6: the bubbles in a ship's water, over the finished picture (HullBubblesPS.hlsl added them up in two small ones), for an eye in that
// water. Blended as colour times cover. It needs no shadows: each bubble brings its own.
Texture2D<float4> BubbleHaze : register(t8);        // a quarter of the picture a side
Texture2D<float4> BubbleSingle : register(t9);      // half
Texture2D<float> MainDepth : register(t22);
float FarAt(int2 pixel) { float hw = MainDepth.Load(int3(pixel, 0)); return hw <= 0 ? 1e3 : min(compute_depth(hw), 1e3); }
static const float BUBBLES_WHITE = 0.85;

#ifdef DRY_ROOMS
float4 __pixel_shader(float4 position : SV_Position, nointerpolation float roomSun : ROOMSUN) : SV_Target0
{
    RoomSun = roomSun;
#else
float4 __pixel_shader(float4 position : SV_Position) : SV_Target0
{
#endif
    float2 size;
    BubbleSingle.GetDimensions(size.x, size.y);
    float4 sum = Whole(BubbleSingle.SampleLevel(LinearSampler, position.xy * 0.5 / size, 0), 0);
    // Of the four texels of haze around a pixel those count that saw something as far away as it does: the edges of things stay sharp
    float2 at = position.xy * 0.25 - 0.5;
    int2 low = (int2)floor(at), last = (int2)frame_.Screen.resolution - 1;
    float2 f = at - low;
    float mine = FarAt(position.xy), all_ = 0;
    float4 haze = 0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        int2 o = int2(i & 1, i >> 1), texel = low + o;
        float theirs = FarAt(clamp(texel * 4 + 2, 0, last));
        float2 w = o ? f : 1 - f;
        float share = (w.x * w.y + 1e-3) / (0.03 + abs(theirs - mine) / mine);
        haze += share * BubbleHaze.Load(int3(clamp(texel, 0, last / 4), 0));
        all_ += share;
    }
    sum += Whole(haze / all_, 0);
    [branch] if (sum.x < 0.004)
        return 0;
    float cover = (1 - exp(-sum.x)) * saturate(DetailParams.y), depth = sum.y / sum.x;
    float2 lit = sum.zw / sum.x;
    float3 ray = view_to_world(compute_screen_ray(position.xy / frame_.Screen.resolution)), P = ray * depth;
    // An eye at the waterline sees them only where its view begins in the water, as in UnderwaterVolumePS. Over it the sea lies between: without
    // this they hung as blue clouds over the sea and on the hull. An eye in a room that runs full has that room's water before it
    float3 own = float3(BoxAxisX.w, BoxAxisY.w, BoxAxisZ.w);
    [branch] if (UnderwaterParams.x > -0.5 && !(RoomPlane.z > 0 && all(own > RoomLow.xyz) && all(own < RoomHigh.xyz)))
    {
        float3 dir = normalize(ray);
        float from = CameraFrac.w * length(ray);
#ifdef DRY_ROOMS
        float lead;
        DryAlong(0, dir, from, max(length(P), from), lead);
        [branch] if (DepthBelowSurfaceNearCamera(dir * (from + lead)) <= 0)
            return 0;
#else
        [branch] if (DepthBelowSurfaceNearCamera(dir * from) <= 0)
            return 0;
#endif
    }
    float3 up = -normalize(PlanetCenterRadius.xyz), V = -normalize(P), toSun = -frame_.Light.directionalLightVec;
    float way = length(P), rising = -dot(V, up), eye = max(UnderwaterParams.y, 0), deep = max(eye - dot(up, P), 0);
    // In a room that runs full: its own light, as the game's map of what stands around the camera knows it, and as deep as under its own level
    float3 inBox = float3(dot(BoxAxisX.xyz, P) + BoxAxisX.w, dot(BoxAxisY.xyz, P) + BoxAxisY.w, dot(BoxAxisZ.xyz, P) + BoxAxisZ.w);
    Indoors = RoomPlane.z > 0 && all(inBox > RoomLow.xyz) && all(inBox < RoomHigh.xyz);
    [flatten] if (Indoors)
    {
        deep = max(RoomPlane.x - inBox.y, 0);
        eye = min(eye, max(RoomPlane.x - BoxAxisY.w, 0));
#ifdef DRY_ROOMS
        lit.x = RoomSun * lit.y;        // what falls in through the hole goes from wall to wall
        RoomWater = true; RoomWaterAt = P + up * deep; RoomWaterUp = up;
#endif
    }
    float3 sun = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * (saturate(dot(toSun, up)) / M_PI);
    float3 sky = SkyLight(up, GetAmbientFarFactor(depth)) * frame_.Light.ambientDiffuseFactor;
    float3 lamps = LocalLightsInCloud(P, V, true, position.xy);
    // White: in a thick cloud the light goes to and fro and most of it comes out again. Then through the water to the eye, which glows on that way
    // The water around them glows on them, too: without that a cloud in the shade was darker than the water behind it, like ink
    float3 around = sun * (AirUp.w > 0 && !Indoors ? 1 : lit.x / max(lit.y, 1e-3)) + sky;
    float3 white = BUBBLES_WHITE * ((sun * lit.x + sky * lit.y) * exp(-DaylightLoss() * deep) + lamps) + WaterInScatter(around, deep, 0, 1e4);
    float3 c = white * exp(-(Absorption.rgb + Absorption.w) * UnderwaterParams.w * way) + WaterInScatter(around, eye, rising, way);
    return Whole(float4(c * cover, cover), 0);
}
#elif defined(WATER_SPRAY)
// M8 step 7: the spray over the finished picture (HullSprayPS.hlsl added it up at half size). Drops scatter the light every way,
// most of it on, so spray against the sun glows. Blended as colour times cover.
// It needs no shadows of the sun: each drop brings its own.
Texture2D<float4> SpraySum : register(t8);

float4 __pixel_shader(float4 position : SV_Position) : SV_Target0
{
    float w, h;
    SpraySum.GetDimensions(w, h);
    float4 sum = Whole(SpraySum.SampleLevel(LinearSampler, position.xy * 0.5 / float2(w, h), 0), 0);        // the target holds numbers up to 65504
    [branch] if (sum.x < 0.002)
        return 0;
    float cover = 1 - exp(-sum.x), depth = sum.y / sum.x;
    float3 ray = view_to_world(compute_screen_ray(position.xy / frame_.Screen.resolution)), P = ray * depth;
    float3 up = -normalize(PlanetCenterRadius.xyz), V = -normalize(P), toSun = -frame_.Light.directionalLightVec;
    float farFactor = GetAmbientFarFactor(depth);
    float3 sun = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * (saturate(sum.z / sum.x) / M_PI);
    float3 sky = SkyLight(up, farFactor) * frame_.Light.ambientDiffuseFactor;
    float3 lamps = LocalLightsInCloud(P, V, false, position.xy);
    float day = saturate(dot(toSun, up) * 8 + 0.2);
    float3 c = 0.62 * (sun * day * (0.6 + 0.6 * pow(saturate(dot(-V, toSun)), 4)) + sky + lamps);
    return Whole(float4(Fog(c, depth) * cover, cover), 0);
}
#else
#ifdef DRY_ROOMS
float4 __pixel_shader(float4 position : SV_Position, nointerpolation float roomSun : ROOMSUN) : SV_Target0
{
    RoomSun = roomSun;
#else
float4 __pixel_shader(float4 position : SV_Position) : SV_Target0
{
#endif
    return Whole(WaterSurfacePS(position), 0);
}
#endif
