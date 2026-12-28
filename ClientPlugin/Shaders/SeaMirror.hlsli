// What the sea mirrors of the ships and shores on the screen (PLAN 5.8, M5). Also compiled by the prototype's picture of a boat on the
// sea (tools/fluidbox/Shaders/SeaPictureCS.hlsl). The includer gives, for a place on the screen (uv, 0..1):
//   float  MirrorDepth(float2 uv)                    the view depth of what stands there (m), very deep for the sky
//   float3 MirrorColor(float2 uv)                    its colour
//   float2 ProjectToUv(float3 q, out float depth)    where a point is on the screen, and its view depth
//
// Two parts. SeaMirrorWay follows one ray per pixel and says how far it goes. The four pixels of a square then share the nearest of
// their answers (the includer does that), and SeaMirrored looks at the image around there: as far as the waves inside the pixel and
// those too small to be drawn spread it. One ray alone gives grain: the next pixel is on another ripple and meets something else.
#ifndef SEA_MIRROR_HLSLI
#define SEA_MIRROR_HLSLI

#define MIRROR_TAPS 6           // looks per pixel around the place found
#define MIRROR_GROWTH 1.3      // of the steps

// How far a mirrored ray may lie behind what it hits (m).
float MirrorSlack(float depth) { return 0.12 + 0.012 * depth; }

// Follows the ray from P along R (metres from the camera): metres to what it meets, 0: nothing, the sky.
//
// The steps are laid out on the screen, not in metres: the first few pixels long, each longer than the one before. (Until 2026-12-28
// they were metres, the first one 7 m of them: most rays stepped over a boat, and which did changed from pixel to pixel.) Between two
// looks the ray's depth is known, so a thing is not missed when only one of the two shows it: the ray meets its plane in between, and
// two more looks there settle it.
// offset: 0..1, which part of the first step to take: the pixels of a square look at different places.
float SeaMirrorWay(float3 P, float3 R, uint steps, float reach, float offset, float2 res)
{
    // Rays that come back towards the camera meet sides of things that are not on the screen
    if (steps == 0 || dot(R, -normalize(P)) >= 0.4)
        return 0;
    float z0, z1;
    float2 a = ProjectToUv(P, z0), b = ProjectToUv(P + R * reach, z1);
    if (z1 < 0.5 * z0)
    {
        // Coming nearer: only as far as half the way to the camera
        reach *= 0.5 * z0 / max(z0 - z1, 1e-3);
        b = ProjectToUv(P + R * reach, z1);
    }
    // Along the line on the screen 1 / depth goes evenly. As far as the screen's border
    float2 way = b - a, room = (way > 0 ? 1 - a : a) / max(abs(way), 1e-6);
    float end = saturate(min(room.x, room.y)), w0 = 1 / z0, w1 = 1 / z1 - w0;
    if (length(way * res) * end < 1)
        return 0;

    float whole = pow(MIRROR_GROWTH, steps) - 1, grown = pow(MIRROR_GROWTH, offset - 1);
    float s = 0, z = z0, seen = MirrorDepth(a), at = 0;
    [loop] for (uint i = 0; i < steps; i++)
    {
        grown *= MIRROR_GROWTH;
        float sn = min(end * (grown * MIRROR_GROWTH - 1) / whole, end), zn = 1 / (w0 + w1 * sn), seenNow = MirrorDepth(a + way * sn);
        // Behind what stands here, in front of it before. Or in front of what stood there before, and past it now
        float plane = seenNow < zn && seenNow > z - MirrorSlack(z) ? seenNow : seen < zn && seen >= z ? seen : 0;
        [branch] if (plane > 0)
        {
            float m = sn, off = 1e9;
            [unroll] for (uint k = 0; k < 2; k++)
            {
                m = abs(w1) < 1e-7 ? sn : clamp((1 / plane - w0) / w1, s, sn);
                plane = MirrorDepth(a + way * m);
                off = abs(plane - 1 / (w0 + w1 * m));
            }
            if (off < MirrorSlack(z) + 0.05 * abs(zn - z))
            {
                at = m;
                break;
            }
        }
        s = sn;
        z = zn;
        seen = seenNow;
    }
    // From the share of the line on the screen to metres along the ray
    return at > 0 ? max(reach * at / (z1 * (w0 + w1 * at)), 0.02) : 0;
}

// The mirror image a pixel sees. n: the wave's normal, turned as SeaFacing does; nx, ny: how it changes to the next pixel; way: metres
// to what the rays around here meet; variance: of the slopes a pixel cannot show; mine: 0..3, which pixel of the square this is. rgb: the thing's light times a, a: its share.
float4 SeaMirrored(float3 P, float3 V, float3 n, float3 nx, float3 ny, float3 up, float variance, float way, uint mine)
{
    // Slopes along the line of sight lift and lower the image, those across it hardly move it. Evenly spread, 3.46 is their width
    float3 across = normalize(cross(up, V)), along = cross(across, up) * (3.46 * sqrt(0.5 * variance));
    float4 sum = 0;
    float known = 0;
    [unroll] for (uint i = 0; i < MIRROR_TAPS; i++)
    {
        // Evenly over the pixel and over the slopes, other places in each pixel of the square
        uint j = 4 * i + mine;
        float2 h = frac(float2((j + 0.5) / (4 * MIRROR_TAPS), j * 0.6180340 + 0.25)) - 0.5;
        float3 R = reflect(-V, normalize(n + nx * h.x + ny * h.y + along * (frac(j * 0.3819660 + 0.2) - 0.5)));
        R += up * max(0.02 - dot(R, up), 0);
        float z;
        float2 uv = ProjectToUv(P + R * way, z);
        float ahead = MirrorDepth(uv) - z, slack = MirrorSlack(z);
        // Far behind the ray's end: the sky or something else there. Far before it: a rail near the eye hides what is mirrored, so
        // that look says nothing
        float there = ahead < slack + 0.1 * way && z > 0, told = ahead > -(1 + slack + 0.3 * way);
        float2 border = saturate(min(uv, 1 - uv) / 0.08);
        there *= told * border.x * border.y * saturate((0.4 - dot(R, V)) / 0.4);
        sum += float4(MirrorColor(uv) * there, there);
        known += told;
    }
    return sum / max(known, 1);
}

// The nearer of two answers of SeaMirrorWay
float NearerWay(float a, float b) { return a < 0.01 ? b : b < 0.01 ? a : min(a, b); }
#endif
