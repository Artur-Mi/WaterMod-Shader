// The simulated water as a height patch the sea is drawn with (M8 step 2 and 5): one kernel per define, in this order after
// a step. One source for the game (HullFluidCS.hlsl) and the prototype (tools/fluidbox/Shaders/Look.hlsl); each says before
// including it: N, Dx, BandY, PATCH_POOL (particle slots), PATCH_REST (the calm level, m), PATCH_BOX (m, x and z), PATCH_MOST (m), and the
// constants Thin, Full, PatchBias, BallR, CalmLow, CalmHigh, EdgeFade, Fresh (the values: HullFluidCS.hlsl).
//   K_TOP        per column of cells: how high the water reaches without a gap; columns under the hull are left out. PATCH_ROOM: the sea before a room's hole
//   K_PSPLAT     water particles near that height -> the highest ball over each texel (half a cell wide)
//   K_PATCH      heights from them; K_PSMOOTH smooths, with FILL it fills in under the hull, with STEEP it makes a wall of water a slope
//   K_PSLOPE     height over the sea and its slopes, averaged over a moment
#define PN (N.xz * 2)
#define TOPSCALE 4096.0
#define DRY 1000000                     // Top of a dry deck under the sea: -DRY - how far under (m, TOPSCALE)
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
#if defined(PATCH_ROOM)
    [branch] if (PATCH_ROOM)
    {
        // From above, as there are floors under the hole: past what stands over it, down to water two cells deep. A floor or a roof before
        // that, or a long way down: not the sea, and the patch leaves it
        int rest = (int)round(PATCH_REST / Dx), at = min(rest + (int)ceil(1 / Dx), N.y), least = max(rest - (int)ceil(2.5 / Dx), 1);
        [loop] while (at > rest && PATCH_STEEL(int3(c.x, at - 1, c.y))) at--;
        [loop] while (at > least && Flag[c.x + N.x * (at - 1 + N.y * c.y)] <= 0 && !PATCH_STEEL(int3(c.x, at - 1, c.y))) at--;
        bool sea = at > least && Flag[c.x + N.x * (at - 1 + N.y * c.y)] > 0;
        Top[TIndex(c)] = sea ? at : -1 - at;
        return;
    }
#endif
#if defined(PATCH_SINKS)
    [branch] if (PATCH_SINKS)
    {
        // Over a deck that goes under: from above too, past what still stands over the sea, down to water two cells deep or a sheet of it on steel.
        // Steel that rises through the sea is filled in from around it; a deck under the sea that no water has run over yet is as high as it is
        int rest = (int)round(PATCH_REST / Dx), least = max((int)BandY, 0), at = N.y;
        #define WET(row) (Flag[c.x + N.x * ((row) + N.y * c.y)] > 0)
        bool wet = false, dry = false; float depth = 0;
        [loop] for (; at > least; at--)
        {
            wet = WET(at - 1) && (at - 1 <= least || WET(at - 2) || PATCH_STEEL(int3(c.x, at - 2, c.y)));
            if (wet) break;
            [branch] if (at <= rest + 1)
            {
                depth = PATCH_DEPTH(int3(c.x, at - 1, c.y));
                if (depth < 0) { dry = true; break; }
            }
        }
        // How far under the sea that deck lies (m) once this is shown: the heights are averaged over 0.2 s (Fresh) and lie between the last two steps. With the
        // deck where it is now the sea came through a dry one that sinks fast, as white stains where the calm sea would meet it
        float under = PATCH_REST - ((at - 0.5) * Dx - depth) + PATCH_FALLS(int3(c.x, at - 1, c.y)) * 0.35;
        Top[TIndex(c)] = wet || !dry ? at : under > 0 ? -DRY - (int)(under * TOPSCALE) : -1 - at;
        return;
    }
#endif
    int y = max((int)BandY, 0);         // no band: from the floor
    [loop] while (y < N.y && Flag[c.x + N.x * (y + N.y * c.y)] > 0) y++;
    int lid = (N.x + 1) * N.y * N.z + c.x + N.x * (y + (N.y + 1) * c.y);     // the face over the top cell
    Top[TIndex(c)] = Open[lid] < 0.5 ? -1 - y : y;
}
#endif

#if defined(K_PSPLAT)
struct PatchParticle { uint4 A; uint4 B; uint4 C; };      // PStore of PFMT 48
StructuredBuffer<PatchParticle> Particles : register(t0);
StructuredBuffer<int> Top : register(t1);
RWStructuredBuffer<int> High : register(u0);
[numthreads(256, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= PATCH_POOL) return;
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
    float much = saturate(High[2 * (c.x + PN.x * c.y) + 1] / 256.0 / Full), lower = Thin * (1 - much);
#if defined(PATCH_SINKS)
    // But a sheet on a deck has no more than that: it stays on it, or the deck would fall dry under the water that lies there
    [branch] if (PATCH_SINKS && high > 0 && lower > 0)
        lower = min(lower, max(HullSdf(float3(c.x * 0.5 + 0.25, high / TOPSCALE - PatchBias / Dx, c.y * 0.5 + 0.25) * Dx) / Dx, 0) * lerp(1.5, 0.3, saturate(4 * much)));
#endif
    float y = high > 0 ? high / TOPSCALE - lower : top - 1;
#if defined(PATCH_SINKS)
    // The sea is drawn a little under a dry deck, so that it hides it
    [branch] if (top <= -DRY) { float under = (-DRY - top) / TOPSCALE; Out[c] = float4(-under - 0.08 - 0.4 * saturate(2 * under), 1, 0, 0); return; }
#endif
    Out[c] = top < 0 ? 0 : float4(y * Dx - PATCH_REST - PatchBias, 1, 0, 0);
}
#endif

#if defined(K_PSMOOTH) && defined(STEEP)
// Over a deck that goes under the sea ends in walls metres high. Its triangles are half a metre to a metre large and showed their points there, like teeth.
// So no more than this rise per metre: half way between the lowest slope over the water and the highest under it. What is less steep stays as it is.
static const float Steepest = 1.5;
Texture2D<float4> In : register(t0);
RWTexture2D<float4> Out : register(u0);
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy;
    if (any(c >= PN)) return;
    float own = In[c].x, over = own, under = own;
    [unroll] for (int r = 0; r < 7; r++) [unroll] for (int k = 0; k < 8; k++)
    {
        static const int Rings[7] = { 1, 2, 3, 4, 6, 9, 12 };
        static const float2 Ways[8] = { float2(1, 0), float2(0.7071, 0.7071), float2(0, 1), float2(-0.7071, 0.7071), float2(-1, 0), float2(-0.7071, -0.7071), float2(0, -1), float2(0.7071, -0.7071) };
        int2 o = (int2)round(Rings[r] * Ways[k]);
        float h = In[clamp(c + o, 0, PN - 1)].x, most = Steepest * length((float2)o) * Dx * 0.5;
        over = max(over, h - most); under = min(under, h + most);
    }
    Out[c] = float4(0.5 * (over + under), 1, 0, 0);
}
#elif defined(K_PSMOOTH)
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
#if defined(PATCH_RINGS)
Texture2D<float4> Rings : register(t2);           // the patch as drawn last, with what was written down along the line (HullRing.hlsli)
#endif
RWTexture2D<float4> Out : register(u0);           // height over the sea (m), its slope along the box's x and z, height with the calm sea's grain
// The box goes with the ship, so its bow wave stands still in it: averaging over a moment keeps that and calms what boils
float Steady(int2 c) { c = clamp(c, 0, PN - 1); return lerp(Before[c].w, In[c].x, Fresh); }
// Water stays low, only spray and foam fly (the user, 2026-12-27): what the bow throws up is a thin sheet that falls back at once,
// but a height over the whole column under it makes it a hill of sea. So a height nears PATCH_MOST, which goes by the ship's width, and a trough twice that.
// Before a room's hole the trough is as deep as the water runs in.
float Low(float h)
{
#if defined(PATCH_ROOM)
    if (PATCH_ROOM && h < 0) return max(h, -2.5);
#endif
#if defined(PATCH_SINKS)
    if (PATCH_SINKS && h < 0) return max(h, -3.5);
#endif
    float most = h > 0 ? PATCH_MOST : 2 * PATCH_MOST; return sign(h) * most * (1 - exp(-abs(h) / most));
}
float Over(int2 c)
{
    float2 b = (c + 0.5) * Dx * 0.5; float edge = min(min(b.x, PATCH_BOX.x - b.x), min(b.y, PATCH_BOX.y - b.y));
    float h = Steady(c);
#if defined(PATCH_SINKS)
    // The sea that rushes back in at a ship that fell runs up its sides: a white heap a metre wide, like snow. So beside it the sea is little higher than 4 m off;
    // the wave that rolls away keeps its height
    [branch] if (PATCH_FELL)
    {
        float3 p = float3(b.x, PATCH_REST, b.y); float away = HullSdf(p);
        [branch] if (away < 4)
        {
            float2 g = float2(HullSdf(p + float3(0.5, 0, 0)) - HullSdf(p - float3(0.5, 0, 0)), HullSdf(p + float3(0, 0, 0.5)) - HullSdf(p - float3(0, 0, 0.5)));
            float off = Steady(c + (int2)round(g / max(length(g), 1e-3) * (4 - max(away, 0)) / (0.5 * Dx))), most = lerp(0.3, 3, smoothstep(1, 4, away));
            [flatten] if (h > off) h = off + most * (1 - exp((off - h) / most));
        }
    }
#endif
    float within = smoothstep(0.3, EdgeFade, edge);
    h = Low(h) * smoothstep(CalmLow, CalmHigh, abs(h)) * within;
#if defined(PATCH_RINGS)
    // Towards the box's sides the water is calmed: there the wave goes on as it does outside
    [branch] if (PATCH_RINGS && within < 1) h += (1 - within) * RingAt(Rings, b).x;
#endif
#if defined(PATCH_ROOM)
    if (PATCH_ROOM) h *= RoomPlane.z;       // a box that has gone down with its room holds a sea of its own
#endif
    return h;
}
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy;
    if (any(c >= PN)) return;
    Out[c] = float4(Over(c), (Over(c + int2(1, 0)) - Over(c - int2(1, 0))) / Dx, (Over(c + int2(0, 1)) - Over(c - int2(0, 1))) / Dx, Steady(c));
}
#endif
