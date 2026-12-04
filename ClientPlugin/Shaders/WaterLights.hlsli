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

bool LightTouchesPixel(uint i, float2 pixel)
{
    float4 r = Lights[i].Rect;
    return all(pixel >= r.xy) && all(pixel <= r.zw);
}

// 1 for a light above the water, 0 under it; blended over +-0.5 m so a light crossing the surface does not pop.
float LightAboveWater(uint i)
{
    return saturate(0.5 + Lights[i].UpHeight.w);
}

// Metres of water on the path from light i to x (camera-relative world). Depths are measured from the mean sea surface
// along the light's own up; the planet's curvature is negligible within a light's range. When the path crosses the
// surface it is bent there (Snell): in the water it runs at most ~49 deg from vertical, so a lamp above the sea reaches a
// point 1 m deep and 40 m away through ~1.5 m of water, not the ~10 m of the straight line (which turned distant beams
// deep blue).
float WaterPathFromLight(uint i, float3 x)
{
    float3 c = Lights[i].PosRange.xyz;
    float zl = -Lights[i].UpHeight.w;
    float zx = zl - dot(Lights[i].UpHeight.xyz, x - c);
    float len = length(x - c);
    if (zl >= 0 && zx >= 0)
        return len;
    if (zl <= 0 && zx <= 0)
        return 0;
    // One end in the air at height ha, the other in the water at depth zw, hd apart horizontally. Find the sine of the
    // angle in the water (s) where the bent path covers hd: ha tan(i) + zw tan(t) = hd, sin(i) = IOR s. Monotonic in s,
    // so bisect over [0, 1 / IOR).
    float ha = -min(zl, zx), zw = max(zl, zx);
    float hd = sqrt(max(len * len - (zl - zx) * (zl - zx), 0));
    float lo = 0, hi = 0.9999 / WATER_IOR;
    [unroll] for (int k = 0; k < 8; k++)
    {
        float s = 0.5 * (lo + hi);
        float si = WATER_IOR * s;
        float cover = ha * si * rsqrt(1 - si * si) + zw * s * rsqrt(1 - s * s);
        if (cover > hd) hi = s; else lo = s;
    }
    float st = 0.5 * (lo + hi);
    return zw * rsqrt(1 - st * st);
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

// The local lights on the water surface with the game's light model (as Lighting/LightPoint.hlsl and LightSpot.hlsl):
// specular, plus diffuse when s.albedo is not 0. fromBelow: s is the underside (s.N points down, towards a camera under
// water); only lights under the water count, and the game's Schlick Fresnel is replaced by the water-to-air one, so
// lamps under water mirror in the surface beyond the critical angle.
float3 LocalLightsSurface(SurfaceInterface s, float2 pixel, bool fromBelow)
{
    if (fromBelow)
        s.f0 = 1; // the game's fresnel() is then 1; FresnelWaterToAir is applied per light below
    float3 acc = 0;
    uint count = (uint)LightParams.x;
    [loop] for (uint i = 0; i < count; i++)
    {
        if (!LightTouchesPixel(i, pixel))
            continue;
        float above = LightAboveWater(i);
        float side = fromBelow ? 1 - above : above;
        float3 toLight = Lights[i].PosRange.xyz - s.position;
        float d = length(toLight);
        float range = Lights[i].PosRange.w;
        if (side <= 0 || d >= range)
            continue;
        float3 L = toLight / d;
        float2 att = GetAttenuation(d, range, Lights[i].ColorFalloff.w);
        float k = att.x * side * SpotFactor(i, s.position, L, true);
        if (k <= 1e-5)
            continue;
        float3 c = CalculateLight(s, L, Lights[i].ColorFalloff.rgb, 1, Lights[i].Factors.x, Lights[i].Factors.y * att.y);
        if (fromBelow)
            c *= FresnelWaterToAir(saturate(dot(s.V, normalize(s.V + L))));
        acc += k * c;
    }
    return acc;
}

// Irradiance / pi at x on a surface facing n from the local lights above the water (Lambert, the game's falloff, cone,
// mask and shadow): lights the foam the way the sun does.
float3 LocalLightsDiffuse(float3 x, float3 n, float2 pixel)
{
    float3 acc = 0;
    uint count = (uint)LightParams.x;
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
        float2 att = GetAttenuation(d, range, Lights[i].ColorFalloff.w);
        acc += Lights[i].ColorFalloff.rgb * (att.x * att.y * Lights[i].Factors.y * saturate(dot(n, L)) * above * SpotFactor(i, x, L, true));
    }
    return acc / M_PI;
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

// Light of the local lights scattered towards the camera by the water along the straight ray o + t d, t in [0, len]
// (d unit, camera-relative world; the whole segment under water). Single scattering, scaled like the M6 sunlit
// in-scattering (UnderwaterColor x extinction x irradiance / pi). Per light, the integral of its distance falloff along
// the part of the ray inside its sphere (and cone) is analytic; its range window, spot mask and shadow, phase and water
// extinction are taken at the point of that part nearest the light.
float3 LocalLightsInScatter(float3 o, float3 d, float len, float2 pixel)
{
    float strength = LightParams.y;
    uint count = (uint)LightParams.x;
    if (strength <= 0 || count == 0)
        return 0;
    float3 ext = WaterExtinction();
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
        // The segment point nearest the light.
        float tc = clamp(-b, t0, t1);
        float3 xc = o + d * tc;
        float dc = length(c - xc);
        float3 L = (c - xc) / max(dc, 1e-4);
        // Integral of 1 / (1 + k dist^2) dt over [t0, t1]: dist^2 = h^2 + (t + b)^2, k = falloff / range^2.
        float k = Lights[i].ColorFalloff.w / (range * range);
        float a = 1 + k * max(dot(w, w) - b * b, 0);
        float s = sqrt(k / a);
        float integral = s > 1e-5 ? (atan((t1 + b) * s) - atan((t0 + b) * s)) / (a * s) : (t1 - t0) / a;
        float window = max(GetAttenuation(dc, range, 0).x, 0);
        // Henyey-Greenstein, g 0.5, relative to isotropic: brighter looking into the light.
        float g = 0.5;
        float phase = (1 - g * g) / pow(max(1 + g * g - 2 * g * dot(L, d), 1e-4), 1.5);
        float3 transmit = exp(-ext * (tc + WaterPathFromLight(i, xc)));
        float spot = SpotFactor(i, xc, L, false);
        acc += Lights[i].ColorFalloff.rgb * transmit * (Lights[i].Factors.y * integral * window * phase * spot);
    }
    return acc * UnderwaterColor.rgb * ext * (strength / M_PI);
}

// Volume pass: the fraction of the local light at scene point x that the water between the lights and x lets through,
// averaged over the listed lights weighted by how much each one lights x (falloff and cone; no mask, shadow or N.L).
// fallback where no listed light reaches x.
float3 LocalLightLoss(float3 x, float2 pixel, float3 fallback)
{
    float3 ext = WaterExtinction();
    float3 acc = 0;
    float weight = 0;
    uint count = (uint)LightParams.x;
    [loop] for (uint i = 0; i < count; i++)
    {
        if (!LightTouchesPixel(i, pixel))
            continue;
        float3 toLight = Lights[i].PosRange.xyz - x;
        float d = length(toLight);
        float range = Lights[i].PosRange.w;
        if (d >= range)
            continue;
        float cosA = Lights[i].SpotDirCos.w;
        if (cosA > -1.5 && dot(-toLight / d, Lights[i].SpotDirCos.xyz) <= cosA)
            continue;
        float2 att = GetAttenuation(d, range, Lights[i].ColorFalloff.w);
        float w = att.x * att.y * Lights[i].Factors.y * dot(Lights[i].ColorFalloff.rgb, 1.0 / 3);
        acc += w * exp(-ext * WaterPathFromLight(i, x));
        weight += w;
    }
    return weight > 1e-6 ? acc / weight : fallback;
}

#endif
