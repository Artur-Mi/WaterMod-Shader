// P7, the look: draws the interaction volume's water as it could look in the game.
// docs/milestones/interaction-volumes-prototype.md, P7.
//
//   K_SPLAT      water particles near the surface -> weight and mean position on a grid twice as fine as the simulation's
//   K_FIELD      distance to the surface from them (Zhu and Bridson 2005); cells deep in the water without any: inside
//   K_SMOOTH     3 x 3 x 3 binomial filter of the field
//   K_FOAMSPLAT  foam and bubble particles -> the foam map's texels (world axes, 0.125 m)
//   K_FOAM       the foam map: inside the box what the particles say, behind it what was left there, fading
//   K_MARCH      a picture: sky, hull, water surface (field inside the box, sea waves everywhere), foam, depth
//   K_SPRAY      spray particles as many small drops with motion blur, and mist, added up per pixel behind the depth
//   K_COMPOSE    spray over the picture, tone mapping
//
// The game's way of drawing (M8 step 2, --draw game): the same picture from what the plugin can afford.
//   K_TOP        per column of cells: how high the water reaches without a gap; columns under the hull are left out
//   K_PSPLAT     water particles near that height -> the highest ball over each 0.25 m texel
//   K_PATCH      heights from them; K_PSMOOTH smooths, and fills in under the hull; K_PSLOPE: height over the sea, slopes
//   K_SPRAYLIST  the living spray, and water that left the surface, packed into a list
//   SPRAYQUADS   vertex and pixel shader: one lit, textured quad for each
//   GAME         in K_FOAMSPLAT (0.25 m texels) and K_MARCH (the height patch on a 0.5 m mesh instead of the field)
//
// World axes: x, z along the sea, y up from the calm level, metres. The box is turned by BoxYaw, its corner at BoxCorner.

cbuffer LookCb : register(b0)
{
    int3 FN; int Pool;              // fine cells; particles in the pool
    float FH; float Dx; float Rest; float BandY;   // fine cell (m), simulation cell (m), calm level in the box (m), narrow band's bottom (cells)
    int3 N; int NumDiffuse;
    float2 BoxCorner; float BoxCos; float BoxSin;
    float2 BoxSize; float Time; float FrameDt;
    float3 Eye; float TanHalf;
    float3 Right; int W;
    float3 Up; int H;
    float3 Fwd; int RowStart;
    float2 FoamCorner; float FoamTexel; int FoamN;
    int2 FoamShift; float FoamFade; float FoamGain;
    float3 Sun; float SeaScale;
    float R0; float Isolated; float CalmLow; float CalmHigh;
    float4 HullHeave;               // the hull on the swell: height, slope along world x and z; w: the water's highest point
    float3 HullVelBox; float SprayGain;
    float2 HullWorld; float MistGain; float EdgeFade;
    float Thin; float Full; float SprayDiv; float Fresh;   // cells; particles; the spray is drawn at 1 / SprayDiv of the picture's size
    float SteepFoam; float MistFrom; float MistFull; float DropGain;   // -; m/s; m/s; -
    float PatchBias; float BallR; float MeshStep; float QuadGain;   // m; m; m; -
};

#define MAX_PRIMS 16
cbuffer Hull : register(b1)
{
    float3 HullPos; float HullYaw;
    float3 HullVel; float HullYawRate;
    int NumPrims; int3 HullPad;
    float4 PrimA[MAX_PRIMS];
    float4 PrimB[MAX_PRIMS];
    float4 BoxMove;
};

#define WSCALE 16384.0
#define XSCALE 4096.0

uint Hash(uint x) { x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16; return x; }
float Rnd(uint s) { return (Hash(s) & 0xffffff) / 16777216.0; }
float2 ToBox(float2 w) { float2 d = w - BoxCorner; return float2(BoxCos * d.x + BoxSin * d.y, -BoxSin * d.x + BoxCos * d.y); }
float2 DirToBox(float2 d) { return float2(BoxCos * d.x + BoxSin * d.y, -BoxSin * d.x + BoxCos * d.y); }
float2 DirToWorld(float2 b) { return float2(BoxCos * b.x - BoxSin * b.y, BoxSin * b.x + BoxCos * b.y); }
float2 ToWorld(float2 b) { return BoxCorner + DirToWorld(b); }
int FIndex(int3 c) { return c.x + FN.x * (c.y + FN.y * c.z); }
int CIndex(int3 c) { return c.x + N.x * (c.y + N.y * c.z); }

// ---- the sea around it: a few long waves (they move the surface), and ripples (they turn the normal)
static const float4 Waves[7] =      // direction x, z; length (m); height (m)
{
    float4(0.92, 0.39, 46, 0.150), float4(0.55, 0.84, 31, 0.090), float4(0.99, -0.12, 19, 0.055), float4(0.31, 0.95, 13.1, 0.034),
    float4(0.80, -0.60, 8.7, 0.022), float4(0.71, 0.70, 5.9, 0.015), float4(-0.25, 0.97, 4.1, 0.010),
};
float Swell(float2 p)
{
    float h = 0;
    [unroll] for (int i = 0; i < 7; i++)
    {
        float k = 6.2831853 / Waves[i].z;
        h += Waves[i].w * sin(k * dot(Waves[i].xy, p) - sqrt(9.81 * k) * Time + i * 1.7);
    }
    return h * SeaScale;
}
float2 SwellSlope(float2 p)
{
    float2 g = 0;
    [unroll] for (int i = 0; i < 7; i++)
    {
        float k = 6.2831853 / Waves[i].z;
        g += Waves[i].w * k * Waves[i].xy * cos(k * dot(Waves[i].xy, p) - sqrt(9.81 * k) * Time + i * 1.7);
    }
    return g * SeaScale;
}
float H21(int2 c) { return Rnd(asuint(c.x) * 73856093u ^ asuint(c.y) * 19349663u); }
// Value noise with its gradient (x: value -1..1, yz: gradient)
float3 NoiseG(float2 p)
{
    int2 c = (int2)floor(p); float2 f = p - c;
    float2 u = f * f * f * (f * (f * 6 - 15) + 10), du = 30 * f * f * (f * (f - 2) + 1);
    float a = H21(c), b = H21(c + int2(1, 0)), d = H21(c + int2(0, 1)), e = H21(c + int2(1, 1));
    float k1 = b - a, k2 = d - a, k3 = a - b - d + e;
    return float3(2 * (a + k1 * u.x + k2 * u.y + k3 * u.x * u.y) - 1, 2 * du * float2(k1 + k3 * u.y, k2 + k3 * u.x));
}
// Slope of the ripples; those smaller than a pixel are left out and returned as roughness instead
float2 Ripples(float2 p, float footprint, out float lost)
{
    float2 g = 0; lost = 0;
    float len = 2.6, amp = 0.030; float2x2 r = float2x2(0.80, 0.60, -0.60, 0.80); float2x2 turn = float2x2(1, 0, 0, 1);
    [unroll] for (int i = 0; i < 6; i++)
    {
        float2 drift = float2(0.9, 0.35) * sqrt(len) * Time * 0.8;
        float keep = saturate(1.5 - 2.5 * footprint / len);
        float3 n = NoiseG(mul(turn, p - (i & 1 ? drift : -drift * float2(0.3, -0.8))) / len + i * 17.3);
        float2 s = mul(n.yz, turn) * amp / len;
        g += s * keep; lost += (1 - keep) * amp * amp / (len * len);
        turn = mul(r, turn); len *= 0.53; amp *= 0.56;
    }
    return g;
}
// Cells of foam: 0 at the walls between bubbles' cells, up to 1 in their middle
float Cells(float2 p)
{
    int2 c = (int2)floor(p); float2 f = p - c; float d1 = 9, d2 = 9;
    [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++)
    {
        int2 o = int2(x, y); float2 q = o + float2(H21(c + o), H21(c + o + 911)) - f; float d = dot(q, q);
        if (d < d1) { d2 = d1; d1 = d; } else if (d < d2) d2 = d;
    }
    return saturate(sqrt(d2) - sqrt(d1));
}

float SdBox(float3 p, float3 h) { float3 q = abs(p) - h; return length(max(q, 0)) + min(max(q.x, max(q.y, q.z)), 0); }
// The hull's own coordinates of a world point: on the swell it heaves and tilts as one piece
float3 HullLocal(float3 w)
{
    float2 b = ToBox(w.xz); float y = w.y - HullHeave.x - dot(HullHeave.yz, w.xz - HullWorld);
    float3 d = float3(b.x, y + Rest, b.y) - HullPos; float cs = cos(HullYaw), sn = sin(HullYaw);
    return float3(cs * d.x + sn * d.z, d.y, -sn * d.x + cs * d.z);
}
float HullSdf(float3 w)
{
    float3 l = HullLocal(w); float s = 1e9;
    for (int i = 0; i < NumPrims; i++)
    {
        float3 q = l - PrimA[i].xyz, h = PrimB[i].xyz; float sd = SdBox(q, h);
        if (PrimA[i].w > 1.5) sd = max(sd, (q.x * h.z + abs(q.z) * 2 * h.x - h.z * h.x) / length(float2(h.z, 2 * h.x)));
        else if (PrimA[i].w > 0.5) sd = max(sd, dot(q, normalize(float3(h.y, -h.x, 0))));
        s = min(s, sd);
    }
    return s;
}

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_SPLAT)
struct PStore { uint4 A; uint4 B; uint4 C; };     // HullFluidCS.hlsl, PFMT 48
StructuredBuffer<PStore> Particles : register(t0);
StructuredBuffer<int> Flag : register(t1);
RWStructuredBuffer<int> Sum : register(u0);       // 4 per fine cell: weight, weight x offset from the cell's centre
bool Wet(int3 c) { return c.y < 0 || (all(c >= 0) && all(c < N) && Flag[CIndex(c)] > 0) || any(c.xz < 0) || any(c.xz >= N.xz); }

[numthreads(256, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= Pool) return;
    float4 p = asfloat(Particles[id.x].A);
    if (p.w == 0) return;
    int3 c = clamp((int3)floor(p.xyz), 0, N - 1);
    // Two cells from any air it cannot touch the surface
    if (Wet(c + int3(0, 2, 0)) && Wet(c + int3(0, 1, 0)) && Wet(c + int3(2, 0, 0)) && Wet(c - int3(2, 0, 0)) && Wet(c + int3(0, 0, 2)) && Wet(c - int3(0, 0, 2)) &&
        Wet(c + int3(1, 0, 0)) && Wet(c - int3(1, 0, 0)) && Wet(c + int3(0, 0, 1)) && Wet(c - int3(0, 0, 1)) && Wet(c - int3(0, 1, 0)) && Wet(c - int3(0, 2, 0))) return;
    float3 x = p.xyz * Dx / FH;                    // in fine cells
    int3 b = (int3)floor(x);
    const float radius = 2.3;                      // fine cells: a bit over one simulation cell
    for (int k = -2; k <= 2; k++) for (int j = -2; j <= 2; j++) for (int i = -2; i <= 2; i++)
    {
        int3 f = b + int3(i, j, k);
        if (any(f < 0) || any(f >= FN)) continue;
        float3 d = x - (f + 0.5); float s = 1 - dot(d, d) / (radius * radius);
        if (s <= 0) continue;
        float w = s * s * s; int at = 4 * FIndex(f);
        InterlockedAdd(Sum[at], (int)(w * WSCALE));
        InterlockedAdd(Sum[at + 1], (int)(w * d.x * XSCALE));
        InterlockedAdd(Sum[at + 2], (int)(w * d.y * XSCALE));
        InterlockedAdd(Sum[at + 3], (int)(w * d.z * XSCALE));
    }
}
#endif

#if defined(K_FIELD)
StructuredBuffer<int> Sum : register(t0);
StructuredBuffer<int> Flag : register(t1);
RWTexture3D<float> Field : register(u0);          // distance to the surface (m), negative in the water

[numthreads(4, 4, 4)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int3 f = id;
    if (any(f >= FN)) return;
    int at = 4 * FIndex(f); float w = Sum[at] / WSCALE; const float far = 2 * FH;
    int3 c = clamp((int3)((f + 0.5) * FH / Dx), 0, N - 1);
    bool wet = Flag[CIndex(c)] > 0, deep = wet && c.y + 1 < N.y && Flag[CIndex(c + int3(0, 1, 0))] > 0;
    float d;
    // A lone particle is a drop: the spray draws it, not the surface
    if (w < Isolated) d = deep ? -far : far;
    else
    {
        float3 m = float3(Sum[at + 1], Sum[at + 2], Sum[at + 3]) / XSCALE / w * FH;
        d = length(m) - R0;
        if (deep) d = min(d, -0.35 * FH);         // no holes where the particles only lie unevenly
        d += 0.6 * FH * saturate(1 - (w - Isolated) / Isolated);
    }
    Field[f] = clamp(d, -far, far);
}
#endif

#if defined(K_SMOOTH)
Texture3D<float> In : register(t0);
RWTexture3D<float> Out : register(u0);
[numthreads(4, 4, 4)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int3 f = id;
    if (any(f >= FN)) return;
    float s = 0, w = 0;
    [unroll] for (int k = -1; k <= 1; k++) [unroll] for (int j = -1; j <= 1; j++) [unroll] for (int i = -1; i <= 1; i++)
    {
        float a = (i == 0 ? 2 : 1) * (j == 0 ? 2 : 1) * (k == 0 ? 2 : 1);
        s += a * In[clamp(f + int3(i, j, k), 0, FN - 1)]; w += a;
    }
    Out[f] = s / w;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
struct Diff { float4 PosLife; float4 VelKind; };

// ---- the game's way: height patch
#define PN (N.xz * 2)
#define TOPSCALE 4096.0
int TIndex(int2 c) { return c.x + N.x * c.y; }

#if defined(K_TOP)
StructuredBuffer<int> Flag : register(t0);
StructuredBuffer<float> Open : register(t1);
RWStructuredBuffer<int> Top : register(u0);       // cells; under the hull: -1 - cells
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy;
    if (any(c >= N.xz)) return;
    int y = (int)BandY;
    [loop] while (y < N.y && Flag[CIndex(int3(c.x, y, c.y))] > 0) y++;
    int lid = (N.x + 1) * N.y * N.z + c.x + N.x * (y + (N.y + 1) * c.y);     // the face over the top cell
    Top[TIndex(c)] = Open[lid] < 0.5 ? -1 - y : y;
}
#endif

#if defined(K_PSPLAT)
struct PStore { uint4 A; uint4 B; uint4 C; };
StructuredBuffer<PStore> Particles : register(t0);
StructuredBuffer<int> Top : register(t1);
RWStructuredBuffer<int> High : register(u0);
[numthreads(256, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= Pool) return;
    float4 p = asfloat(Particles[id.x].A);
    if (p.w == 0) return;
    int2 cc = clamp((int2)floor(p.xz), 0, N.xz - 1); int top = Top[TIndex(cc)];
    if (top < 0) return;
    // An empty cell under the surface ends a column too early and would leave a dent: go by the columns around it, one cell more at most
    int near = top, higher = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        int o = Top[TIndex(clamp(cc + int2(k == 0 ? 1 : k == 1 ? -1 : 0, k == 2 ? 1 : k == 3 ? -1 : 0), 0, N.xz - 1))];
        if (o > top) higher++;
    }
    if (higher >= 2) near++;
    if (p.y > near || p.y < top - 1.6) return;
    float2 t = p.xz * 2; int2 b = (int2)floor(t); float r = BallR / Dx * 2;
    for (int j = -2; j <= 2; j++) for (int i = -2; i <= 2; i++)
    {
        int2 c = b + int2(i, j);
        if (any(c < 0) || any(c >= PN)) continue;
        float2 d = c + 0.5 - t; float q = r * r - dot(d, d);
        if (q <= 0) continue;
        int at = 2 * (c.x + PN.x * c.y);
        InterlockedMax(High[at], (int)((p.y + 0.5 * sqrt(q)) * TOPSCALE));
        InterlockedAdd(High[at + 1], (int)(q / (r * r) * 256));        // how much water there is behind that height
    }
}
#endif

#if defined(K_PATCH)
StructuredBuffer<int> High : register(t0);
StructuredBuffer<int> Top : register(t1);
RWTexture2D<float4> Out : register(u0);           // height over the calm level (m), known (0 or 1)
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy;
    if (any(c >= PN)) return;
    int top = Top[TIndex(c / 2)], high = High[2 * (c.x + PN.x * c.y)];
    // A few particles at a breaking edge are not a wall of water: the less there is, the lower
    float y = high > 0 ? high / TOPSCALE - Thin * (1 - saturate(High[2 * (c.x + PN.x * c.y) + 1] / 256.0 / Full)) : top - 1;
    Out[c] = top < 0 ? 0 : float4(y * Dx - Rest - PatchBias, 1, 0, 0);
}
#endif

#if defined(K_PSMOOTH)
Texture2D<float4> In : register(t0);
RWTexture2D<float4> Out : register(u0);
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy;
    if (any(c >= PN)) return;
    float s = 0, w = 0;
    [unroll] for (int j = -1; j <= 1; j++) [unroll] for (int i = -1; i <= 1; i++)
    {
        float2 q = In[clamp(c + int2(i, j), 0, PN - 1)].xy; float a = (i == 0 ? 2 : 1) * (j == 0 ? 2 : 1) * q.y;
        s += a * q.x; w += a;
    }
    float2 own = In[c].xy;
#if defined(FILL)
    if (own.y > 0) { Out[c] = float4(own, 0, 0); return; }
#endif
    Out[c] = w > 0 ? float4(s / w, 1, 0, 0) : 0;
}
#endif

#if defined(K_PSLOPE)
Texture2D<float4> In : register(t0);
Texture2D<float4> Before : register(t1);          // the last step's
RWTexture2D<float4> Out : register(u0);           // height over the sea (m), its slope along the box's x and z, height with the calm sea's grain
// The box goes with the ship, so its bow wave stands still in it: averaging over a moment keeps that and calms what boils
float Steady(int2 c) { c = clamp(c, 0, PN - 1); return lerp(Before[c].w, In[c].x, Fresh); }
float Over(int2 c)
{
    c = clamp(c, 0, PN - 1);
    float2 b = (c + 0.5) * Dx * 0.5; float edge = min(min(b.x, BoxSize.x - b.x), min(b.y, BoxSize.y - b.y));
    float h = Steady(c);
    return h * smoothstep(CalmLow, CalmHigh, abs(h)) * smoothstep(0.3, EdgeFade, edge);
}
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy;
    if (any(c >= PN)) return;
    Out[c] = float4(Over(c), (Over(c + int2(1, 0)) - Over(c - int2(1, 0))) / Dx, (Over(c + int2(0, 1)) - Over(c - int2(0, 1))) / Dx, Steady(c));
}
#endif

#if defined(K_FOAMSPLAT)
StructuredBuffer<Diff> Diffuse : register(t0);
RWStructuredBuffer<int> FoamSum : register(u0);   // 2 per texel: foam, bubbles
[numthreads(256, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumDiffuse) return;
    Diff d = Diffuse[id.x];
    if (d.PosLife.w <= 0) return;
    // Spray counts as foam: it is thrown up where the water breaks, and the water under it is white
    bool foam = d.VelKind.w < 1.5;
    float2 w = ToWorld(d.PosLife.xz * Dx); float2 t = (w - FoamCorner) / FoamTexel; int2 b = (int2)floor(t);
    float depth = Rest - d.PosLife.y * Dx;
    float a = foam ? saturate(d.PosLife.w) : exp(-0.8 * max(0, depth));
    float r = foam ? 1.0 + 1.1 * Rnd(id.x * 7 + 3) : 2.2 + 1.5 * saturate(depth);
#if defined(GAME)
    // Texels of 0.25 m are larger than a fleck of foam: share its area between the four around it. (A fleck covers
    // about r * r * pi / 2 of the reference's 0.125 m texels.)
    b = (int2)floor(t - 0.5); float2 f = t - 0.5 - b; a *= r * r * 1.571 / 4 * 256;
    if (any(b < 0) || any(b >= FoamN - 1)) return;
    int at = 2 * (b.x + FoamN * b.y) + (foam ? 0 : 1);
    InterlockedAdd(FoamSum[at], (int)(a * (1 - f.x) * (1 - f.y)));
    InterlockedAdd(FoamSum[at + 2], (int)(a * f.x * (1 - f.y)));
    InterlockedAdd(FoamSum[at + 2 * FoamN], (int)(a * (1 - f.x) * f.y));
    InterlockedAdd(FoamSum[at + 2 * FoamN + 2], (int)(a * f.x * f.y));
    return;
#endif
    int R = (int)ceil(r);
    for (int y = -R; y <= R; y++) for (int x = -R; x <= R; x++)
    {
        int2 c = b + int2(x, y);
        if (any(c < 0) || any(c >= FoamN)) continue;
        float2 q = c + 0.5 - t; float s = 1 - dot(q, q) / (r * r);
        if (s > 0) InterlockedAdd(FoamSum[2 * (c.x + FoamN * c.y) + (foam ? 0 : 1)], (int)(a * s * 256));
    }
}
#endif

#if defined(K_FOAM)
StructuredBuffer<int> FoamSum : register(t0);
StructuredBuffer<float2> Old : register(t1);
RWStructuredBuffer<float2> New : register(u0);
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy;
    if (any(c >= FoamN)) return;
    int2 o = c + FoamShift; float2 old = 0;
    if (all(o >= 0) && all(o < FoamN)) old = Old[o.x + FoamN * o.y];
    float2 b = ToBox(FoamCorner + (c + 0.5) * FoamTexel);
    float inside = saturate(min(min(b.x, BoxSize.x - b.x), min(b.y, BoxSize.y - b.y)) / 1.5);
    float2 now = float2(FoamSum[2 * (c.x + FoamN * c.y)], FoamSum[2 * (c.x + FoamN * c.y) + 1]) / 256.0;
    now = 1 - exp(-now * float2(FoamGain, 0.10));
    // Inside, the particles carry the foam: follow them within a few frames. Behind, it stays where it was left
    // (coming up at once: a boat at 10 m/s is a metre further after 0.1 s; going slowly, so that it does not flicker)
    float2 follow = 1 - exp(-FrameDt * (now > old ? 60 : 5));
    float2 kept = old * exp(-FrameDt / float2(FoamFade, FoamFade * 0.5));
    New[c.x + FoamN * c.y] = lerp(kept, lerp(old, now, follow), inside);
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_MARCH)
#if defined(GAME)
Texture2D<float4> Patch : register(t0);
#else
Texture3D<float> Field : register(t0);
#endif
StructuredBuffer<float2> Foam : register(t1);
SamplerState Linear : register(s0);
RWStructuredBuffer<float4> Picture : register(u0);   // colour, distance

float3 Sky(float3 d)
{
    float t = saturate(d.y); float s = saturate(dot(d, Sun));
    float3 c = lerp(float3(0.62, 0.74, 0.86), float3(0.13, 0.30, 0.62), pow(t, 0.55));
    c += float3(1.0, 0.85, 0.65) * (0.25 * pow(s, 8) + 0.5 * pow(s, 64));
    if (d.y > 0.01)
    {
        float2 p = d.xz / (d.y + 0.12) * 1.4 + Time * 0.004; float n = 0, a = 0.5;
        [unroll] for (int i = 0; i < 4; i++) { n += a * NoiseG(p).x; p = p * 2.1 + 7.7; a *= 0.5; }
        c = lerp(c, float3(1.0, 0.99, 0.97) * (0.85 + 0.35 * s), 0.75 * smoothstep(0.0, 0.55, n) * smoothstep(0.02, 0.25, d.y));
    }
    return c;
}

#if defined(GAME)
float4 PatchAt(float2 w)
{
    float2 u = ToBox(w) / BoxSize;
    return any(u < 0) || any(u > 1) ? 0 : Patch.SampleLevel(Linear, u, 0);
}
// The sea's mesh: points MeshStep apart in the world, two triangles between four of them
float Mesh(float2 w)
{
    float2 b = ToBox(w);
    if (any(b < -1) || any(b > BoxSize + 1)) return 0;
    float2 g = w / MeshStep, c = floor(g), f = g - c;
    float h10 = PatchAt((c + float2(1, 0)) * MeshStep).x, h01 = PatchAt((c + float2(0, 1)) * MeshStep).x;
    if (f.x + f.y < 1) { float h = PatchAt(c * MeshStep).x; return h + (h10 - h) * f.x + (h01 - h) * f.y; }
    float k = PatchAt((c + 1) * MeshStep).x; return k + (h01 - k) * (1 - f.x) + (h10 - k) * (1 - f.y);
}
float Water(float3 w, out float inBox) { inBox = 1; return w.y - Swell(w.xz) - Mesh(w.xz); }
#else
// Distance to the water's surface at a world point: positive in the air
float Water(float3 w, out float inBox)
{
    float y = w.y - Swell(w.xz); float2 b = ToBox(w.xz);
    float edge = min(min(b.x, BoxSize.x - b.x), min(b.y, BoxSize.y - b.y));
    inBox = smoothstep(0.3, EdgeFade, edge);
    if (inBox <= 0) return y;
    float3 u = float3(b.x, y + Rest, b.y) / (FN * FH);
    if (u.y >= 1) return y;
    const float far = 2 * FH; float calm = clamp(y, -far, far);
    float sim = u.y <= 0 ? -far : Field.SampleLevel(Linear, u, 0);
    float e = sim - calm;
    e *= smoothstep(CalmLow, CalmHigh, abs(e));            // the particles' grain on calm water is no wave
    float d = calm + e * inBox;
    return abs(y) > far && abs(e) < 1e-3 ? y : d;
}
#endif
float Water(float3 w) { float x; return Water(w, x); }

float HullTrace(float3 o, float3 d, float tmax, int steps)
{
    float t = 0.02;
    for (int i = 0; i < steps && t < tmax; i++) { float s = HullSdf(o + d * t); if (s < 0.004 + 0.0004 * t) return t; t += s; }
    return 1e9;
}
float SunOn(float3 p)
{
    float t = 0.15, lit = 1;
    for (int i = 0; i < 24 && t < 40; i++) { float s = HullSdf(p + Sun * t); lit = min(lit, 0.5 + 0.5 * s / (0.05 * t)); if (lit <= 0) break; t += clamp(s, 0.1, 4); }
    return smoothstep(0, 1, saturate(lit));
}
float3 HullNormal(float3 p)
{
    const float2 e = float2(0.01, -0.01);
    return normalize(e.xyy * HullSdf(p + e.xyy) + e.yyx * HullSdf(p + e.yyx) + e.yxy * HullSdf(p + e.yxy) + e.xxx * HullSdf(p + e.xxx));
}
float3 HullColour(float3 p, float3 v)
{
    float3 n = HullNormal(p), l = HullLocal(p) + float3(0, 100 * 2.5, 0) + float3(0, PrimB[0].y - PrimA[0].y, PrimB[0].z);
    // Armour plates of 2.5 m: a dark joint, a bevel beside it, a little difference from plate to plate
    float3 a = abs(n); float2 q = a.x > max(a.y, a.z) ? l.zy : a.y > a.z ? l.xz : l.xy;
    float2 g = abs(frac(q / 2.5) - 0.5) * 2.5; float joint = 1.25 - max(g.x, g.y);
    float plate = 0.9 + 0.2 * H21((int2)floor(q / 2.5) + 50);
    float3 base = float3(0.13, 0.145, 0.16) * plate * (0.93 + 0.07 * NoiseG(q * 3).x);
    base *= lerp(0.35, 1, smoothstep(0.015, 0.05, joint)) * lerp(1.15, 1, smoothstep(0.05, 0.14, joint));
    float wet = 1 - smoothstep(0.2, 0.9, Water(p) + 0.25 * NoiseG(q * 1.3).x);
    base *= lerp(1, 0.55, wet);
    float nl = saturate(dot(n, Sun)) * SunOn(p + n * 0.05);
    float3 c = base * (nl * float3(2.6, 2.4, 2.1) + lerp(float3(0.05, 0.10, 0.12), float3(0.38, 0.48, 0.62), 0.5 + 0.5 * n.y));
    float f = 0.04 + 0.96 * pow(1 - saturate(dot(n, v)), 5);
    return c + Sky(reflect(-v, n) * float3(1, 1, 1)) * f * lerp(0.15, 0.7, wet);
}

float2 FoamAt(float2 w)
{
    float2 t = (w - FoamCorner) / FoamTexel - 0.5; int2 c = (int2)floor(t); float2 f = t - c;
    if (any(c < 0) || any(c >= FoamN - 1)) return 0;
    int i = c.x + FoamN * c.y;
    return lerp(lerp(Foam[i], Foam[i + 1], f.x), lerp(Foam[i + FoamN], Foam[i + FoamN + 1], f.x), f.y);
}
// How much of a point foam covers: thick foam is closed, thinning foam opens into cells and then threads
float FoamCover(float2 w, float amount, float footprint)
{
#if defined(GAME)
    amount = saturate(amount * 1.45 - 0.10);  // the coarser map spreads a fleck over half a metre: draw its edge in again
#endif
    float2 warp = NoiseG(w * 0.9).yz * 0.10;
    float big = Cells((w + warp) * 1.5), small = Cells((w + warp) * 4.3 + 31), fine = NoiseG(w * 9).x * 0.5 + 0.5;
    float lace = (1 - smoothstep(0.0, 0.55, big)) * 0.55 + (1 - smoothstep(0.0, 0.5, small)) * 0.35 + fine * 0.10;
    float soft = 0.30 + saturate(footprint * 3) * 0.4;
#if defined(GAME)
    lace *= 0.80 + 0.35 * fine;
#endif
    float thick = smoothstep(1 - amount * 1.35 - soft, 1 - amount * 1.35 + soft, lace), film = 0.30 * amount * (0.4 + 0.6 * fine);
    return saturate(amount * 1.25) * saturate(thick + film * (1 - thick));
}

float3 WaterColour(float3 p, float3 v, float dist)
{
    float inBox; Water(p, inBox);
    const float e = 0.16; float x;
    float3 g = float3(Water(p + float3(e, 0, 0)) - Water(p - float3(e, 0, 0)), Water(p + float3(0, e, 0)) - Water(p - float3(0, e, 0)), Water(p + float3(0, 0, e)) - Water(p - float3(0, 0, e)));
    float3 n = normalize(g + float3(0, 1e-4, 0));
#if defined(GAME)
    // The slopes come per pixel from the patch, finer than the mesh
    float4 pa = PatchAt(p.xz); float2 sl = DirToWorld(pa.yz) + SwellSlope(p.xz);
    n = normalize(float3(-sl.x, 1, -sl.y));
#endif
    float footprint = dist * TanHalf * 2 / H / max(0.15, dot(n, v)), lost;
    float2 foam = FoamAt(p.xz), at = p.xz;
#if defined(GAME)
    // Water that curls over is drawn as a steep front here: it carries the foam of the crest it falls from
    float steep = length(pa.yz);
    if (steep > 0.05) 
    {
        float2 up = DirToWorld(pa.yz) / steep; at += up * min(steep * 0.9, 1.0);
        foam = max(foam, FoamAt(at));
        float2 crestFoam = max(foam, FoamAt(p.xz + up * 2));      // a steep face under a white crest is breaking
        foam = max(foam, smoothstep(0.35, 1.0, steep) * smoothstep(0.03, 0.25, crestFoam.x) * float2(SteepFoam, 0.7));
    }
#endif
    float2 rip = Ripples(p.xz, footprint, lost);
    // Churned water is rough: short steep ripples where foam and bubbles are
    float churn = saturate(foam.x * 0.9 + foam.y * 0.8);
    float2 rough = NoiseG(p.xz * 2.3 + Time * float2(0.7, -0.5)).yz * 0.10 + NoiseG(p.xz * 5.9 - Time * float2(0.6, 0.9)).yz * 0.06 * saturate(1 - footprint * 4);
    n = normalize(n - float3(rip.x + rough.x * churn, 0, rip.y + rough.y * churn) * (0.4 + 0.6 * saturate(n.y)));
    if (dot(n, v) < 0.02) n = normalize(n + v * (0.02 - dot(n, v)));
    float nv = saturate(dot(n, v)), fres = 0.02 + 0.98 * pow(1 - nv, 5) * (1 - 0.35 * churn);
    float sun = SunOn(p + n * 0.05);

    // What it mirrors: the sky, or the hull
    float3 r = reflect(-v, n); r.y = max(r.y, 0.015); r = normalize(r);
    float th = HullTrace(p + n * 0.05, r, 30, 28);
    float3 mirror = th < 1e8 ? HullColour(p + n * 0.05 + r * th, -r) : Sky(r);
    float alpha = 0.0025 + 2.0 * lost + 0.02 * churn; float3 hv = normalize(Sun + v); float nh = saturate(dot(n, hv));
    float gg = alpha / (3.14159 * pow(nh * nh * (alpha - 1) + 1, 2));
    float glint = min(gg * 0.25 * (0.02 + 0.98 * pow(1 - saturate(dot(hv, v)), 5)) / max(0.1, nv), 40) * sun;

    // What is seen through it: the light's way in the water, until it leaves on the far side of a crest, or meets the hull
    float3 d = refract(-v, n, 0.75); float way = 0.08, air = 0;
#if defined(GAME)
    way = 6;            // no way through a crest is known: only what the depth buffer holds is seen in the water
#else
    [loop] for (int i = 0; i < 12; i++) { if (Water(p + d * way) > 0.02) { air = 1; break; } way *= 1.42; if (way > 5) break; }
#endif
    float hull = HullTrace(p - n * 0.03, d, min(way, 5), 20); float3 behind = 0;
    if (hull < 1e8) { way = hull; float3 q = p + d * hull; behind = float3(0.10, 0.11, 0.12) * (0.3 + 0.7 * saturate(HullNormal(q).y + 0.4)); }
    else if (air > 0) behind = d.y > 0 ? Sky(d) : lerp(Sky(d), float3(0.03, 0.09, 0.12), saturate(0.45 - 4 * d.y));
    else way = 12;
    // Through a thick crest the far side is a blur, and little of it gets through
    float open = air * (1 - smoothstep(0.4, 3.0, way)) * (1 - 0.8 * churn);
    if (hull > 1e8 && air > 0) way = lerp(12, way, open);
    float3 absorb = float3(0.42, 0.075, 0.052) + 0.10 * foam.y, trans = exp(-absorb * way);
    // Light scattered back in the water: little in clear sea, much and paler where bubbles are, and through a crest against the sun
    float crest = pow(saturate(dot(d, Sun) * 0.5 + 0.55), 3) * saturate((p.y - Swell(p.xz)) * 0.7 + 0.15) * exp(-0.25 * way * (1 - air));
#if defined(GAME)
    crest = pow(saturate(dot(d, Sun) * 0.5 + 0.55), 3) * saturate(pa.x * 0.7 + 0.15) * 0.8 * saturate(length(pa.yz) * 0.8);
#endif
    float light = 0.35 + 0.65 * sun;
    float3 body = float3(0.004, 0.034, 0.052) * light + float3(0.05, 0.19, 0.20) * foam.y * light * 0.6 + float3(0.02, 0.20, 0.17) * crest * (0.3 + 0.7 * sun);
    float3 inside = behind * trans + body * (1 - trans);

    float3 c = lerp(inside, mirror, fres) + glint * float3(1.0, 0.92, 0.8);

    float cover = FoamCover(p.xz, foam.x, footprint);
    // Foam is a thick layer: it shades itself
    float2 slope = float2(FoamAt(p.xz + float2(0.12, 0)).x - FoamAt(p.xz - float2(0.12, 0)).x, FoamAt(p.xz + float2(0, 0.12)).x - FoamAt(p.xz - float2(0, 0.12)).x);
    float3 fn = normalize(n - float3(slope.x, 0, slope.y) * 0.8 - 0.35 * float3(rough.x, 0, rough.y));
    float grain = 0.86 + 0.14 * NoiseG(p.xz * 13).x * saturate(1.3 - footprint * 14);
    float3 white = 0.80 * grain * (saturate(dot(fn, Sun)) * sun * float3(1.05, 0.98, 0.88) + float3(0.25, 0.32, 0.40) * (0.6 + 0.4 * fn.y));
    return lerp(c, white, cover);
}

[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 px = int2(id.x, id.y + RowStart);
    if (px.x >= W || px.y >= H) return;
    float2 s = float2((px.x + 0.5) / W * 2 - 1, 1 - (px.y + 0.5) / H * 2);
    float3 d = normalize(Fwd + Right * s.x * TanHalf * W / H + Up * s.y * TanHalf);
    float th = HullTrace(Eye, d, 200, 90), tw = 1e9;

    // Only the layer the water can be in
    const float top = HullHeave.w, low = -3.5; float t0 = 0, t1 = 3000;
    if (abs(d.y) > 1e-5) { float a = (top - Eye.y) / d.y, b = (low - Eye.y) / d.y; t0 = max(0, min(a, b)); t1 = min(t1, max(a, b)); }
    t1 = min(t1, th);
    float t = t0, before = t0; bool wasAir = Water(Eye + d * t0) > 0;
#if defined(GAME)
    const int most = 400;
#else
    const int most = 220;
#endif
    [loop] for (int i = 0; i < most && t < t1; i++)
    {
        float w = Water(Eye + d * t);
        if (w <= 0 && wasAir)
        {
            float a = before, b = t;
            [loop] for (int j = 0; j < 8; j++) { float m = 0.5 * (a + b); if (Water(Eye + d * m) > 0) a = m; else b = m; }
            tw = b; break;
        }
        wasAir = w > 0; before = t;
#if defined(GAME)
        t += max(w * 0.4, 0.03 + 0.0025 * t);     // w is the height over the water, not the distance: steep waves are nearer
#else
        t += max(w * 0.75, 0.035 + 0.0025 * t);
#endif
    }
    float3 c; float hit = min(th, tw);
    if (tw < th) c = WaterColour(Eye + d * tw, -d, tw);
    else if (th < 1e8) c = HullColour(Eye + d * th, -d);
    else { d.y = max(d.y, 0.002); c = Sky(normalize(d)); hit = 1e9; }
    float haze = hit < 1e8 ? 1 - exp(-hit * 0.0011) : 0;
    Picture[px.x + W * px.y] = float4(lerp(c, float3(0.62, 0.74, 0.86), haze), hit);
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_SPRAY)
// Drops: SOURCE 0, the secondary spray particles; SOURCE 1, the simulation's own lone particles (each about 16 litres)
StructuredBuffer<float4> Picture : register(t1);
RWStructuredBuffer<int> Accum : register(u0);
#if SOURCE == 0
StructuredBuffer<Diff> Diffuse : register(t0);
#define DROPS 14
#else
struct PStore { uint4 A; uint4 B; uint4 C; };
StructuredBuffer<PStore> Particles : register(t0);
StructuredBuffer<int> Count : register(t2);
#define DROPS 48
#endif

bool Project(float3 w, out float2 px, out float z)
{
    float3 d = w - Eye; z = dot(d, Fwd); px = 0;
    if (z < 0.3) return false;
    px = float2(W * 0.5 + dot(d, Right) / z / TanHalf * H * 0.5, H * 0.5 - dot(d, Up) / z / TanHalf * H * 0.5);
    return true;
}
void Put(int2 p, float z, float a)
{
    if (any(p < 0) || p.x >= W || p.y >= H) return;
    int i = p.x + W * p.y;
    if (length(float2(1, 0)) * z > Picture[i].w + 0.1) return;
    InterlockedAdd(Accum[i], (int)(a * 4096));
}

[numthreads(64, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    float3 b, v; float strength = 1;
#if SOURCE == 0
    if ((int)id.x >= NumDiffuse) return;
    Diff q = Diffuse[id.x];
    if (q.PosLife.w <= 0 || q.VelKind.w > 0.5) return;
    b = q.PosLife.xyz * Dx; v = q.VelKind.xyz; strength = saturate(q.PosLife.w * 2);
#else
    if ((int)id.x >= Pool) return;
    float4 pos = asfloat(Particles[id.x].A);
    if (pos.w == 0) return;
    int3 c = (int3)floor(pos.xyz); int around = 0;
    if (any(c < 1) || any(c >= N - 1)) return;
    [unroll] for (int o = 0; o < 27; o++) around += Count[CIndex(c + int3(o % 3, o / 3 % 3, o / 9) - 1)];
    if (around > 10) return;
    b = pos.xyz * Dx; v = asfloat(Particles[id.x].B.xyz);
#endif
    float3 rel = v - HullVelBox; float focal = H * 0.5 / TanHalf;
    float2 bw = ToWorld(b.xz); float lift = Swell(bw);
    [loop] for (int n = 0; n < DROPS; n++)
    {
        // The drops of one particle: near it, further apart along its way; most are small
        uint h = id.x * 131 + n * 977;
        float3 o = float3(Rnd(h), Rnd(h + 1), Rnd(h + 2)) - 0.5; o *= 0.55 * (0.3 + Rnd(h + 3));
        o += v * (Rnd(h + 4) - 0.5) * 0.05;
        float size = 0.004 + 0.016 * pow(Rnd(h + 5), 4);
        [loop] for (int m = 0; m < 5; m++)
        {
            float3 at = b + o + rel * (m / 5.0) * (1.0 / 60);
            float2 w = ToWorld(at.xz); float2 px; float z;
            if (!Project(float3(w.x, at.y - Rest + lift, w.y), px, z)) continue;
            float r = size / z * focal, a = min(1, r * r * 3.2) * SprayGain * strength / 5.0 * 2.2;
            Put((int2)floor(px), z, a);
            if (r > 0.8) { Put((int2)floor(px) + int2(1, 0), z, a * 0.6); Put((int2)floor(px) + int2(0, 1), z, a * 0.6); Put((int2)floor(px) + int2(1, 1), z, a * 0.4); }
        }
    }
    // Mist: a soft patch, so that many drops too small to see build up into white air
    float2 px; float z;
    if (!Project(float3(bw.x, b.y - Rest + lift, bw.y), px, z)) return;
    float r = clamp((0.16 + 0.22 * Rnd(id.x + 5)) / z * focal, 0.7, 34); int R = (int)ceil(r);
    float a = MistGain * strength * (SOURCE == 1 ? 1.8 : 1.0);
    [loop] for (int y = -R; y <= R; y += 1) [loop] for (int x = -R; x <= R; x += 1)
    {
        float s = 1 - (x * x + y * y) / (r * r);
        if (s > 0) Put((int2)floor(px) + int2(x, y), z - 0.1, a * s * s);
    }
}
#endif

struct Drop { float3 Pos; float Strength; float3 Vel; float Size; float Mist; };    // world, m; m/s against the hull

#if defined(K_SPRAYLIST)
RWStructuredBuffer<Drop> List : register(u0);
RWBuffer<uint> Args : register(u1);
#if SOURCE == 0
StructuredBuffer<Diff> Diffuse : register(t0);
#else
struct PStore { uint4 A; uint4 B; uint4 C; };
StructuredBuffer<PStore> Particles : register(t0);
StructuredBuffer<int> Top : register(t1);
#endif
[numthreads(256, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    float3 b, v; Drop o;
#if SOURCE == 0
    if ((int)id.x >= NumDiffuse) return;
    Diff q = Diffuse[id.x];
    if (q.PosLife.w <= 0 || q.VelKind.w > 0.5) return;
    b = q.PosLife.xyz * Dx; v = q.VelKind.xyz; o.Strength = saturate(q.PosLife.w * 2); o.Size = 0.26 + 0.16 * Rnd(id.x + 5);
#else
    if ((int)id.x >= Pool) return;
    float4 p = asfloat(Particles[id.x].A);
    if (p.w == 0) return;
    int2 c = (int2)floor(p.xz);
    if (any(c < 1) || any(c >= N.xz - 1)) return;
    // Water over a gap: the patch cannot show it (a lip that breaks, a sheet thrown at the bow)
    int top = Top[TIndex(c)];
    if (p.y < (top < 0 ? Rest / Dx + 1 : top + 0.6)) return;
    b = p.xyz * Dx; v = asfloat(Particles[id.x].B.xyz); o.Strength = 1.0; o.Size = 0.26 + 0.14 * Rnd(id.x + 5);
#endif
    o.Mist = smoothstep(MistFrom, MistFull, length(v));        // only fast water is torn into mist
    float2 w = ToWorld(b.xz); float3 rel = v - HullVelBox; float2 rw = DirToWorld(rel.xz);
    o.Pos = float3(w.x, b.y - Rest + Swell(w), w.y); o.Vel = float3(rw.x, rel.y, rw.y);
    uint at; InterlockedAdd(Args[1], 1, at);
    if (at < 16384) List[at] = o;
}
#endif

#if defined(SPRAYQUADS)
StructuredBuffer<Drop> List : register(t0);
StructuredBuffer<float4> Picture : register(t1);
Texture2D<float2> Sprite : register(t2);          // 4 x 4 pictures of drops; r: drops, g: mist
SamplerState Linear : register(s0);
struct V { float4 Pos : SV_Position; float2 Uv : TEXCOORD0; nointerpolation float2 Seed : TEXCOORD1; float Z : TEXCOORD2; nointerpolation float2 A : TEXCOORD3; };
V __vertex_shader(uint v : SV_VertexID, uint i : SV_InstanceID)
{
    V o = (V)0; Drop q = List[i];
    float2 c = float2(v == 1 || v == 2 || v == 4 ? 1 : -1, v == 2 || v == 4 || v == 5 ? 1 : -1);
    float3 to = normalize(q.Pos - Eye);
    // Drawn out along the way it moves on the screen
    float3 along = q.Vel - to * dot(q.Vel, to); float speed = length(along); along = speed > 0.1 ? along / speed : Right;
    float3 side = cross(along, to); float longer = q.Size + min(speed, 15) * 0.022;
    float3 p = q.Pos + along * c.x * longer + side * c.y * q.Size;
    float3 d = p - Eye; float z = dot(d, Fwd), n = 0.1, f = 4000;
    o.Pos = q.Size > 0 ? float4(dot(d, Right) / TanHalf * H / W, dot(d, Up) / TanHalf, (z - n) * f / (f - n), z) : float4(2, 2, 2, 1);
    uint h = Hash(i * 31 + asuint(q.Size)); if (h & 16) c.y = -c.y; if (h & 32) c.x = -c.x;
    o.Seed = float2(h & 3, (h >> 2) & 3); o.Uv = c * 0.5 + 0.5; o.Z = length(d); o.A = q.Strength * q.Size / longer * float2(DropGain, q.Mist);
    return o;
}
float __pixel_shader(V i) : SV_Target
{
    int2 px = min((int2)(i.Pos.xy * SprayDiv), int2(W, H) - 1);
    float soft = saturate((Picture[px.x + W * px.y].w - i.Z) / 0.25 + 0.4);
    float2 t = Sprite.Sample(Linear, (i.Seed + 0.02 + 0.96 * i.Uv) / 4);
    return dot(t * float2(SprayGain * 1.6, MistGain * 3.0), i.A) * QuadGain * soft;
}
#endif

#if defined(K_COMPOSE)
StructuredBuffer<float4> Picture : register(t0);
#if defined(GAME)
Texture2D<float> Quads : register(t1);
SamplerState Linear : register(s0);
#else
StructuredBuffer<int> Accum : register(t1);
#endif
RWStructuredBuffer<uint> Out : register(u0);
float3 Film(float3 x) { return saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14)); }
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    // Out is half the size: four samples a pixel
    int2 p = id.xy; int w = W / 2, h = H / 2;
    if (p.x >= w || p.y >= h) return;
    float3 sum = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        int i = 2 * p.x + (k & 1) + W * (2 * p.y + (k >> 1));
#if defined(GAME)
        float a = 1 - exp(-Quads.SampleLevel(Linear, (2 * p + int2(k & 1, k >> 1) + 0.5) / float2(W, H), 0));
#else
        float a = 1 - exp(-Accum[i] / 4096.0);
#endif
        sum += Film(lerp(Picture[i].rgb, float3(0.93, 0.95, 0.97), a) * 0.92);
    }
    float3 c = pow(sum / 4, 1 / 2.2);
    uint3 u = (uint3)(saturate(c) * 255 + 0.5);
    Out[p.x + w * p.y] = 0xff000000 | (u.r << 16) | (u.g << 8) | u.b;
}
#endif
