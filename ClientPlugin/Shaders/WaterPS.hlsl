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
#define DEBUG_REFLECTIONS 9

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

// Screen-space reflection (PLAN 5.8, M5): march the reflected ray (camera-relative world space, linear
// view depth) against the scene depth copy; steps grow along the ray; a short binary refine; a thickness test
// so rays passing behind thin objects miss. Returns rgb = scene colour at the hit, a = confidence
// (0 = use the sky / IBL reflection only).
float4 ScreenSpaceReflection(float3 P, float3 R, float dist, float gloss, float3 V)
{
    // Far water covers few pixels per metre and reflects at grazing angles: half the steps from 300 m (M5 cost).
    uint steps = (uint)(QualityParams.x * lerp(1.0, 0.5, saturate((dist - 100) / 200)));
    float maxLen = QualityParams.y;
    // Rays heading back towards the camera leave the visible scene: fade them out.
    float facing = saturate((0.4 - dot(R, V)) / 0.4);
    float glossFade = saturate((gloss - 0.35) / 0.25);
    if (steps == 0 || facing <= 0 || glossFade <= 0)
        return 0;

    // First step scales with distance so near and far water spend the steps alike; then grows geometrically.
    float growth = 1.18;
    float first = maxLen * (growth - 1) / (pow(growth, steps) - 1);
    first = max(first, 0.05 + dist * 0.004);
    float stepLen = first;
    float t = 0, tPrev = 0;
    bool hit = false;
    float2 uv = 0;
    [loop]
    for (uint i = 0; i < steps; i++)
    {
        tPrev = t;
        t += stepLen;
        stepLen *= growth;
        float rayDepth;
        uv = ProjectToUv(P + R * t, rayDepth);
        if (any(uv < 0) || any(uv > 1) || rayDepth <= 0)
            break;
        float sceneDepth = SceneViewDepth(SceneDepth.SampleLevel(PointSampler, CopyUv(uv), 0));
        float behind = rayDepth - sceneDepth;
        // Thickness: allow the ray to be behind the surface by about one step (objects are assumed that thick).
        if (behind > 0 && behind < max(stepLen * 1.5, 0.3 + rayDepth * 0.01) && sceneDepth < 1e6)
        {
            hit = true;
            break;
        }
    }
    if (!hit)
        return 0;

    // Binary refine between the last two samples.
    float lo = tPrev, hi = t;
    [unroll]
    for (uint b = 0; b < 5; b++)
    {
        float mid = 0.5 * (lo + hi);
        float rayDepth;
        float2 m = ProjectToUv(P + R * mid, rayDepth);
        float sceneDepth = SceneViewDepth(SceneDepth.SampleLevel(PointSampler, CopyUv(m), 0));
        if (rayDepth > sceneDepth) { hi = mid; uv = m; }
        else lo = mid;
    }
    float tHit = hi;

    float2 edge = saturate(min(uv, 1 - uv) / 0.08);
    float edgeFade = edge.x * edge.y;
    float lenFade = saturate((1 - tHit / maxLen) / 0.3);
    float confidence = edgeFade * lenFade * facing * glossFade;
    return float4(SceneColor.SampleLevel(LinearSampler, CopyUv(uv), 0).rgb, confidence);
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

    // Decided once per frame on the CPU from the surface height at the camera (M5 fix).
    bool above = GridParams.z > 0.5;
    uint debugView = (uint)DetailParams.z;
    uint2 pixel = (uint2)input.Position.xy;
    float depth = -world_to_view(P).z; // linear view depth, as compute_depth()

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

    // Slope for the refraction shift: swell and chop only, never calmed. The ripples change it from pixel to
    // pixel and tore submerged objects into fragments; the calming switches off at the outline of anything just
    // under the surface and made the shift jump there (M5 fix). The shift still fades at the shore through depth.
    float3 refractGrad = grad - dot(grad, up) * up;

#ifdef WATER_REFRACTION
    // Refraction (M5 rework): one uniform shift for the whole surface, from the smooth slope (swell + chop) and the
    // surface's own distance only, so it is continuous across the screen and a submerged object moves as one piece
    // with the seabed around it. Earlier versions scaled the shift by the depth behind each pixel; that jumps at
    // every object outline and drew two sliced copies of characters and blocks. A sample is rejected (this pixel's
    // own scene is used) only if it lies in front of the water or above the surface. Everything else that depends
    // on what is behind the water (calming, soft edge, absorption path, caustics) is taken from this sample, so
    // none of it outlines an object at its unshifted place.
    float2 res = frame_.Screen.resolution;
    float2 uv0 = input.Position.xy / res;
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
    // Calm the shallows: normals and specular settle where the water thins to nothing.
    calm = above ? saturate(pathBehind / (WaterParams.y * 2.5)) : 1;
#endif

    // Two scrolling procedural ripple layers (3D gradient noise, lattice split at the camera).
    [branch] if (QualityParams.w > 0)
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
        [branch] if (WaterParams.w > 0 && !deep && path < 60 && minSigma * (path + vertical) < 4.6 && dist < 300 && sunUp > 0.05)
        {
            float3 entry = bed + toSun * (vertical / max(sunUp, 0.2));
            caustic = CausticPattern(entry) * exp(-vertical / 5) * saturate(vertical / 0.3)
                * saturate(1 - dist / 300) * sunUp;
            // Shadowed only by the seabed's own shadow lookup: its sun ray is what reaches the bed. The shadow
            // at the viewed surface point is on a different ray and drew a second, offset silhouette (M5 fix).
            [branch] if (caustic > 0.01)
                caustic *= SunShadow(bed, pixel);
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
        float3 skyReflection = AmbientSpecular(surface.f0, specSurface.gloss, n, V, ambientFarFactor) * frame_.Light.ambientSpecularFactor;
        // Screen-space reflections replace the sky reflection where they hit, blended by confidence.
        float4 ssr = 0;
        // Looking steeply down, Fresnel leaves almost nothing of the reflection: skip the march (M5 cost).
        [branch] if (QualityParams.x > 0 && F > 0.035)
        {
            float3 R = reflect(-V, n);
            if (dot(R, up) < 0.02) // keep rays from diving into the water
                R = normalize(R + up * (0.02 - dot(R, up)));
            ssr = ScreenSpaceReflection(P, R, dist, specSurface.gloss, V);
            ssr.a *= saturate((F - 0.035) / 0.03);
            skyReflection = lerp(skyReflection, ssr.rgb * F, ssr.a);
        }
        float3 reflection = skyReflection + MainDirectionalLight(specSurface) * shadow;
        shaded = body * (1 - F) + reflection;

        // Shore foam (PLAN 5.7, 5.9), measured by the vertical water depth at the unshifted point behind, a
        // property of the world point. On a beach that varies slowly; on a vertical face (hull, block, rock) it
        // grows at once below the waterline, so faces get only a thin line.
        float foamAmount = ShoreFoam(P, vertical0, footprint, seaState) * saturate(DetailParams.y);
        float3 foamLit = ShadingParams.z * bodyLight;
        shaded = lerp(shaded, foamLit, foamAmount);

        // Soft edge (applied after fog, since the scene copy is already fogged): fade to the unshifted
        // scene at the waterline and where the view-ray thickness goes to zero.
        float edgeV = smoothstep(0, 0.02, vertical);
        float edgeT = saturate(path / WaterParams.y);
        edgeWeight = edgeV * edgeT * edgeT * (3 - 2 * edgeT);
        // What the fade reveals: the refracted scene, going to the unshifted one in the last 10 cm of depth so a
        // beach meets the dry land without a seam.
        sceneBehind = lerp(SceneColor.Load(int3(pixel, 0)).rgb, sceneRaw, saturate(vertical / 0.1));
        if (debugView == DEBUG_THICKNESS)
            debugOut = float3(saturate(thickness / 2), saturate(thickness / 10), saturate(thickness / 50));
        else if (debugView == DEBUG_REFRACTION)
            debugOut = reject ? float3(1, 0, 0) : float3(0, saturate(length(shift * res) / 20), deep ? 0.3 : 0);
        else if (debugView == DEBUG_CAUSTICS)
            debugOut = caustic;
        else if (debugView == DEBUG_REFLECTIONS)
            debugOut = QualityParams.x > 0 ? float3(ssr.a, ssr.a > 0 ? 0.25 : 0, ssr.a > 0 ? 0 : 0.35) : float3(0.3, 0, 0.3);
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

    // Sub-surface glow (PLAN 5.9): sunlight passing through a backlit crest towards the eye. Strongest
    // looking towards a low sun, on high and steep crests; lit by sun x shadow, tinted by the sea colour.
    [branch] if (QualityParams.z > 0 && debugView != DEBUG_LIGHTING)
    {
        float3 toSunG = -frame_.Light.directionalLightVec;
        float back = saturate(dot(-V, toSunG));
        back *= back; back *= back;                              // ~cos^4 lobe around the sun direction
        float sunAboveHorizon = saturate(dot(toSunG, up) * 5 + 0.2);
        float lowSun = 1 - 0.6 * saturate(dot(toSunG, up));     // a high sun shines down, not through
        float crestShape = saturate(crestNorm * 1.4 + 0.2) * saturate(steep * 6);
        float grazing = saturate(1 - dot(n, V));                 // seen through the wave's face
        float3 tint = SeaColor.rgb / max(max(SeaColor.r, SeaColor.g), max(SeaColor.b, 1e-3));
        tint = lerp(tint, float3(0.2, 1, 0.75), 0.35);           // thin water passes green-cyan
        float3 sunL = frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor;
        float glow = QualityParams.z * back * sunAboveHorizon * lowSun * crestShape * (0.4 + 0.6 * grazing) * calm;
        shaded += sunL * shadow * tint * glow * 0.06 * (1 - foam);
    }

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
