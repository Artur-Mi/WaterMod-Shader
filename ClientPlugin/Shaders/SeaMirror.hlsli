// What the sea mirrors of the ships, shores and trees on the screen (PLAN 5.8). It looks into the small copy that SeaMirrorCS.hlsl makes
// of what stands above the water. Also compiled by the prototype's picture of a boat on the sea (tools/fluidbox/Shaders/SeaPictureCS.hlsl).
// The includer gives:
//   Texture2D<float2> MirrorThings, Texture2D<float4> MirrorLight    the copy, with its mip levels
//   MIRROR_SAMPLER                                                   linear, also between the levels, clamped
//   float2 ProjectToUv(float3 q, out float depth)                    where a point is on the screen (0..1), and its view depth
//   float2 TurnToUv(float3 d, float2 uv)                             how that changes for a point at uv, 1 m deep, moved by d
#ifndef SEA_MIRROR_HLSLI
#define SEA_MIRROR_HLSLI

#define MIRROR_GROWTH 1.6      // of the stretches that the ray's way over the screen is cut into

struct MirrorLevel
{
    uint Looks;         // stretches of the way, one wide look each; 0: no mirror
    uint Taps;          // looks at the image, side by side along its smear
    float Reach;        // m
    float2 Texels;      // the screen's size in texels of the copy
    float2 Cover;       // the part of the copy that the screen fills
};

// How far a mirrored ray may lie behind what it hits (m).
float MirrorSlack(float depth) { return 0.12 + 0.012 * depth; }

// Can a ray meet what the wide look shows, before it is 1 / w deep? Not what lies twice as far. (What lies before it may be a rail near the
// eye, with something behind it.)
bool MirrorNear(float2 thing, float w) { return thing.x > 0.002 && thing.y > thing.x * 0.5 * w; }

// The mirror image a pixel sees. P: its place, metres from the camera; V: to the camera; n: the wave's normal, turned as SeaFacing does;
// nx, ny: how that changes to the next pixel; up; variance: of the slopes a pixel cannot show. rgb: the thing's light times a; a: its share.
float4 SeaMirror(float3 P, float3 V, float3 n, float3 nx, float3 ny, float3 up, float variance, MirrorLevel level)
{
    float3 R = reflect(-V, n);
    R = normalize(R + up * max(0.02 - dot(R, up), 0));      // one that dives meets the next wave
    // Rays that come back towards the camera meet sides of things that are not on the screen
    float back = dot(R, V);
    if (level.Looks == 0 || back >= 0.4)
        return 0;

    float reach = level.Reach, z0, z1;
    float2 a = ProjectToUv(P, z0), b = ProjectToUv(P + R * reach, z1);
    if (z1 < 0.5 * z0)
    {
        // Coming nearer: only as far as half the way to the camera
        reach *= 0.5 * z0 / max(z0 - z1, 1e-3);
        b = ProjectToUv(P + R * reach, z1);
    }
    // Along the line on the screen 1 / depth goes evenly. As far as the screen's border
    float2 way = b - a, room = (way > 0 ? 1 - a : a) / max(abs(way), 1e-6);
    float end = saturate(min(room.x, room.y)), w0 = 1 / z0, w1 = 1 / z1 - w0, texels = length(way * level.Texels);
    if (texels * end < 0.5)
        return 0;

    // Does anything stand along the way? One look per stretch of it, as wide as the stretch is long. Over open sea that is all
    float whole = pow(MIRROR_GROWTH, level.Looks) - 1, grown = 1, lo = 0, hi = 0, lod = 0;
    float2 thing = 0;
    uint i = 0;
    [loop] for (; i < level.Looks; i++)
    {
        grown *= MIRROR_GROWTH;
        hi = end * (grown - 1) / whole;
        lod = max(log2(texels * (hi - lo)), 0);
        thing = MirrorThings.SampleLevel(MIRROR_SAMPLER, (a + way * (0.5 * (lo + hi))) * level.Cover, lod);
        [branch] if (MirrorNear(thing, w0 + min(w1 * lo, w1 * hi)))
            break;
        lo = hi;
    }
    [branch] if (i == level.Looks)
        return 0;

    // The waves inside the pixel, and those too small to be drawn, turn the ray: they smear the image to an ellipse on the screen, in texels
    // for a thing as far from the water as it is deep
    float3 across = normalize(cross(up, V)), along = cross(across, up);
    float smear = sqrt(0.5 * variance), nv = dot(n, V), z;
    float3 turns[4] = { along * smear, across * smear, nx * 0.29, ny * 0.29 };
    float xx = 1e-4, xy = 0, yy = 1e-4;
    [unroll] for (uint m = 0; m < 4; m++)
    {
        float2 d = TurnToUv(2 * (dot(turns[m], V) * n + nv * turns[m]), b) * level.Texels;
        xx += d.x * d.x; xy += d.x * d.y; yy += d.y * d.y;
    }
    float mid = 0.5 * (xx + yy), apart = sqrt(max(0.25 * (xx - yy) * (xx - yy) + xy * xy, 0));
    float widest = sqrt(mid + apart), narrow = sqrt(max(mid - apart, 0));
    float2 axis = abs(xy) > 1e-5 ? normalize(float2(xy, mid + apart - xx)) : xx > yy ? float2(1, 0) : float2(0, 1);

    // Where does the ray meet it? The wide look tells how deep the thing is, and the ray comes to that depth at one place: look there again,
    // closer, but no closer than the smear
    float at = 0, best = 0.02, slope = abs(w1) < 1e-7 ? 1e-7 : w1;
    [loop] for (; i < level.Looks; i++)
    {
        [branch] if (MirrorNear(thing, w0 + min(w1 * lo, w1 * hi)))
        {
            float gap = hi - lo, from = lo - 0.5 * gap, to = hi + 0.5 * gap, want = (thing.y / thing.x - w0) / slope, s = clamp(want, from, to);
            [unroll] for (uint k = 1; k <= 3; k++)
            {
                float finest = log2(max(narrow, widest * 0.3) * reach * s / z1 + 1);
                thing = MirrorThings.SampleLevel(MIRROR_SAMPLER, (a + way * s) * level.Cover, max(lod - 1.5 * k, finest));
                want = thing.x > 0.002 ? (thing.y / thing.x - w0) / slope : want;
                s = clamp(want, from, to);
            }
            // A thing beyond this stretch is a later one's. One before it: the ray is behind it already, a little if it hits it.
            // One it only comes near shows in part, if nothing better follows
            float z = 1 / (w0 + w1 * s), off = 1 / max(w0 + w1 * want, 1e-5) - z;
            if (abs(off) < MirrorSlack(z) && thing.x > best)
            {
                at = max(s, 0);
                best = thing.x;
                if (best > 0.4)
                    break;
            }
        }
        lo = hi;
        grown *= MIRROR_GROWTH;
        hi = end * (grown - 1) / whole;
        lod = max(log2(texels * (hi - lo)), 0);
        thing = MirrorThings.SampleLevel(MIRROR_SAMPLER, (a + way * (0.5 * (lo + hi))) * level.Cover, lod);
    }
    if (best <= 0.02)
        return 0;

    // The image there, smeared: looks side by side along the ellipse
    float zAt = 1 / (w0 + w1 * at), metres = reach * at / z1 * zAt, scale = metres / zAt;
    float2 uv = a + way * at;
    widest = min(sqrt(0.1 + widest * widest * scale * scale), 0.2 * level.Texels.y);
    narrow = min(sqrt(0.1 + narrow * narrow * scale * scale), widest);
    float space = 3.46 * widest / level.Taps;
    lod = max(log2(max(space, 2 * narrow)), 0);
    // Below the thing's foot is the water before it, which the ray cannot meet: that says nothing. Beside and above it the ray goes on
    float2 foot = (ProjectToUv(P + R * metres - up * (metres * dot(R, up)), z) - uv) * level.Texels;
    float down = max(length(foot), 1e-3), step = dot(axis, foot) / down, half_ = max(0.5 * exp2(lod), 0.5);
    float4 sum = 0;
    float open = 0;
    [loop] for (uint j = 0; j < level.Taps; j++)
    {
        float aside = space * (j + 0.5 - 0.5 * level.Taps);
        float2 there = uv + axis * aside / level.Texels, border = saturate(min(there, 1 - there) / 0.08);
        thing = MirrorThings.SampleLevel(MIRROR_SAMPLER, there * level.Cover, lod);
        float ahead = thing.x / max(thing.y, 1e-6) - zAt, slack = MirrorSlack(zAt);
        // Far behind the ray's end is something else. Far before it, a rail near the eye hides what is mirrored: that says nothing
        float is = saturate(2 - ahead / (slack + 0.15 * metres)), told = thing.x > 0.002 ? saturate(2 + ahead / (0.5 + slack + 0.3 * metres)) : 1;
        sum += MirrorLight.SampleLevel(MIRROR_SAMPLER, there * level.Cover, lod) * (is * told * border.x * border.y);
        open += max(saturate(0.5 + 0.5 * (down - aside * step) / half_), thing.x) - thing.x * (1 - told);
    }
    return sum / max(open, 0.05) * saturate((0.4 - back) / 0.4);
}
#endif
