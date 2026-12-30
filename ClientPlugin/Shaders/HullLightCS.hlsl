// A ship's waves and foam without the water's simulation, for graphics cards that cannot pay for it (docs/milestones/contact.md, C7).
// It fills what the simulation fills, the raw heights of the height patch and the pool of drops and foam, so all that is drawn from them is the same.
//
// The waves: the sea as a sum of waves, each at its own speed as in deep water (h'' = -g k h), moved on exactly in the spectrum. The hull pushes
// the sea up ahead of it and lets it sink behind its bow's corner and at its stern; how strongly was fitted to the simulation's own heights.
// The grid lies along the world's axes and goes with the ship: that is a turn of each wave, so nothing is blurred by it.
//   K_LDRAFT    how deep the hull is under the sea over each cell of the grid
//   K_LPUSH     where the hull pushes water away and where it leaves a hole, from that and the hull's speed
//   K_LSOURCE   the sea raised and lowered by it (m/s); the waves are taken out at the grid's edge, or they would come in again on its other side
//   K_LROWS     Fourier transform along the rows; with BACK the way back, to heights
//   K_LCOLUMNS  along the columns, the waves moved on by a step, and the columns back. Half of them: LN / 2 groups
//   K_LPATCH    the heights where the ship's box has its height patch
//   K_LTHROW    drops and foam, thrown where water is pushed and torn
//   K_LDROPS    they fly, fall, float with the sea and fade
//
// Run by the game (Render/LightShip.cs) and by the prototype (tools/fluidbox/LightWater.cs), with the constants of Render/LightLay.cs.
#ifdef SIM_REG
#define LIGHT_REG b2
#else
#define LIGHT_REG b13
#endif
#include "HullFluidCS.hlsl"

#define LN 256
cbuffer Light : register(LIGHT_REG)
{
    float4 GridAt;      // a point of the box (m), turned by zw = (cos, sin), plus xy: its place in the grid (cells)
    float4 GridMove;    // xy: how far the grid moved in this step (m), along the world's axes; zw: the ship's way through the water, 1 long
    float4 Ship;        // speed (m/s), draft (m), how much of its full wave she makes (0..1), a grid cell (m)
    float4 Ground;      // xy: the box's corner in the world (m, wrapped to 0..256); z: half her beam (m); w: s, for noise that changes
    float4 ShipAt;      // xy: her middle in the grid (cells); z: how white (1 as the simulation); w: how much of her foam she makes at this speed (0..1)
    float4 Surge;       // x: which surge of the water before a blunt bow this is, and how far it has come (its fraction); y: how far ahead of her middle her bow is (m); z: how much of her is at the surface (1: she floats, 0: her deck is well under)
};
static const float LG = 9.81;
// The water a bigger ship throws goes further and stays longer: 1 for the boats it was fitted to (1.5 m of draft and less)
float Size() { return clamp(sqrt(Ship.y / 1.5), 1, 2.5); }
// How narrow she is for the water she piles up before her: 1 for the boat it was fitted to (7.5 m wide, 1.5 m of draft), more for a narrower one. It runs off to her sides the sooner
float Narrow() { return min(2.5 * Ship.y / Ground.z, 1.75); }
// 1: her bow is a wall, 0: it is pointed. Only a wall takes water along with it
#define WALL(bow) smoothstep(0.3, 0.6, bow[1] / max((float)bow[0], 1))
// 1 in the water that goes with her before her bow, 0 beyond its round edge. off: metres from her middle, along the world's axes; from: where it begins behind her bow (m)
float GoesWithHer(float2 off, float2 from)
{
    float ahead = dot(off, GridMove.zw) - Surge.y, across = dot(off, float2(-GridMove.w, GridMove.z)), far = 6 * Size() / Narrow();
    return smoothstep(from.x, from.y, ahead) * smoothstep(1.15, 0.8, length(float2(max(ahead, 0) / far, across / (Ground.z + 1.2 * far))));
}

float2 GridOf(float2 b) { return float2(GridAt.z * b.x - GridAt.w * b.y, GridAt.w * b.x + GridAt.z * b.y) / Ship.w + GridAt.xy; }
float2 BoxOf(float2 g) { float2 d = (g - GridAt.xy) * Ship.w; return float2(GridAt.z * d.x + GridAt.w * d.y, -GridAt.w * d.x + GridAt.z * d.y); }
float2 WayInBox(float2 w) { return float2(GridAt.z * w.x + GridAt.w * w.y, -GridAt.w * w.x + GridAt.z * w.y); }
float2 WayInWorld(float2 b) { return float2(GridAt.z * b.x - GridAt.w * b.y, GridAt.w * b.x + GridAt.z * b.y); }
bool InBox(float2 b, float margin) { return all(b > -margin) && all(b < N.xz * Dx + margin); }
int LAt(int2 c) { return c.x + LN * c.y; }

float LSpot(int2 c) { c &= 63; return Rand((uint)c.x * 73856093u ^ (uint)c.y * 19349663u); }
float LNoise(float2 p)
{
    int2 c = (int2)floor(p); float2 f = p - c; f = f * f * (3 - 2 * f);
    return lerp(lerp(LSpot(c), LSpot(c + int2(1, 0)), f.x), lerp(LSpot(c + int2(0, 1)), LSpot(c + int2(1, 1)), f.x), f.y);
}

// Before a blunt bow the sea comes in surges: it shoots up along the wall, leans over, falls down ahead of her and runs out, and the next one rises.
// Not all of her width at once. 0..1: how far it has come; from 1 on the next
float SurgeAt(float across) { return Surge.x + 0.55 * LNoise(float2(across / (3.2 * Size()) + 40, Ground.w * 0.23)); }

#if defined(K_LDRAFT)
RWStructuredBuffer<float> Draft : register(u0);
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    float2 b = BoxOf(id.xy + 0.5); float deep = 0;
    [branch] if (InBox(b, 0))
    {
        float rest = RestY * Dx, most = Ship.y * 1.1, part = most / 10;
        // Far from the hull at half her draft: nothing of it in this column
        [branch] if (HullSdf(float3(b.x, rest - 0.5 * most, b.y)) < 0.5 * most + Ship.w)
            [loop] for (int i = 0; i < 10; i++) deep += part * saturate(0.5 - HullSdf(float3(b.x, rest - (i + 0.5) * part, b.y)) / Ship.w);
    }
    Draft[LAt(id.xy)] = deep;
}
#endif

#if defined(K_LPUSH)
StructuredBuffer<float> Draft : register(t0);
RWStructuredBuffer<int> Bow : register(u1);         // all the water pushed away, and what of it by a wall that comes head on; then the cells where any is: LN - the lowest, the highest + 1
RWStructuredBuffer<float4> Push : register(u0);     // m/s: water pushed away (+) or let in (-); the hull's side there, outwards (x, z); how fast it comes (m/s)
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy; float4 o = 0;
    float2 b = BoxOf(c + 0.5);
    // Not at the box's sides: a ship longer than it is cut off there, and that is no stern
    [branch] if (InBox(b, -4 * Ship.w))
    {
        // The slope of the draft, softened over a cell
        float2 g = 0;
        [loop] for (int j = -3; j <= 3; j++) [loop] for (int i = -3; i <= 3; i++)
            g += float2(i, j) * exp(-0.5 * (i * i + j * j)) * Draft[LAt((c + int2(i, j)) & (LN - 1))];
        g *= 0.15915 / Ship.w;
        float2 v = WayInWorld(HullVelAt(float3(b.x, RestY * Dx, b.y)).xz);
        float push = -dot(v, g), steep = length(g);
        [flatten] if (abs(push) > 0.05 * Ship.x * Ship.y && steep > 1e-4) o = float4(push, -g / steep, push / steep);
    }
    [branch] if (o.x > 0)
    {
        float blunt = saturate(o.w / Ship.x); int much = (int)(o.x * 256);
        InterlockedAdd(Bow[0], much); InterlockedAdd(Bow[1], (int)(much * blunt * blunt));
        InterlockedMax(Bow[2], LN - c.x); InterlockedMax(Bow[3], LN - c.y); InterlockedMax(Bow[4], c.x + 1); InterlockedMax(Bow[5], c.y + 1);
    }
    Push[LAt(c)] = o;
}
#endif

#if defined(K_LSOURCE)
static const float Ahead = 4.0;             // m: so far ahead of her the sea piles up before a bow
StructuredBuffer<float4> Push : register(t0);
StructuredBuffer<float> Heights : register(t1);
StructuredBuffer<int> Bow : register(t3);
StructuredBuffer<int> Churn : register(t2);         // 256 for each drop of foam that lies there
RWStructuredBuffer<float2> Lines : register(u0);
static const float Heaves = 0.9, Boils = 3.2;       // how much more and less of the wave a surge makes; m/s: how fast white water rises and sinks in lumps
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy; float s = 0;
    [branch] if (Ship.x > 0.2 && InBox(BoxOf(c + 0.5), 8))
    {
        float2 d = GridMove.zw, a = float2(-d.y, d.x), off = (c + 0.5 - ShipAt.xy) * Ship.w; float sum = 0, sumBlunt = 0, wide = lerp(0.4, 0.8, Ship.z);
        float turn = 6.28318530718 * SurgeAt(dot(off, a)); float2 at = c - d * (Ahead * Size() / Ship.w), at2 = c - d * (Ahead * (1.15 - 0.55 * cos(turn)) * Size() / Ship.w);     // only what a wall piles up surges
        // Only where that reaches water she pushes: a few of a hundred cells
        float2 far = (abs(d) * 3.2 + abs(a) * max(1.6, 4 * wide)) * Size() / Ship.w + 1, low = LN - float2(Bow[2], Bow[3]), high = float2(Bow[4], Bow[5]) - 1;
        [branch] if (all(max(at, at2) + far >= low) && all(min(at, at2) - far <= high))
        [loop] for (int j = -4; j <= 4; j++) [loop] for (int i = -4; i <= 4; i++)
        {
            float2 q = (d * (i * 0.8) + a * (j * 0.4)) * Size() / Ship.w, q2 = (d * (i * 0.8) + a * (j * wide)) * Size() / Ship.w;      // 1.5 m along her way, 0.75 m across; a wall that comes fast piles it up wider
            float4 there = Push[LAt((int2)round(at + q) & (LN - 1))], there2 = Push[LAt((int2)round(at2 + q2) & (LN - 1))]; float w = exp(-0.5 * (i * i * 0.2844 + j * j * 0.2844)), b = saturate(there.w / max(Ship.x, 0.1)), b2 = saturate(there2.w / max(Ship.x, 0.1));
            sum += w * max(there.x, 0) * (1 - b * b); sumBlunt += w * max(there2.x, 0) * b2 * b2;
        }
        s += (sum + sumBlunt * (1 + Heaves * sin(turn))) * 0.04527 * lerp(0.7, 1.45, Ship.z);
        // Behind the corner of a blunt bow the sea falls away from her
        float4 p = Push[LAt((int2)round(c + d * 0.5 / Ship.w) & (LN - 1))]; float blunt = saturate(p.w / max(Ship.x, 0.1)); blunt *= blunt;
        s -= max(p.x, 0) * blunt * 1.6 * Ship.z;
        s += min(Push[LAt(c)].x, 0) * lerp(0.1, 1.0, Ship.z);
        s *= Surge.z;
    }
    // Where it is white the water still churns: lumps that rise and sink, and the waves that go out from them
    [branch] if (Ship.x > 0.2 && Churn[LAt(c)] > 0)
    {
        float white = 1 - exp(-Churn[LAt(c)] / (256.0 * 4)); float2 w = WayInWorld(BoxOf(c + 0.5)) + Ground.xy, q = float2(0.6 * w.x - 0.8 * w.y, 0.8 * w.x + 0.6 * w.y);
        // Before her bow it is a roller that goes with her: a heap as far as it is white, with a steep edge
        float roller = GoesWithHer((c + 0.5 - ShipAt.xy) * Ship.w, float2(-5, -1)) * WALL(Bow), lip = min(0.05 * Ship.x * Ship.x / (2 * LG), 0.28);
        s += white * roller * max(lip - Heights[LAt(c)], 0) * 4;
        s += white * Boils * (LNoise(w / 1.5 + Ground.w * float2(0.9, 0.5)) - LNoise(q / 1.5 - Ground.w * float2(0.5, 0.9))) * sqrt(saturate(Ship.x / 10));
    }
    float2 edge = min(c + 0.5, LN - 0.5 - c); float out_ = 1 - saturate(min(edge.x, edge.y) / 24);
    s -= Heights[LAt(c)] * (1 - exp(-8 * out_ * out_ * Dt)) / Dt;
    Lines[LAt(c)] = float2(s, 0);
}
#endif

#if defined(K_LROWS) || defined(K_LCOLUMNS)
groupshared float2 A[LN];
groupshared float2 B[LN];
float2 Times(float2 a, float2 b) { return float2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x); }
float2 Turned(float turns) { float s, c; sincos(6.28318530718 * turns, s, c); return float2(c, s); }
// As in SeaWavesCS.hlsl: one of four stages, 64 threads with four values each, the way back (e^+i). There: conjugates before and after.
void Stage(uint j, uint size, bool fromA)
{
    uint k = j % size; float2 v[4];
    [unroll] for (uint r = 0; r < 4; r++)
    {
        float2 x = fromA ? A[j + r * 64] : B[j + r * 64];
        v[r] = r == 0 ? x : Times(x, Turned((float)(r * k) / (4 * size)));
    }
    float2 p = v[0] + v[2], q = v[0] - v[2], s = v[1] + v[3], t = v[1] - v[3]; t = float2(-t.y, t.x);
    float2 o[4] = { p + s, q + t, p - s, q - t };
    uint to = (j / size) * size * 4 + k;
    [unroll] for (uint w = 0; w < 4; w++) { if (fromA) B[to + w * size] = o[w]; else A[to + w * size] = o[w]; }
}
#define TRANSFORM GroupMemoryBarrierWithGroupSync(); Stage(j, 1, true); GroupMemoryBarrierWithGroupSync(); Stage(j, 4, false); \
    GroupMemoryBarrierWithGroupSync(); Stage(j, 16, true); GroupMemoryBarrierWithGroupSync(); Stage(j, 64, false); GroupMemoryBarrierWithGroupSync();
float WaveNumber(uint i) { return (i < LN / 2 ? (float)i : (float)i - LN) * 6.28318530718 / (LN * Ship.w); }
#endif

#if defined(K_LROWS)
#if defined(BACK)
StructuredBuffer<float2> Lines : register(t0);
RWStructuredBuffer<float> Heights : register(u0);
#else
RWStructuredBuffer<float2> Lines : register(u0);
#endif
[numthreads(64, 1, 1)]
void __compute_shader(uint3 group : SV_GroupID, uint j : SV_GroupIndex)
{
    uint r;
#if defined(BACK)
    // The heights are real, so each wave's other half is its mirror: only the first 128 columns are worked out
    [unroll] for (r = 0; r < 4; r++)
    {
        int x = j + r * 64; float2 its = Lines[LAt(int2(x < LN / 2 ? x : (LN - x) & (LN / 2 - 1), group.x))];
        A[x] = x < LN / 2 ? its : x == LN / 2 ? 0 : float2(its.x, -its.y);
    }
#else
    [unroll] for (r = 0; r < 4; r++) A[j + r * 64] = Lines[LAt(int2(j + r * 64, group.x))];
#endif
    TRANSFORM
#if defined(BACK)
    [unroll] for (r = 0; r < 4; r++) Heights[LAt(int2(j + r * 64, group.x))] = A[j + r * 64].x / (LN * LN);
#else
    [unroll] for (r = 0; r < 2; r++) Lines[LAt(int2(j + r * 64, group.x))] = A[j + r * 64];       // conjugated still: what goes in is real
#endif
}
#endif

#if defined(K_LCOLUMNS)
RWStructuredBuffer<float2> Lines : register(u0);
RWStructuredBuffer<float4> Waves : register(u1);    // each wave's height and its flow (complex)
[numthreads(64, 1, 1)]
void __compute_shader(uint3 group : SV_GroupID, uint j : SV_GroupIndex)
{
    uint r;
    [unroll] for (r = 0; r < 4; r++) A[j + r * 64] = Lines[LAt(int2(group.x, j + r * 64))];
    TRANSFORM
    [unroll] for (r = 0; r < 4; r++)
    {
        uint i = j + r * 64; int at = LAt(int2(group.x, i));
        float2 k = float2(WaveNumber(group.x), WaveNumber(i)); float K = length(k), W = sqrt(LG * K), s, c; sincos(W * Dt, s, c);
        float4 w = Waves[at]; w.xy += Dt * float2(A[i].x, -A[i].y);
        float up = sqrt(K / LG) * s, down = K > 0 ? sqrt(LG / K) * s : 0;
        // Fades in 4 s, or before a fast ship is through the grid; the shortest first
        float2 turn; sincos(dot(k, GridMove.xy), turn.y, turn.x); turn *= exp(-Dt * (max(0.25, Ship.x / 60) + K * K / 36));
        if (i == LN / 2) turn = 0;
        w = float4(Times(w.xy * c + w.zw * up, turn), Times(w.zw * c - w.xy * down, turn));
        Waves[at] = w; A[i] = w.xy;
    }
    TRANSFORM
    [unroll] for (r = 0; r < 4; r++) Lines[LAt(int2(group.x, j + r * 64))] = A[j + r * 64];
}
#endif

#if defined(K_LPATCH) || defined(K_LTHROW)
StructuredBuffer<float> Heights : register(t0);
float HeightAt(float2 g)        // cells; smooth between them (cubic B-spline)
{
    g -= 0.5; int2 c = (int2)floor(g); float2 f = g - c, e = 1 - f; float h = 0;
    float2 w[4] = { e * e * e / 6, (4 - 6 * f * f + 3 * f * f * f) / 6, (4 - 6 * e * e + 3 * e * e * e) / 6, f * f * f / 6 };
    [unroll] for (int j = 0; j < 4; j++) [unroll] for (int i = 0; i < 4; i++) h += w[i].x * w[j].y * Heights[LAt((c + int2(i - 1, j - 1)) & (LN - 1))];
    return h;
}
#endif

#if defined(K_LPATCH)
RWTexture2D<float4> Out : register(u0);             // as K_PATCH leaves it: height over the calm sea (m), known
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if (any((int2)id.xy >= N.xz * 2)) return;
    // Under the hull and right beside it the sea is as high as a little way off: the waves run on under her as if she were not there, and showed at her stern
    float2 b = (id.xy + 0.5) * Dx * 0.5; float3 p = float3(b.x, RestY * Dx - 0.1, b.y); float away = HullSdf(p); const float off = 0.8, e = 0.25;
    [branch] if (away < off)
    {
        float2 g = float2(HullSdf(p + float3(e, 0, 0)) - HullSdf(p - float3(e, 0, 0)), HullSdf(p + float3(0, 0, e)) - HullSdf(p - float3(0, 0, e)));
        b += g / max(length(g), 1e-3) * (off - max(away, -4));
    }
    Out[id.xy] = float4(HeightAt(GridOf(b)), 1, 0, 0);
}
#endif

#if defined(K_LTHROW)
StructuredBuffer<float4> Push : register(t1);
RWStructuredBuffer<Diffuse> Parts : register(u0);
RWStructuredBuffer<int> WCounter : register(u1);
static const float BowRate = 105, SternRate = 75;   // drops for each cubic metre of water pushed away at 10 m/s, and torn behind her (1.5 m of draft, cells of 0.5 m)
static const float LifeOfFoam = 4.0;                // s, on average
static const float Jets = 0.4;                     // how much of what a wall throws shoots up along it
// How much of a wide wall the hull is here, seen from ahead: 1 in the middle of a blunt bow, less at its corners, 0 at a point
float Wall(int2 c, float2 s)
{
    float w = 0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        float4 p = Push[LAt((int2)round(c + s * ((i & 1 ? 1 : -1) * (i & 2 ? 1.5 : 0.75) / Ship.w)) & (LN - 1))];
        w += 0.25 * smoothstep(0.5, 0.9, p.x > 0 ? p.w / max(Ship.x, 0.1) : 0);
    }
    return smoothstep(0.3, 0.9, w);
}
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy; float4 p = Push[LAt(c)];
    if (p.x == 0 || Ship.x < 0.5) return;
    float2 d = GridMove.zw, s = float2(-d.y, d.x), off = (c + 0.5 - ShipAt.xy) * Ship.w; bool bow = p.x > 0;
    uint seed = Hash((uint)LAt(c) ^ (uint)Frame * 2654435761u); float across = dot(off, s);
    // It comes in lumps, side by side along the bow and one after another
    float lump = LNoise(float2(across / (Size() * (bow ? 1.6 : 1.1)) + (bow ? 0 : 31), Ground.w * (bow ? 2.2 : 0.7))), often = LNoise(float2(Ground.w * 0.9, bow ? 7.5 : 21.5));
    // Where the hull itself goes sideways, as in a turn: the water slides off to the other side, and is torn along the side that pushes
    float2 b0 = BoxOf(c + 0.5), here = WayInWorld(HullVelAt(float3(b0.x, RestY * Dx, b0.y)).xz); float slip = dot(here, s) / Ship.x, lat = dot(p.yz, s);
    float upright = bow ? smoothstep(0.45, 0.75, p.x / max(p.w, 0.1) / Ship.y) : 0;      // a wall that stands upright throws more, and higher, than one that leans
    // Foam covers an area, however deep she goes, and with larger cells each drop stands for more of it
    float each = 1.5 / max(Ship.y, 1.5) * 0.25 / (Dx * Dx) * (bow ? 1 + 6 * max(slip * lat, 0) : 1);
    float many = each * abs(p.x) * Ship.w * Ship.w * ShipAt.w * (Ship.x / 10) * (bow ? BowRate * (1 + 0.6 * upright) : SternRate) * ShipAt.z * Dt * (bow ? 0.35 + 1.6 * lump * lump + 0.5 * often : 0.3 + 1.2 * lump * lump + 0.3 * often);
    int n = min((int)floor(many + Rand(seed)), 24); if (n == 0) return;
    float hit = bow ? min(p.w, Ship.x) : Ship.x, wall = bow ? Wall(c, s) : 0;
    // The surge: for its first half water shoots up, each one another height
    float surge = SurgeAt(across), come = frac(surge), high = 0.75 + 0.45 * LNoise(float2(floor(surge) * 0.37 + 3, across / (2.4 * Size()))), jet = smoothstep(0, 0.12, come) * smoothstep(0.62, 0.4, come);
    // How fast it shoots up: as high as her speed takes it, but no higher than her draft gives water for
    float throws = sqrt(2 * LG * min(0.75 * Ship.x * Ship.x / (2 * LG), 1.7 * Ship.y)) * (1 + 0.2 * upright) * sqrt(saturate(hit / Ship.x));
    float outward = 0.18 * Narrow() * Narrow();
    [loop] for (int i = 0; i < n; i++)
    {
        uint q = seed + 97u * (uint)(i + 1); float e0 = Rand(q), e1 = Rand(q + 1), e2 = Rand(q + 2), e3 = Rand(q + 3), e4 = Rand(q + 4), e5 = Rand(q + 5);
        float2 at = (c + float2(e3, e4)) * Ship.w, v; float up = 0, kind = KIND_FOAM, life = LifeOfFoam * Size() * (bow ? 0.35 + 2.0 * e5 * e5 : 0.2 + 1.0 * e5 * e5);
        if (bow)
        {
            float side = Rand(q + 6) < 0.5 + 0.5 * clamp(1.4 * lat + 0.9 * across / Ground.z - 3 * slip * wall, -1, 1) ? 1 : -1, narrow = 1 - 0.8 * saturate(4 * slip * side);       // in a turn hardly any goes to the inner side, and not far
            float how = Rand(q + 7), shoots = Jets * wall * jet;
            [branch] if (how < shoots)
            {
                // The jet up along the wall: it leans off it, the more the later, and falls down ahead in one lump
                v = Ship.x * d + hit * ((0.08 + 0.45 * come + 0.12 * e1) * (1 - 0.6 * upright) * p.yz + 0.10 * (2 * e0 - 1) * s) + throws * (outward * across / Ground.z - 0.6 * slip) * s; up = throws * high * (0.4 + 0.5 * sqrt(e2)); at += p.yz * (0.3 + 0.4 * e5);
            }
            else if (how < shoots + lerp(0.25, 0.05, wall))
            {
                // Spray, up along the hull and off it
                v = 0.95 * Ship.x * wall * d + hit * ((0.05 + 0.35 * e1) * p.yz + 0.35 * e0 * side * s); up = throws * lerp(0.3, 0.9, e2); at += p.yz * 0.4;
            }
            else
            {
                // Before a wide wall the water goes with her for a while, white up to a round edge of lobes, and slides out to her sides
                float reach = 5.2 * Size() / max(Narrow(), 1) * min(Ship.x / 10, 1.2) * (1 - 0.5 * upright) * wall * (1 - 0.25 * cos(6.28318530718 * come)), out_ = across + side * narrow * reach * 1.15 * e0 * e0;
                reach *= clamp(1 - 2.2 * slip * clamp(out_ / Ground.z, -1, 1), 0.3, 1.4);
                float edge = reach * sqrt(saturate(1 - out_ * out_ / ((Ground.z + 1.2 * reach) * (Ground.z + 1.2 * reach)))) * (0.72 + 0.5 * LNoise(float2(out_ / (1.8 * Size()) + 11, Ground.w * 0.9)));
                at += d * edge * pow(e5, 0.4) + s * (out_ - across);
                v = hit * (e1 * (lerp(0.4, 1.3, wall) * dot(p.yz, d) * d + 1.6 * lat * s) + 0.62 * sqrt(e0) * side * (1 - 0.6 * abs(lat)) * s) * float2(narrow, narrow); up = hit * 0.3 * max(e2 - 0.45, 0);
            }
        }
        else
        {
            v = Ship.x * (0.25 * e1 * d + (0.09 * (2 * e0 - 1) - 0.05 * across / Ground.z) * s);
            if (e2 < 0.4) kind = KIND_BUBBLE;       // churned under: they show green through the water
        }
        float2 b = BoxOf(at / Ship.w), vb = WayInBox(v);
        int slot; InterlockedAdd(WCounter[0], 1, slot);
        Diffuse o;
        float deep = kind == KIND_BUBBLE ? 0.3 + 1.2 * e4 : 0;
        o.PosLife = float4(b.x / Dx, RestY - deep / Dx + 0.5 * max(HeightAt(at / Ship.w), 0) / Dx, b.y / Dx, life);
        o.VelKind = float4(vb.x, up, vb.y, up > 0 ? KIND_SPRAY : kind);
        Parts[slot & (NumDiffuse - 1)] = o;
    }
}
#endif

#if defined(K_LDROPS)
StructuredBuffer<float> Heights : register(t0);
RWStructuredBuffer<Diffuse> Parts : register(u0);
StructuredBuffer<int> Bow : register(t2);
StructuredBuffer<int> Before : register(t1);        // Churn of the last step
RWStructuredBuffer<int> Churn : register(u1);
static const float Slides = 12;                     // m/s for a slope of 1: how fast foam slides off the wave before the bow
static const float Hops = 1.3;                        // 1/s: how often a drop of fresh foam is thrown up again, where the water breaks
[numthreads(256, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumDiffuse) return;
    Diffuse d = Parts[id.x];
    if (d.PosLife.w <= 0) return;
    float3 x = Turn(d.PosLife.xyz, BoxMove.x, BoxMove.y) + float3(BoxMove.z, 0, BoxMove.w), v = Turn(d.VelKind.xyz, BoxMove.x, BoxMove.y);
    float life = d.PosLife.w - Dt; float2 drift = 0; uint seed = id.x * 31u + (uint)Frame * 2654435761u;
    // The sea there: the drops fall on the waves, not into them
    float2 g0 = GridOf(x.xz * Dx) - 0.5; int2 c = (int2)floor(g0); float2 f = g0 - c;
    float many = Before[LAt((int2)round(g0) & (LN - 1))] / 256.0;       // drops of foam around it
    #define H(i, j) Heights[LAt((c + int2(i, j)) & (LN - 1))]
    float h = lerp(lerp(H(0, 0), H(1, 0), f.x), lerp(H(0, 1), H(1, 1), f.x), f.y), sea = RestY + h / Dx;
    if (d.VelKind.w == KIND_SPRAY)
    {
        v.y -= LG * Dt;
        [branch] if (x.y <= sea && v.y < 0)
        {
            // It comes down, and throws up less and less of the water there
            // (Those that fall side by side go on together: fingers and lumps, no dust)
            float2 w = WayInWorld(x.xz * Dx) + Ground.xy; float lump = LNoise(w / 0.8 + 5);
            float fell = -v.y; x.y = sea; v.y = many < 2 ? 0 : fell * lerp(0.15, 0.6, 0.7 * lump + 0.3 * Rand(seed));
            v.xz += fell * (0.5 * (float2(LNoise(w / 1.1 + 19), LNoise(w / 1.1 + 43)) - 0.5) + 0.12 * (float2(Rand(seed + 1), Rand(seed + 2)) * 2 - 1));
            [flatten] if (v.y < 0.7) { d.VelKind.w = KIND_FOAM; v.y = 0; }
            [flatten] if (many < 2) life = min(life, 0.35);     // alone on the open sea: gone in a moment
        }
    }
    else
    {
        // The sea holds it, and gathers it into streaks where its eddies meet. The wave that breaks before her bow goes with her and takes its foam along, up to
        // its front and off to her sides: that makes the front a round white edge
        float2 across = float2(-GridMove.w, GridMove.z); float front = GoesWithHer((g0 + 0.5 - ShipAt.xy) * Ship.w, float2(-4, -0.5)) * smoothstep(0.06, 0.26, h) * WALL(Bow);
        float2 slope = float2(lerp(H(1, 0) - H(0, 0), H(1, 1) - H(0, 1), f.y), lerp(H(0, 1) - H(0, 0), H(1, 1) - H(1, 0), f.x)) / Ship.w;
        float swings = dot(WayInWorld(HullVelAt(float3(x.x * Dx, RestY * Dx, x.z * Dx)).xz), across), goes = 0.98 * saturate(1.9 - 0.9 * Narrow());     // a bow that swings into a turn slides through under it
        v.xz = lerp(WayInBox(front * (goes * Ship.x * GridMove.zw - Slides * slope - 0.8 * swings * across)), v.xz, exp(-Dt / (0.8 * Size())));
        float2 w = WayInWorld(x.xz * Dx) + Ground.xy, g = 0; const float e = 0.3;
        [unroll] for (int i = 0; i < 2; i++)
        {
            float2 t = i ? float2(0.6 * w.x - 0.8 * w.y, 0.8 * w.x + 0.6 * w.y) / 2.1 : w / 3.7; t += float2(0.13, 0.29) * Ground.w * (i ? -1 : 1);
            g += float2(LNoise(t + float2(e, 0)) - LNoise(t - float2(e, 0)), LNoise(t + float2(0, e)) - LNoise(t - float2(0, e))) / (2 * e);
        }
        drift = WayInBox((0.45 * g + float2(-g.y, g.x)) * 0.5 * ShipAt.w);
        [branch] if (d.VelKind.w == KIND_FOAM)
        {
            InterlockedAdd(Churn[LAt((int2)round(g0) & (LN - 1))], (int)(256 * saturate(life)));
            // Fresh foam hops in patches, most on the crests
            float patch = smoothstep(0.5, 0.85, LNoise(w / 1.9 + float2(0.7, -0.4) * Ground.w));
            float steep = length(slope);
            float breaks = patch * (0.2 + saturate(3 * h) + saturate(3 * steep - 0.3)) * saturate(life - 1.2) * saturate(Ship.x / 5 - 0.3) * saturate(many / 6 - 0.4);
            [branch] if (Rand(seed + 3) < Hops * breaks * Dt)
            {
                float2 any = float2(Rand(seed + 4), Rand(seed + 5)) * 2 - 1;
                d.VelKind.w = KIND_SPRAY; x.y = sea; v = float3(v.x + 0.6 * any.x, (0.7 + 1.5 * patch + 0.6 * Rand(seed + 6)) * sqrt(saturate(Ship.x / 10)), v.z + 0.6 * any.y);
            }
        }
    }
    x += v * Dt / Dx; x.xz += drift * Dt / Dx;
    if (any(x.xz < 0) || any(x.xz >= N.xz) || HullSdf(float3(x.x, min(x.y, RestY) - 0.2 / Dx, x.z) * Dx) < 0) life = 0;
    d.PosLife = float4(x, life); d.VelKind.xyz = v;
    Parts[id.x] = d;
}
#endif
