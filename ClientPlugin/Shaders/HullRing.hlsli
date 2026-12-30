// M8 step 7e (D29): the wave of a ship that falls into the sea runs on beyond the simulation's box. Along a line round the ship, RING_IN inside the box's
// sides, the simulated height is written down at every step (K_RING). Outside, the sea is as high as it was at the nearest point of that line when the wave
// that is here now went through there: the same wave, later and lower. So it goes on without a seam, whatever the ship's size and way of falling.
// The line is a rectangle with round corners, as far from the hull all round. What was written lies in the height patch, under its own rows: a column for
// each part of the line, a row for each moment, RING_T of them in turn.
#ifndef HULL_RING_HLSLI
#define HULL_RING_HLSLI

#define RING_S 256              // HullBox.RingColumns, RingRows, RingIn, RingFar
#define RING_T 256
#define RING_IN 6.0             // m
#define RING_FAR 70.0           // m beyond the line: there it has died down
#define RINGS (FELL && RoomHigh.w > 0)
#define RING_BEFORE RoomLow.x   // the clock at the step before, in rows
#define RING_NOW RoomHigh.x     // now; for the sea's shaders between the last two steps
#define RING_SLOW RoomHigh.y    // rows that go by while the wave runs a metre
#define RING_ROUND RoomHigh.z   // m: the radius of the line's corners

static const float RING_QUARTER = 1.5707963;

// The rectangle that the line goes round at RING_ROUND: its low corner and its sides (box metres), and the line's length
float RingLine(out float2 low, out float2 side)
{
    low = RING_IN + RING_ROUND;
    side = max(BoxSize.xz * BoxSize.y - 2 * low, 0.1);
    return 2 * (side.x + side.y) + 4 * RING_QUARTER * RING_ROUND;
}

// The point s metres along it, from the low end of the side at low z, towards +x; n: the way out
float2 RingPoint(float s, float2 low, float2 side, out float2 n)
{
    float2 at = low, way = float2(1, 0);
    n = float2(0, -1);
    [unroll] for (int k = 0; k < 4; k++)
    {
        float len = k & 1 ? side.y : side.x;
        if (s <= len) return at + way * s + n * RING_ROUND;
        s -= len; at += way * len;
        if (s <= RING_QUARTER * RING_ROUND)
        {
            float sn, cs; sincos(s / RING_ROUND, sn, cs);
            n = n * cs + way * sn;
            return at + n * RING_ROUND;
        }
        s -= RING_QUARTER * RING_ROUND;
        n = way; way = float2(-way.y, way.x);
    }
    return low + n * RING_ROUND;
}

// b: box metres. x: height (m), yz: slope along the box's x and z. 0 inside the line and too far out. By Load: the vertex stage has no sampler bound.
float3 RingAt(Texture2D<float4> map, float2 b)
{
    float2 low, side; float len = RingLine(low, side);
    float2 q = clamp(b - low, 0, side), off = b - low - q;
    float d = length(off), away = d - RING_ROUND, reach = min(RING_FAR, (RING_T - 8) / max(RING_SLOW, 0.01));
    [branch] if (away <= 0.5 || away >= reach) return 0;
    float when = RING_NOW - away * RING_SLOW;
    [branch] if (when < 1) return 0;        // it has not come so far yet
    // Which side or corner: by the signs, which are exact. n is (0, -1) all along the side at low z
    float2 n = off / d; float s, a;
    if (n.y < 0 && n.x >= 0)       { a = atan2(n.x, -n.y); s = q.x; }
    else if (n.x > 0)              { a = RING_QUARTER + atan2(n.y, n.x); s = side.x + q.y; }
    else if (n.y > 0)              { a = 2 * RING_QUARTER + atan2(-n.x, n.y); s = 2 * side.x + side.y - q.x; }
    else                           { a = 3 * RING_QUARTER + atan2(-n.y, -n.x); s = 2 * (side.x + side.y) - q.y; }
    s += RING_ROUND * a;
    // Smooth in both, and so is the slope: a quadratic spline over 3 x 3
    float2 t = float2(s * RING_S / len, when); int2 c = (int2)floor(t + 0.5); float2 f = t - c;
    float2 w[3] = { 0.5 * (0.5 - f) * (0.5 - f), 0.75 - f * f, 0.5 * (0.5 + f) * (0.5 + f) }, g[3] = { f - 0.5, -2 * f, f + 0.5 };
    float3 h = 0; int row = 2 * (int)BoxSize.z;
    [unroll] for (int j = 0; j < 3; j++) [unroll] for (int i = 0; i < 3; i++)
    {
        float v = map.Load(int3((c.x + i - 1) & (RING_S - 1), row + ((c.y + j - 1) & (RING_T - 1)), 0)).x;
        h += v * float3(w[i].x * w[j].y, g[i].x * w[j].y, w[i].x * g[j].y);
    }
    // It spreads over a longer front, and dies down
    float broad = RING_ROUND + 0.5 * min(side.x, side.y);
    float amount = sqrt(broad / (broad + away)) * exp(-away / 80) * smoothstep(reach, 0.6 * reach, away);
    float outward = amount * (-h.z * RING_SLOW - h.x * (0.5 / (broad + away) + 1.0 / 80));
    float along = amount * h.y * RING_S / len * (all(off != 0) ? RING_ROUND / d : 1);
    return float3(amount * h.x, n * outward + float2(-n.y, n.x) * along);
}

#endif
