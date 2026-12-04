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
#include "WaterCommon.hlsli"

#define DEBUG_NONE 0
#define DEBUG_LIGHTING 1
#define DEBUG_SHADOW 2
#define DEBUG_NORMALS 3
#define DEBUG_GLOSS 4
#define DEBUG_FOAM 5
#define DEBUG_THICKNESS 6
#define DEBUG_REFRACTION 7
#define DEBUG_CAUSTICS 8

#ifdef WATER_REFRACTION
// Copies of the lit opaque scene and its depth, taken just before the sea is drawn (PLAN 5.5, 5.7).
Texture2D<float4> SceneColor : register(t20);
Texture2D<float> SceneDepth : register(t21);

#define SKY_THICKNESS 10000.0

// Linear view depth of the scene copy (reversed-Z, infinite far plane: sky = 0 -> very deep).
float SceneViewDepth(float hw)
{
    return hw <= 0 ? 1e7 : compute_depth(hw);
}
#endif

float SunShadow(float3 worldPosition, uint2 pixel)
{
#ifdef NO_SHADOWS
    return 1;
#else
    // Same as the game's main-view shadow gather (Shadows/Shadows.hlsl).
    worldPosition *= 1 - csm_.ZBias;
    float3 shadowmapPosition;
    float distance = length(worldPosition);
    int cascadeIndex = CalculateCascadeIndexFromSplit(distance, worldPosition, shadowmapPosition);
    if (cascadeIndex >= csm_.CascadeCount)
        return 1;
#ifdef HIGHER_CASCADE_PREFERENCE
    uint cascade = cascadeIndex;
    GetHigherCascadeShadow(worldPosition, cascade, shadowmapPosition);
    cascadeIndex = cascade;
#endif
    // The game writes this into a unorm texture, which clamps it; the cascade blend can return up to 2.
    float shadow = saturate(SampleShadow(distance, shadowmapPosition, worldPosition, cascadeIndex, pixel % 4));
    return 1 - (1 - shadow) * (1 - frame_.Light.shadowFadeout);
#endif
}

float ChopSlopeAmp(uint i)
{
    return ChopSlope[i / 4][i % 4];
}

// Procedural caustics: two drifting ripple-noise layers; light focuses where both pass through zero.
float CausticPattern(float3 q)
{
    float c = 1;
    [unroll]
    for (uint r = 0; r < RIPPLE_LAYERS; r++)
    {
        float n = WaveNoiseGrad(asint(CausticCell[r].xyz), CausticFrac[r].xyz + q * CausticCell[r].w).w;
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

float4 WaterSurfacePS(WaterVertexOut input)
{
    float3 P = input.ViewPos;
    float dist = length(P);
    float3 V = -P / max(dist, 1e-4);
    float3 up = normalize(input.Normal);

    bool above = dot(V, up) >= 0;
    uint debugView = (uint)DetailParams.z;
    uint2 pixel = (uint2)input.Position.xy;
    float depth = -world_to_view(P).z; // linear view depth, as compute_depth()

    // Thickness: water along the view ray, from the surface to the scene behind it.
    float thickness = 1e4;
    float calm = 1;
#ifdef WATER_REFRACTION
    float sceneDepth0 = SceneViewDepth(SceneDepth.Load(int3(pixel, 0)));
    thickness = min(max(sceneDepth0 - depth, 0) * dist / max(depth, 1e-3), SKY_THICKNESS);
    // Calm the shallows: normals and specular settle where the water thins to nothing.
    calm = above ? saturate(thickness / (WaterParams.y * 2.5)) : 1;
    // Vertical water depth at the point behind.
    float3 bed0 = P * (min(sceneDepth0, 1e6) / max(depth, 1e-3));
    float vertical0 = max(dot(P - bed0, up), 0);
#endif

    // Metres covered by one pixel, for filtering the detail waves.
    float footprint = max(length(ddx(P)), length(ddy(P)));

    // Swell (physics surface): exact analytic gradient.
    float4 swell = SwellNoise(input.NoiseCell, input.NoiseOffset);
    float3 grad = swell.xyz * (WaveParams.z * WaveParams.x);
    float crest = swell.w * WaveParams.x;

    float strength = DetailParams.x;
    float seaState = DetailParams.w;
    float lostVariance = 0;
    float rippleBreakup = 0;

    // Directional chop: sines with phases anchored at the camera in double on the CPU.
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

    // Two scrolling procedural ripple layers (3D gradient noise, lattice split at the camera).
    [unroll]
    for (uint r = 0; r < RIPPLE_LAYERS; r++)
    {
        float f = RippleCell[r].w;
        float h = RippleFrac[r].w * strength;
        float4 g = WaveNoiseGrad(asint(RippleCell[r].xyz), RippleFrac[r].xyz + P * f);
        float kf = f * footprint * 2.0;
        float filt = exp(-kf * kf * 0.5);
        grad += g.xyz * (f * h * filt);
        float slope = h * f * 2.0;
        lostVariance += 0.5 * slope * slope * (1 - filt * filt);
        rippleBreakup += g.w;
    }

    grad *= calm;
    float3 tangentGrad = grad - dot(grad, up) * up;
    float3 n = normalize(up - tangentGrad);

    // From below the surface, shade the side facing the camera.
    if (dot(V, up) < 0)
    {
        n = -n;
        up = -up;
    }

    // Gloss: base roughness + unresolved detail + how much the normal changes across the pixel.
    float3 dnx = ddx(n), dny = ddy(n);
    float pixelVariance = 0.5 * (dot(dnx, dnx) + dot(dny, dny));
    float variance = ShadingParams.y + lostVariance + pixelVariance;
    float gloss = GlossFromVariance(variance);

    float ambientFarFactor = GetAmbientFarFactor(depth);
    float shadow = SunShadow(P, pixel);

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
    surface.native_depth = input.Position.z;

    float3 shaded = 0;
    float3 debugOut = -1;
    float edgeWeight = 1;
    float3 sceneBehind = 0;
#ifdef WATER_REFRACTION
    if (above && debugView != DEBUG_LIGHTING)
    {
        // Light reaching into the water body: sun x shadow on the surface plus sky light (PLAN 5.7).
        float3 toSun = -frame_.Light.directionalLightVec;
        float sunUp = saturate(dot(toSun, up));
        float3 sunLight = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow;
        float3 bodyLight = sunLight * sunUp / M_PI + AmbientDiffuse(1, up, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;

        // Refraction: shift by the surface slope, more through thicker water, less with distance.
        float2 res = frame_.Screen.resolution;
        float3 slopeView = world_to_view(n - up);
        float shiftMetres = WaterParams.x * min(thickness, 6) * calm;
        float2 shift = float2(slopeView.x, -slopeView.y) * shiftMetres * 0.5
            * float2(frame_.Environment.projection_matrix._11, frame_.Environment.projection_matrix._22) / max(depth, 0.5);
        float2 uv0 = (input.Position.xy) / res;
        float2 uv = saturate(uv0 + shift);
        float sceneDepth = SceneViewDepth(SceneDepth.SampleLevel(PointSampler, uv, 0));
        bool reject = sceneDepth < depth; // the shifted sample is in front of the water: no halo
        float3 refracted;
        if (reject)
        {
            refracted = SceneColor.Load(int3(pixel, 0)).rgb;
            sceneDepth = sceneDepth0;
        }
        else
            refracted = SceneColor.SampleLevel(LinearSampler, uv, 0).rgb;
        float path = min(max(sceneDepth - depth, 0) * dist / max(depth, 1e-3), SKY_THICKNESS);

        // Seabed point behind the water (camera-relative world) and its depth below the surface.
        float3 bed = -V * (dist * min(sceneDepth, 1e6) / max(depth, 1e-3));
        float vertical = max(dot(P - bed, up), 0);

        // Caustics on the sunlit seabed, projected along the sun, faded with depth and distance.
        float caustic = 0;
        if (WaterParams.w > 0 && path < 60 && dist < 300 && sunUp > 0.05)
        {
            float bedShadow = SunShadow(bed, pixel);
            float3 entry = bed + toSun * (vertical / max(sunUp, 0.2));
            caustic = CausticPattern(entry) * exp(-vertical / 5) * saturate(vertical / 0.3)
                * saturate(1 - dist / 300) * bedShadow * shadow * sunUp;
            refracted *= 1 + caustic * 1.5;
        }

        // Beer-Lambert over the view path, plus the vertical path of the light reaching the seabed.
        float3 transmit = exp(-Absorption.rgb * path);
        float3 seabedLight = exp(-Absorption.rgb * vertical);
        float3 body = refracted * seabedLight * transmit + ScatterColor.rgb * bodyLight * (1 - transmit);

        // Surface reflection on top, weighted by Fresnel (Schlick, F0 0.02).
        float F = 0.02 + 0.98 * pow(1 - saturate(dot(n, V)), 5);
        SurfaceInterface specSurface = surface;
        specSurface.albedo = 0;
        specSurface.base_color = 0;
        specSurface.gloss = lerp(saturate(gloss * 0.6), gloss, calm);
        float3 reflection = AmbientSpecular(surface.f0, specSurface.gloss, n, V, ambientFarFactor) * frame_.Light.ambientSpecularFactor
            + MainDirectionalLight(specSurface) * shadow;
        shaded = body * (1 - F) + reflection;

        // Shore foam (PLAN 5.7, 5.9), measured by the vertical water depth at the unshifted point behind, a
        // property of the world point. On a beach that varies slowly; on a vertical face (hull, block, rock) it
        // grows at once below the waterline, so faces get only a thin line.
        float foamAmount = ShoreFoam(P, vertical0, footprint, seaState) * saturate(DetailParams.y);
        float3 foamLit = ShadingParams.z * bodyLight;
        shaded = lerp(shaded, foamLit, foamAmount);

        // Soft edge (applied after fog, since the scene copy is already fogged): fade to the unshifted
        // scene at the waterline and where the view-ray thickness goes to zero.
        float edgeV = smoothstep(0, 0.02, vertical0);
        float edgeT = saturate(thickness / WaterParams.y);
        edgeWeight = edgeV * edgeT * edgeT * (3 - 2 * edgeT);
        sceneBehind = SceneColor.Load(int3(pixel, 0)).rgb;
        if (debugView == DEBUG_THICKNESS)
            debugOut = float3(saturate(thickness / 2), saturate(thickness / 10), saturate(thickness / 50));
        else if (debugView == DEBUG_REFRACTION)
            debugOut = reject ? float3(1, 0, 0) : float3(0, saturate(length(shift * res) / 20), 0);
        else if (debugView == DEBUG_CAUSTICS)
            debugOut = caustic;
    }
    else
#endif
    {
        shaded += AmbientDiffuse(albedo, n, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;
        if (debugView != DEBUG_LIGHTING)
            shaded += AmbientSpecular(surface.f0, gloss, n, V, ambientFarFactor) * frame_.Light.ambientSpecularFactor;
        shaded += MainDirectionalLight(surface) * shadow;
    }

    // Crest foam: high and steep swell + chop, broken up by the ripples. Lit diffusely only.
    float chopAmp = 0;
    [unroll]
    for (uint c = 0; c < CHOP_WAVES; c++)
        chopAmp += ChopSlopeAmp(c) * strength / length(ChopK[c].xyz);
    float crestNorm = crest / max(WaveParams.x + chopAmp, 0.05);
    float steep = length(tangentGrad);
    float foam = smoothstep(0.35, 0.8, crestNorm) * saturate(0.4 + steep * 4);
    foam *= saturate(0.45 + 0.9 * rippleBreakup);
    foam *= DetailParams.y * saturate(seaState - 0.3) * calm;
    foam = saturate(foam);
    if (foam > 0)
    {
        float3 foamAlbedo = ShadingParams.z;
        float ln = saturate(dot(-frame_.Light.directionalLightVec, up));
        float3 foamLit = foamAlbedo / M_PI * ln * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow
            + AmbientDiffuse(foamAlbedo, up, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;
        shaded = lerp(shaded, foamLit, foam);
    }

    if (debugOut.x >= 0)
        return float4(debugOut, 1);
    if (debugView >= DEBUG_THICKNESS)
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

float4 __pixel_shader(WaterVertexOut input) : SV_Target0
{
    return WaterSurfacePS(input);
}
