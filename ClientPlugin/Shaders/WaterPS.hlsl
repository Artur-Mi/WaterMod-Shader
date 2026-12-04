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

// Blinn-Phong exponent of the game's SpecularPhong, inverted: gloss for a given total slope variance
// (Beckmann m^2 = slope variance, Blinn-Phong n = 2/m^2 - 2).
float GlossFromVariance(float variance)
{
    float n = max(2.0 / max(variance, 1e-6) - 2.0, 1.0);
    return saturate((exp2(-10.0 / sqrt(n)) - 0.03) / 0.968);
}

float4 __pixel_shader(WaterVertexOut input) : SV_Target0
{
    float3 P = input.ViewPos;
    float dist = length(P);
    float3 V = -P / max(dist, 1e-4);
    float3 up = normalize(input.Normal);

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

    float depth = -world_to_view(P).z; // linear view depth, as compute_depth()
    float ambientFarFactor = GetAmbientFarFactor(depth);
    float shadow = SunShadow(P, (uint2)input.Position.xy);

    // Water body: a dark dielectric with the mod's sea colour as albedo.
    SurfaceInterface surface = (SurfaceInterface)0;
    float3 albedo = SeaColor.rgb * ShadingParams.x;
    uint debugView = (uint)DetailParams.z;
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
    shaded += AmbientDiffuse(albedo, n, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;
    if (debugView != DEBUG_LIGHTING)
        shaded += AmbientSpecular(surface.f0, gloss, n, V, ambientFarFactor) * frame_.Light.ambientSpecularFactor;
    shaded += MainDirectionalLight(surface) * shadow;

    // Crest foam: high and steep swell + chop, broken up by the ripples. Lit diffusely only.
    float chopAmp = 0;
    [unroll]
    for (uint c = 0; c < CHOP_WAVES; c++)
        chopAmp += ChopSlopeAmp(c) * strength / length(ChopK[c].xyz);
    float crestNorm = crest / max(WaveParams.x + chopAmp, 0.05);
    float steep = length(tangentGrad);
    float foam = smoothstep(0.35, 0.8, crestNorm) * saturate(0.4 + steep * 4);
    foam *= saturate(0.45 + 0.9 * rippleBreakup);
    foam *= DetailParams.y * saturate(seaState - 0.3);
    foam = saturate(foam);
    if (foam > 0)
    {
        float3 foamAlbedo = ShadingParams.z;
        float ln = saturate(dot(-frame_.Light.directionalLightVec, up));
        float3 foamLit = foamAlbedo / M_PI * ln * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow
            + AmbientDiffuse(foamAlbedo, up, ambientFarFactor) * frame_.Light.ambientDiffuseFactor;
        shaded = lerp(shaded, foamLit, foam);
    }

    if (debugView == DEBUG_SHADOW)
        return float4(shadow.xxx, 1);
    if (debugView == DEBUG_NORMALS)
        return float4(n * 0.5 + 0.5, 1);
    if (debugView == DEBUG_GLOSS)
        return float4(gloss.xxx, 1);
    if (debugView == DEBUG_FOAM)
        return float4(foam.xxx, 1);

    return float4(Fog(shaded, depth), 1);
}
