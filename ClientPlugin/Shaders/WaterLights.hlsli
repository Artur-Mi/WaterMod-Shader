// Local lights (M7): the game's point and spot lights near the sea, picked on the CPU each frame (Render/WaterLights.cs)
// and evaluated here with the game's own light model. Include after WaterCommon.hlsli (needs Absorption, UnderwaterParams,
// UnderwaterColor and FresnelWaterToAir) and after the game's Frame.hlsli / LightingModel.hlsli.
#ifndef WATER_LIGHTS_HLSLI
#define WATER_LIGHTS_HLSLI

#define MAX_WATER_LIGHTS 32

struct WaterLightData
{
    float4 PosRange;      // xyz camera-relative world position, w range (m)
    float4 ColorFalloff;  // rgb colour (intensity included), w falloff (the game's transformed value, as GetAttenuation takes it)
    float4 Factors;       // x gloss factor, y diffuse factor, z spot shadow slot 0-3 (-1 none), w spot mask slot 0-3 (-1 none)
    float4 SpotDirCos;    // xyz spot direction (unit), w cos of the half aperture; -2 for a point light
    float4 UpHeight;      // xyz radial up at the light, w light height above the mean sea surface (m, > 0 above the water)
    float4 Rect;          // pixels the light's sphere can cover: xy min, zw max
    float4x4 Shadow;      // spot only: camera-relative world -> shadow and mask texture space (the game's ShadowMatrix as is)
};

cbuffer WaterLights : register(b10)
{
    float4 LightParams;   // x light count, y in-scatter strength (0 = off), z spot shadows on, w local/daylight split bound (volume pass)
    float4 LightParams2;  // x 1 / spot shadow map resolution, yzw unused
    WaterLightData Lights[MAX_WATER_LIGHTS];
};

Texture2D<float> SpotShadow0 : register(t23);
Texture2D<float> SpotShadow1 : register(t24);
Texture2D<float> SpotShadow2 : register(t25);
Texture2D<float> SpotShadow3 : register(t26);
Texture2D<float4> SpotMask0 : register(t27);
Texture2D<float4> SpotMask1 : register(t28);
Texture2D<float4> SpotMask2 : register(t29);
Texture2D<float4> SpotMask3 : register(t30);

#ifdef NO_SHADOWS
// Csm.hlsli declares it in the shadow permutations. The plugin binds the game's shadow comparison sampler at s15 in every pass.
SamplerComparisonState ShadowmapSampler : register(s15);
#endif

// The game's spot shadow PCF taps (Lighting/LightSpot.hlsl): xy offset in texels, z weight.
static const float3 SPOT_PCF[7] =
{
    float3(-0.024989, 0.005582, 0.182518),
    float3(0.677835, -0.380678, 0.143624),
    float3(0.599357, 0.590492, 0.139817),
    float3(-0.694194, -0.617016, 0.134441),
    float3(-0.130402, 0.932876, 0.133611),
    float3(-0.924085, 0.201349, 0.133370),
    float3(0.117467, -0.950371, 0.132619),
};

// View-ray extinction of the water per metre (the M6 volume pass's: absorption + grey out-scattering, x UnderwaterFog).
float3 WaterExtinction()
{
    return (Absorption.rgb + Absorption.w) * UnderwaterParams.w;
}

// NO_LAMPS: for the part of the screen that no lamp's Rect touches (WaterPS.hlsl).
uint LightCount()
{
#ifdef NO_LAMPS
    return 0;
#else
    return (uint)LightParams.x;
#endif
}

bool LightTouchesPixel(uint i, float2 pixel)
{
    float4 r = Lights[i].Rect;
    return all(pixel >= r.xy) && all(pixel <= r.zw);
}

// M8 step 7b: while the water of a flooding room is lit, the lamps are over or under that, not the sea: a point of it, and its up.
static bool RoomWater = false;
static float3 RoomWaterAt = 0, RoomWaterUp = 0;

// Height above the mean sea surface (m)
float LightHeight(uint i)
{
#ifdef DRY_ROOMS
    if (RoomWater)
        return dot(Lights[i].PosRange.xyz - RoomWaterAt, RoomWaterUp);
#endif
    return Lights[i].UpHeight.w;
}

// 1 for a light above the water, 0 under it; blended over +-0.5 m so a light crossing the surface does not pop.
float LightAboveWater(uint i)
{
    return saturate(0.5 + LightHeight(i));
}

// Metres of water on the straight path from light i to x (camera-relative world). Depths are measured from the mean sea
// surface along the light's own up; the planet's curvature is negligible within a light's range.
float WaterPathFromLight(uint i, float3 x)
{
    float3 c = Lights[i].PosRange.xyz;
    float zl = -LightHeight(i);
    float zx = zl - dot(Lights[i].UpHeight.xyz, x - c);
    float len = length(x - c);
    if (zl >= 0 && zx >= 0)
        return len;
    if (zl <= 0 && zx <= 0)
        return 0;
    return len * max(zl, zx) / max(abs(zl - zx), 1e-4);
}

float SpotShadowTap(int slot, float2 uv, float z)
{
    [branch] switch (slot)
    {
        case 0: return SpotShadow0.SampleCmpLevelZero(ShadowmapSampler, uv, z);
        case 1: return SpotShadow1.SampleCmpLevelZero(ShadowmapSampler, uv, z);
        case 2: return SpotShadow2.SampleCmpLevelZero(ShadowmapSampler, uv, z);
        case 3: return SpotShadow3.SampleCmpLevelZero(ShadowmapSampler, uv, z);
        default: return 1;
    }
}

// Spot shadow at shadow-space position sm (xy uv, z depth), as the game's spotlight pass samples it.
float SpotShadow(int slot, float3 sm)
{
    if (slot < 0 || LightParams.z <= 0 || any(sm.xy <= 0) || any(sm.xy >= 1) || sm.z <= 0)
        return 1;
    float z = min(sm.z * (1 - 0.0001), 1 - pow(2, -20));
    float s = 0;
    [unroll] for (int k = 0; k < 7; k++)
        s += SpotShadowTap(slot, sm.xy + SPOT_PCF[k].xy * LightParams2.x, z) * SPOT_PCF[k].z;
    return 1 - (1 - s) * (1 - frame_.Light.shadowFadeout);
}

float SpotMask(int slot, float2 uv)
{
    [branch] switch (slot)
    {
        case 0: return SpotMask0.SampleLevel(TextureSampler, uv, 0).r;
        case 1: return SpotMask1.SampleLevel(TextureSampler, uv, 0).r;
        case 2: return SpotMask2.SampleLevel(TextureSampler, uv, 0).r;
        case 3: return SpotMask3.SampleLevel(TextureSampler, uv, 0).r;
        default: return 1;
    }
}

// The mask as a cloud shows it: its picture of 16 x 16, without the bars of the lamp's glass.
float SpotMaskSoft(int slot, float2 uv)
{
    float w = 0, h = 0, levels = 0;
    [branch] switch (slot)
    {
        case 0: SpotMask0.GetDimensions(0, w, h, levels); return SpotMask0.SampleLevel(TextureSampler, uv, max(levels - 5, 0)).r;
        case 1: SpotMask1.GetDimensions(0, w, h, levels); return SpotMask1.SampleLevel(TextureSampler, uv, max(levels - 5, 0)).r;
        case 2: SpotMask2.GetDimensions(0, w, h, levels); return SpotMask2.SampleLevel(TextureSampler, uv, max(levels - 5, 0)).r;
        case 3: SpotMask3.GetDimensions(0, w, h, levels); return SpotMask3.SampleLevel(TextureSampler, uv, max(levels - 5, 0)).r;
        default: return 1;
    }
}

// Cone, reflector mask and shadow of light i at x (camera-relative world); 1 for a point light. L: unit vector from x to
// the light. cone = false skips the cone test (the caller already clipped to the cone).
float SpotFactor(uint i, float3 x, float3 L, bool cone)
{
    float cosA = Lights[i].SpotDirCos.w;
    if (cosA < -1.5)
        return 1;
    if (cone && dot(-L, Lights[i].SpotDirCos.xyz) <= cosA)
        return 0;
    float4 sm = mul(float4(x, 1), Lights[i].Shadow);
    if (sm.w <= 1e-4)
        return 1;
    sm.xyz /= sm.w;
    return SpotMask((int)Lights[i].Factors.w, sm.xy) * SpotShadow((int)Lights[i].Factors.z, sm.xyz);
}

// The local lights on the underside of the sea with the game's light model (as Lighting/LightPoint.hlsl and LightSpot.hlsl):
// specular, plus diffuse when s.albedo is not 0. s.N points down, towards a camera under water; only lights under the water
// count, and the game's Schlick Fresnel is replaced by the water-to-air one, so lamps under water mirror in the surface beyond
// the critical angle. foamThere: also into foam the irradiance / pi on foam seen from down there, from the lights under the
// water, and from those over it FOAM_LETS of theirs. down: away from the air.
static const float FOAM_LETS = 0.5;     // the part of the light that thin foam lets through
float3 LocalLightsUnderside(SurfaceInterface s, float3 down, float2 pixel, bool foamThere, out float3 foam)
{
    s.f0 = 1; // the game's fresnel() is then 1; FresnelWaterToAir is applied per light below
    float3 acc = 0;
    foam = 0;
    uint count = LightCount();
    [loop] for (uint i = 0; i < count; i++)
    {
        if (!LightTouchesPixel(i, pixel))
            continue;
        float above = LightAboveWater(i);
        float3 toLight = Lights[i].PosRange.xyz - s.position;
        float d = length(toLight);
        float range = Lights[i].PosRange.w;
        if (above >= 1 && !foamThere || d >= range)
            continue;
        float3 L = toLight / d;
        float2 att = GetAttenuation(d, range, Lights[i].ColorFalloff.w);
        float k = att.x * SpotFactor(i, s.position, L, true);
        if (k <= 1e-5)
            continue;
        float3 c = CalculateLight(s, L, Lights[i].ColorFalloff.rgb, 1, Lights[i].Factors.x, Lights[i].Factors.y * att.y);
        c *= FresnelWaterToAir(saturate(dot(s.V, normalize(s.V + L))));
        acc += k * (1 - above) * c;
        float falls = dot(down, L);
        foam += Lights[i].ColorFalloff.rgb * (k * att.y * Lights[i].Factors.y * ((1 - above) * saturate(falls) + above * FOAM_LETS * saturate(-falls)));
    }
    foam /= M_PI;
    return acc;
}

// The local lights on the sea from above, mirrored by its waves as the sun is (SeaGlitter; variance: of the slope), plus diffuse
// when s.albedo is not 0. In the same loop into foam the irradiance / pi from the lights above the water
// on a surface facing foamN (Lambert, falloff, cone, mask, shadow), so foam is lit the way the sun lights it. The cone,
// mask and 7-tap spot shadow are taken once per light for both (M7 step 6: a separate foam loop paid them twice).
float3 LocalLightsSurfaceAndFoam(SurfaceInterface s, float variance, float3 foamN, float2 pixel, out float3 foam)
{
    float3 acc = 0;
    foam = 0;
    uint count = LightCount();
    [loop] for (uint i = 0; i < count; i++)
    {
        if (!LightTouchesPixel(i, pixel))
            continue;
        float above = LightAboveWater(i);
        float3 toLight = Lights[i].PosRange.xyz - s.position;
        float d = length(toLight);
        float range = Lights[i].PosRange.w;
        if (above <= 0 || d >= range)
            continue;
        float3 L = toLight / d;
        float2 att = GetAttenuation(d, range, Lights[i].ColorFalloff.w);
        float k = att.x * above * SpotFactor(i, s.position, L, true);
        if (k <= 1e-5)
            continue;
        float3 light = Lights[i].ColorFalloff.rgb * (k * att.y * Lights[i].Factors.y);
        acc += light * (SeaGlitter(s.N, s.V, L, variance) + s.albedo * (saturate(dot(s.N, L)) / M_PI));
        foam += light * saturate(dot(foamN, L));
    }
    foam /= M_PI;
    return acc;
}

// M8 step 7d: the irradiance / pi of the lamps in a cloud at x (camera-relative world): spray, or bubbles in the water. A cloud faces nowhere.
// Drops send most of the light on, so spray glows against a lamp as it does against the sun; a cloud of bubbles is brightest from the lamp's side.
// In both the light goes to and fro: of a lamp's glass only the shape is left, not the bars. A lamp in the water lights spray through the water,
// and the other way round: from the air the light goes down steeply, however low the lamp stands.
float3 LocalLightsInCloud(float3 x, float3 V, bool bubbles, float2 pixel)
{
    float3 acc = 0;
    uint count = LightCount();
    [loop] for (uint i = 0; i < count; i++)
    {
        if (!LightTouchesPixel(i, pixel))
            continue;
        float3 toLight = Lights[i].PosRange.xyz - x;
        float d = length(toLight), range = Lights[i].PosRange.w;
        if (d >= range)
            continue;
        float3 L = toLight / d;
        float cosA = Lights[i].SpotDirCos.w;
        float2 att = GetAttenuation(d, range, Lights[i].ColorFalloff.w);
        float k = att.x * att.y * Lights[i].Factors.y;
        [branch] if (cosA > -1.5)
        {
            if (dot(-L, Lights[i].SpotDirCos.xyz) <= cosA)
                continue;
            float4 sm = mul(float4(x, 1), Lights[i].Shadow);
            [branch] if (sm.w > 1e-4)
            {
                sm.xyz /= sm.w;
                k *= SpotMaskSoft((int)Lights[i].Factors.w, sm.xy) * SpotShadow((int)Lights[i].Factors.z, sm.xyz);
            }
        }
        if (k <= 1e-5)
            continue;
        float path = WaterPathFromLight(i, x), high = LightHeight(i);
        [flatten] if (high > 0)
            path = min(path, 1.5 * max(dot(Lights[i].UpHeight.xyz, toLight) - high, 0));
        k *= bubbles ? 0.5 + 0.5 * dot(V, L) : 0.6 + 0.6 * pow(saturate(-dot(V, L)), 4);
        acc += Lights[i].ColorFalloff.rgb * k * exp(-WaterExtinction() * path);
    }
    return acc / M_PI;
}

// Lamps above the water seen from below, through Snell's window (M7, added after the step 4 in-game check; the sun gets
// the same lobe in WaterPS.hlsl): each lamp's irradiance at the surface point x (falloff, cone, mask, shadow) spread over
// a lobe around the refracted view ray T, as sharp as the surface is smooth (spec). The water-to-air Fresnel is applied by
// the caller.
float3 LocalLightsThroughWindow(float3 x, float3 T, float spec, float2 pixel)
{
    float3 acc = 0;
    uint count = LightCount();
    [loop] for (uint i = 0; i < count; i++)
    {
        if (!LightTouchesPixel(i, pixel))
            continue;
        float above = LightAboveWater(i);
        float3 toLight = Lights[i].PosRange.xyz - x;
        float d = length(toLight);
        float range = Lights[i].PosRange.w;
        if (above <= 0 || d >= range)
            continue;
        float3 L = toLight / d;
        float lobe = pow(saturate(dot(T, L)), spec) * (spec + 2) / (2 * M_PI);
        if (lobe <= 1e-6)
            continue;
        float2 att = GetAttenuation(d, range, Lights[i].ColorFalloff.w);
        acc += Lights[i].ColorFalloff.rgb * (att.x * att.y * Lights[i].Factors.x * lobe * above * SpotFactor(i, x, L, true));
    }
    return acc;
}

// Clips [t0, t1] to the part of the ray o + t d inside the forward cone with apex c, unit axis a and cos of the half
// aperture cosA (< 1). The forward cone is convex, so the result is one interval. Returns false when nothing is left.
bool ClipToCone(float3 o, float3 d, float3 c, float3 a, float cosA, inout float t0, inout float t1)
{
    float3 w = o - c;
    float k = cosA * cosA;
    float da = dot(d, a), wa = dot(w, a);
    float A = da * da - k;
    float B = 2 * (da * wa - k * dot(w, d));
    float C = wa * wa - k * dot(w, w);
    float lo = t0, hi = t1;
    // Forward half-space: wa + t da >= 0.
    if (abs(da) > 1e-6)
    {
        float th = -wa / da;
        if (da > 0) lo = max(lo, th);
        else hi = min(hi, th);
    }
    else if (wa < 0)
        return false;
    // Inside the double cone: A t^2 + B t + C >= 0.
    if (abs(A) < 1e-6)
    {
        if (abs(B) < 1e-6)
        {
            if (C < 0)
                return false;
        }
        else
        {
            float tl = -C / B;
            if (B > 0) lo = max(lo, tl);
            else hi = min(hi, tl);
        }
    }
    else
    {
        float disc = B * B - 4 * A * C;
        if (disc < 0)
        {
            if (A < 0)
                return false; // A > 0: the whole line is inside the double cone
        }
        else
        {
            float sq = sqrt(disc);
            float r1 = (-B - sq) / (2 * A), r2 = (-B + sq) / (2 * A);
            if (r1 > r2) { float tmp = r1; r1 = r2; r2 = tmp; }
            if (A < 0) { lo = max(lo, r1); hi = min(hi, r2); }
            else if (lo < r1) hi = min(hi, r1);   // inside for t <= r1 or t >= r2; only one piece is in the forward half
            else lo = max(lo, r2);
        }
    }
    t0 = lo;
    t1 = hi;
    return t1 > t0;
}

// Reflector mask of spotlight i at x (1 for a point light).
float SpotMaskAt(uint i, float3 x)
{
    if (Lights[i].SpotDirCos.w < -1.5)
        return 1;
    float4 sm = mul(float4(x, 1), Lights[i].Shadow);
    return sm.w <= 1e-4 ? 1 : SpotMask((int)Lights[i].Factors.w, sm.xy / sm.w);
}

// Shadow of spotlight i (shadow map slot `slot`) at x with one tap instead of the 7-tap PCF; 1 outside the shadow map.
float SpotShadowTapAt(uint i, int slot, float3 x)
{
    float4 sm = mul(float4(x, 1), Lights[i].Shadow);
    if (sm.w <= 1e-4)
        return 1;
    sm.xyz /= sm.w;
    if (any(sm.xy <= 0) || any(sm.xy >= 1) || sm.z <= 0)
        return 1;
    float shadow = SpotShadowTap(slot, sm.xy, min(sm.z * (1 - 0.0001), 1 - pow(2, -20)));
    return 1 - (1 - shadow) * (1 - frame_.Light.shadowFadeout);
}

#define GLOW_PIECES 4
#define GLOW_SHADOW_TAPS 2 // per piece

// Light of the local lights scattered towards the camera by the water along the straight ray o + t d, t in [0, len]
// (d unit, camera-relative world; the whole segment under water). Single scattering, scaled like the M6 sunlit
// in-scattering (UnderwaterColor x extinction x irradiance / pi). Per light, the integral of its distance falloff along
// the part of the ray inside its sphere (and cone) is analytic. That part is cut into GLOW_PIECES pieces of equal falloff
// integral; in each, the water loss (view path + path from the light) is integrated exactly as a linear optical depth
// between the piece's ends, the range window, phase and reflector mask are taken at its middle, and a spot shadow is the
// mean of GLOW_SHADOW_TAPS one-tap lookups spread over the piece, shifted per pixel (a fixed pattern, not per frame).
// (M7 step 3 fix: one loss for the whole part, taken at the point nearest the light, made long beams green and several
// times too bright where the ray heads away from the light and blue and too dark where it heads towards it, with a hard
// edge between. Checked against brute-force integration on 160 random scenes: median error 3%, 95th percentile 14%.
// M7 step 4 fixes: a shadow taken once per ray, at the point nearest the light, cut dark ghost bands through the glow away
// from the real shadow; one on/off shadow per piece turned shadow shafts into stacked hard-edged slabs.)
float3 LocalLightsInScatter(float3 o, float3 d, float len, float2 pixel)
{
    float strength = LightParams.y;
    uint count = LightCount();
    if (strength <= 0 || count == 0)
        return 0;
    float3 ext = WaterExtinction();
    const float g = 0.5; // Henyey-Greenstein, relative to isotropic: brighter looking into the light
    // Interleaved gradient noise: where in its share of a piece each shadow tap lies, so the steps between pieces become
    // a fine pattern instead of hard edges.
    float jitter = frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
    float3 acc = 0;
    [loop] for (uint i = 0; i < count; i++)
    {
        if (!LightTouchesPixel(i, pixel))
            continue;
        float3 c = Lights[i].PosRange.xyz;
        float range = Lights[i].PosRange.w;
        float3 w = o - c;
        float b = dot(w, d);
        float disc = b * b - (dot(w, w) - range * range);
        if (disc <= 0)
            continue;
        float sq = sqrt(disc);
        float t0 = max(-b - sq, 0), t1 = min(-b + sq, len);
        float cosA = Lights[i].SpotDirCos.w;
        if (t1 <= t0 || (cosA > -1.5 && !ClipToCone(o, d, c, Lights[i].SpotDirCos.xyz, cosA, t0, t1)))
            continue;
        // Integral of 1 / (1 + k dist^2) dt over [t0, t1]: dist^2 = h^2 + (t + b)^2, k = falloff / range^2. Its
        // antiderivative atan((t + b) s) / (a s) also places the pieces: equal steps in u = atan((t + b) s).
        float k = Lights[i].ColorFalloff.w / (range * range);
        float a = 1 + k * max(dot(w, w) - b * b, 0);
        float s = sqrt(k / a);
        bool flat = s <= 1e-5; // no falloff: equal steps in t
        float u0 = flat ? t0 : atan((t0 + b) * s);
        float u1 = flat ? t1 : atan((t1 + b) * s);
        float integral = flat ? (t1 - t0) / a : (u1 - u0) / (a * s);
        int shadowSlot = cosA > -1.5 && LightParams.z > 0 ? (int)Lights[i].Factors.z : -1;

        float tauA = t0 + WaterPathFromLight(i, o + d * t0);
        float3 eA = exp(-ext * tauA);
        float3 sum = 0;
        [unroll] for (uint j = 0; j < GLOW_PIECES; j++)
        {
            float ub = lerp(u0, u1, (j + 1.0) / GLOW_PIECES);
            float um = lerp(u0, u1, (j + 0.5) / GLOW_PIECES);
            float tb = j == GLOW_PIECES - 1 ? t1 : (flat ? ub : tan(ub) / s - b);
            float tm = flat ? um : tan(um) / s - b;
            float tauB = tb + WaterPathFromLight(i, o + d * tb);
            float3 eB = exp(-ext * tauB);
            // Mean of exp(-ext tau) over the piece with tau linear between its ends; the geometric mean when nearly flat.
            float3 e = ext * (tauB - tauA);
            float3 big = step(1e-3, abs(e));
            float3 loss = lerp(sqrt(eA * eB), (eA - eB) / (big * e + (1 - big)), big);

            float3 x = o + d * tm;
            float3 toLight = c - x;
            float dm = max(length(toLight), 1e-4);
            float window = max(GetAttenuation(dm, range, 0).x, 0);
            float cosT = dot(toLight / dm, d);
            float phase = (1 - g * g) / pow(max(1 + g * g - 2 * g * cosT, 1e-4), 1.5);
            float shade = 1;
            [branch] if (shadowSlot >= 0)
            {
                shade = 0;
                [unroll] for (uint m = 0; m < GLOW_SHADOW_TAPS; m++)
                {
                    float us = lerp(u0, u1, (j + (m + jitter) / GLOW_SHADOW_TAPS) / GLOW_PIECES);
                    float ts = flat ? us : tan(us) / s - b;
                    shade += SpotShadowTapAt(i, shadowSlot, o + d * ts);
                }
                shade /= GLOW_SHADOW_TAPS;
            }
            sum += loss * (window * phase * SpotMaskAt(i, x) * shade);
            tauA = tauB;
            eA = eB;
        }
        acc += Lights[i].ColorFalloff.rgb * sum * (Lights[i].Factors.y * integral / GLOW_PIECES);
    }
    return acc * UnderwaterColor.rgb * ext * (strength / M_PI);
}

// Volume pass: the fraction of the local light at scene point x (surface normal n) that the water between the lights and
// x lets through, averaged over the listed lights weighted by how much each one lights x (falloff, cone, reflector mask
// and N.L, as the game's light passes; no shadow). fallback where no listed light reaches x.
// (M7 step 6 fix: without the mask and N.L, a headlamp outweighed every other lamp inside its whole 68-degree cone, also
// where its mask is dark, so the other lamps' light on the seabed there was dimmed by the short headlamp path: a brighter,
// hard-edged disc the size of the cone around the headlamp's spot.)
float3 LocalLightLoss(float3 x, float3 n, float2 pixel, float3 fallback)
{
    float3 ext = WaterExtinction();
    float3 acc = 0;
    float weight = 0;
    uint count = LightCount();
    [loop] for (uint i = 0; i < count; i++)
    {
        if (!LightTouchesPixel(i, pixel))
            continue;
        float3 toLight = Lights[i].PosRange.xyz - x;
        float d = length(toLight);
        float range = Lights[i].PosRange.w;
        if (d >= range)
            continue;
        float3 L = toLight / d;
        float nl = saturate(dot(n, L));
        float cosA = Lights[i].SpotDirCos.w;
        if (nl <= 0 || (cosA > -1.5 && dot(-L, Lights[i].SpotDirCos.xyz) <= cosA))
            continue;
        float2 att = GetAttenuation(d, range, Lights[i].ColorFalloff.w);
        float w = att.x * att.y * Lights[i].Factors.y * nl * SpotMaskAt(i, x) * dot(Lights[i].ColorFalloff.rgb, 1.0 / 3);
        acc += w * exp(-ext * WaterPathFromLight(i, x));
        weight += w;
    }
    return weight > 1e-6 ? acc / weight : fallback;
}

#endif
