// M8: dynamic waves (wakes, bow waves, splash rings, interaction foam). One cascade of a camera-following, world-anchored
// height-field simulation per dispatch (docs/milestones/m8-water-interaction.md, D1-D4). Three modes, one per
// permutation (ShaderSet, tools/compile_shaders.py):
//   DYN_MODE_STEP     one time step: State (t0) -> StateOut (u0), Flow (t2) -> FlowOut (u1)
//   DYN_MODE_DISPLAY  State (t0) -> Display (u0): interpolated height, its gradient and the foam, for the water shaders;
//                     plus the cascade's inherited layer (t1, M8 fix) where the next finer cascade has faded out
//   DYN_MODE_REMAP    State (t0), Flow (t2) of the old frame -> StateOut (u0), FlowOut (u1) of the new frame, after the
//                     anchor moved
//
// Storage: a DYN_N x DYN_N texture used as a torus. World texel w (integer, along the frame's map axes, x = texture
// column, y = texture row) lives at storage texel w & DYN_MASK. The window of world texels in use is
// [Origin - N/2, Origin + N/2); when the CPU moves Origin, storage texels whose world texel changed are read as 0.
// State channels: x the water's height (m), y the same one step earlier, z foam density, w the hulls' pressure head at
// x's time (m of water, M8 fix). The shaders draw x + clamp(-x, min(w, 0), max(w, 0)) (ShownWaves): the head hides the
// dent it presses (under a hull at rest x settles at -w, so the sea around it stays flat), but never draws water above
// its height (a fast hull outruns its dent; drawing x + w put the water it displaces on top of it, M8 fix).
// Flow channels (M8 step F0, a second texture per layer): xy the foam's momentum m = foam x its velocity (m/s, along the
// map axes); zw unused (F3's air goes in z). The foam moves: foam and momentum are carried by the foam's velocity
// (semi-Lagrangian), the waves push it to and fro, it slows down (tools/dynwaves/sim.py, FLOW_LIFE, ORBITAL).
// Written during planning and compile-checked with tools/compile_shaders.py (all three modes, cs_5_0).

#define DYN_N 256
#define DYN_MASK 255
#define DYN_TILE 16
#define DYN_P 6
#define DYN_APRON (DYN_TILE + 2 * DYN_P)
#define DYN_MAX_CONTACTS 512 // was 128: a frigate's hull alone lost 199 contacts (M8 fix)
#define DYN_SPONGE 16.0
#define DYN_BAND 9.0 // the pressure's band edge (texels): each contact's pressure minus the same spread over
                     // r^2 + (DYN_BAND dx)^2, so a cascade only gets the waves it runs well (DynamicWaves.PressureBand)

cbuffer DynSim : register(b11)
{
    int4 Origin;        // xy window centre now (world texel), zw window centre at the previous step
    float4 Step;        // x dt (s), y g * dt^2 / dx, z damping alpha * dt, w viscosity (per step)
    float4 CascadeP;    // x dx (m), y 1 / dx, z foam decay per step exp(-dt / life), w foam diffusion per step
    float4 FoamP;       // x breaking foam per second per unit of slope over the threshold, y slope threshold, z foam max, w max |height| (m)
    float4 Misc;        // x display interpolation (0 = height one step earlier, 1 = height now), y contact count,
                        // z display: 1 = add the inherited layer (t1), w display: 1 / fade width (texels of the finer cascade)
    float4 Remap0;      // remap: old world texel coordinate x = Remap0.x * (w.x + 0.5) + Remap0.y * (w.y + 0.5) + Remap0.z
    float4 Remap1;      //        old world texel coordinate y, the same with Remap1
    int4 RemapOrigin;   // xy the old window centre (world texel)
    float4 Finer;       // display: xy this window's corner (Origin) minus the finer window's (m), z 1 / finer dx, w fade end (finer texels)
    float4 FlowP;       // M8 step F0: x the foam's momentum kept per step exp(-dt / life), y its top speed (m/s, 0.9 texel
                        // per step), z the waves' push on it (g dt / (2 dx), per texel of height difference)
    // Per contact, three float4: (x, y, r, p) with x, y in metres from the corner of world texel Origin.xy, r the radius
    // (m), p the pressure head at the centre (m of water: the water the piece displaces, M8 fix); (ax, ay, vz, foam):
    // the horizontal push (WakeStrength x horizontal velocity, m/s^2 per unit of q), the vertical push (SplashStrength x
    // w |w| / r, m/s^2) and the foam emitted per second, all three already weighted by how much of the piece crosses the
    // surface; (tx, ty, off, rf) (M8 step F0): the velocity the foam is thrown at (m/s), and the foam's blob centred off
    // m along it from the centre, rf wide (rf < 0: at the centre, r wide, as before F0).
    float4 Contacts[DYN_MAX_CONTACTS * 3];
};

Texture2D<float4> State : register(t0);
Texture2D<float4> StateInherited : register(t1); // display mode only (M8 fix)
Texture2D<float4> Flow : register(t2);           // step and remap modes (M8 step F0)
RWTexture2D<float4> Output : register(u0);
RWTexture2D<float4> FlowOut : register(u1);      // step and remap modes (M8 step F0)

// Fitted for this grid (planning, least squares): the convolution's symbol is |k| (deep water, w^2 = g |k|) within
// +-7 % for wavelengths of 3 to 16 texels in every direction, never negative, and its weights sum to 0. Indexed by
// [|dy|][|dx|]; offsets with dx^2 + dy^2 > 6.5^2 are 0.
static const float Kernel[7][7] =
{
    { 2.20188608, -0.32157563, -0.00896664, -0.00698663, -0.00213194, 0.00640986, -0.01108802 },
    { -0.32157563, -0.11659393, -0.00599865, 0.00037153, -0.01128449, -0.00243233, 0.00165993 },
    { -0.00896664, -0.00599865, -0.00665087, -0.00291818, -0.00279690, 0.00758003, -0.01228562 },
    { -0.00698663, 0.00037153, -0.00291818, -0.00250913, -0.00794662, -0.00041318, 0.00000000 },
    { -0.00213194, -0.01128449, -0.00279690, -0.00794662, 0.01453591, -0.01099277, 0.00000000 },
    { 0.00640986, -0.00243233, 0.00758003, -0.00041318, -0.01099277, 0.00000000, 0.00000000 },
    { -0.01108802, 0.00165993, -0.01228562, 0.00000000, 0.00000000, 0.00000000, 0.00000000 },
};

// World texel held by storage texel s for a window centred on origin.
int2 WorldTexel(int2 s, int2 origin)
{
    int2 base = origin - DYN_N / 2;
    return base + ((s - base) & DYN_MASK);
}

// State at storage texel s (any integer, wrapped), as 0 when the texel was recycled by the last window move.
float4 LoadState(int2 s)
{
    s &= DYN_MASK;
    bool same = all(WorldTexel(s, Origin.xy) == WorldTexel(s, Origin.zw));
    return same ? State.Load(int3(s, 0)) : 0;
}

// What the shaders draw of a height h under a pressure head p: the head hides the dent it presses (up to |p|, in its
// own direction) and never lifts the water above its height (M8 fix).
float ShownWaves(float h, float p)
{
    return h + clamp(-h, min(p, 0), max(p, 0));
}

// Texels from the window edge (0 on the outermost ring).
float EdgeDistance(int2 w)
{
    int2 base = Origin.xy - DYN_N / 2;
    int2 lo = w - base;
    int2 hi = base + DYN_N - 1 - w;
    return (float)min(min(lo.x, lo.y), min(hi.x, hi.y));
}

#if defined(DYN_MODE_STEP)

// Flow at storage texel s, as LoadState.
float4 LoadFlow(int2 s)
{
    s &= DYN_MASK;
    bool same = all(WorldTexel(s, Origin.xy) == WorldTexel(s, Origin.zw));
    return same ? Flow.Load(int3(s, 0)) : 0;
}

groupshared float sH[DYN_APRON][DYN_APRON];
groupshared uint sList[DYN_MAX_CONTACTS];
groupshared uint sCount;

[numthreads(DYN_TILE, DYN_TILE, 1)]
void __compute_shader(uint3 group : SV_GroupID, uint3 local : SV_GroupThreadID)
{
    int2 tile0 = (int2)(group.xy * DYN_TILE);
    uint li = local.y * DYN_TILE + local.x;

    // The waves (height plus pressure head) of the tile and an apron of DYN_P texels into shared memory.
    for (uint k = li; k < DYN_APRON * DYN_APRON; k += DYN_TILE * DYN_TILE)
    {
        int2 o = int2(k % DYN_APRON, k / DYN_APRON);
        float4 v = LoadState(tile0 + o - DYN_P);
        sH[o.y][o.x] = v.x + v.w;
    }
    if (li == 0)
        sCount = 0;
    GroupMemoryBarrierWithGroupSync();

    // Contacts that can reach this tile (conservative: a tile that holds the window's seam tests the whole window).
    float dx = CascadeP.x;
    float band2 = DYN_BAND * DYN_BAND * dx * dx;
    uint count = (uint)Misc.y;
    int2 wFirst = WorldTexel(tile0, Origin.xy);
    int2 wLast = WorldTexel(tile0 + DYN_TILE - 1, Origin.xy);
    int2 lo = wLast >= wFirst ? wFirst : Origin.xy - DYN_N / 2;
    int2 hi = wLast >= wFirst ? wLast : Origin.xy + DYN_N / 2 - 1;
    float2 tMin = (float2)(lo - Origin.xy) * dx;
    float2 tMax = (float2)(hi - Origin.xy + 1) * dx;
    // More contacts than threads in a tile: each thread tests every (DYN_TILE^2)-th one.
    for (uint ci = li; ci < count; ci += DYN_TILE * DYN_TILE)
    {
        float4 c = Contacts[ci * 3];
        float4 f = Contacts[ci * 3 + 2];
        float reach = 2 * (c.w != 0 ? sqrt(c.z * c.z + band2) : c.z);
        if (f.w >= 0)
            reach = max(reach, f.z + 2 * max(f.w, 1.5 * dx));
        if (all(c.xy + reach >= tMin) && all(c.xy - reach <= tMax))
        {
            uint slot;
            InterlockedAdd(sCount, 1, slot);
            sList[slot] = ci;
        }
    }
    GroupMemoryBarrierWithGroupSync();

    int2 s = tile0 + (int2)local.xy;
    int2 w = WorldTexel(s, Origin.xy);
    uint2 c0 = local.xy + DYN_P;

    // Vertical derivative of the waves (deep-water operator), in texel units. The pressure head acts through the same
    // operator as the height: a hull presses the water down towards its draft, and pushes waves out as it moves.
    float conv = 0;
    [unroll] for (int dy = -DYN_P; dy <= DYN_P; dy++)
    [unroll] for (int dxk = -DYN_P; dxk <= DYN_P; dxk++)
    {
        if (dy * dy + dxk * dxk <= 42)
            conv += Kernel[abs(dy)][abs(dxk)] * sH[c0.y + dy][c0.x + dxk];
    }

    float4 here = LoadState(s);
    float h = here.x;
    float hp = here.y;
    float foam = here.z;
    float p = here.w;

    // Pushes of the contacts: a dipole for horizontal motion (water piles up ahead, drops behind), a ring-balanced
    // bump for vertical motion relative to the surface (zero net volume), the foam they churn up, and the pressure
    // head of the water they displace (M8 fix), less its long waves (DYN_BAND; zero net volume too).
    float2 xm = ((float2)(w - Origin.xy) + 0.5) * dx;
    float accel = 0;
    float emit = 0;
    float2 kick = 0;
    float press = 0;
    uint n = sCount;
    for (uint i = 0; i < n; i++)
    {
        uint ci = sList[i];
        float4 pr = Contacts[ci * 3];
        float4 push = Contacts[ci * 3 + 1];
        float4 thrown = Contacts[ci * 3 + 2];
        float2 d = xm - pr.xy;
        float r2 = pr.z * pr.z;
        float rho2 = dot(d, d) / r2;
        if (rho2 < 4)
        {
            float g = exp(-2 * rho2);
            accel += (dot(push.xy, d) / pr.z + push.z * (1 - 2 * rho2)) * g;
            press += pr.w * g;
        }
        // The foam (M8 step F0): a hull piece's is centred off m along its throw, rf wide (at least 1.5 texels), and
        // carries the throw's momentum; a body's is at its centre, as wide as the contact.
        [branch] if (push.w != 0)
        {
            float tn = length(thrown.xy);
            float2 df = thrown.w >= 0 && tn > 1e-6 ? d - thrown.xy * (thrown.z / tn) : d;
            float rf = thrown.w >= 0 ? max(thrown.w, 1.5 * dx) : pr.z;
            float rhof2 = dot(df, df) / (rf * rf);
            if (rhof2 < 4)
            {
                float gf = push.w * exp(-2 * rhof2);
                emit += gf;
                kick += gf * thrown.xy;
            }
        }
        [branch] if (pr.w != 0)
        {
            float rb2 = r2 + band2;
            float rhob2 = dot(d, d) / rb2;
            if (rhob2 < 4)
                press -= pr.w * (r2 / rb2) * exp(-2 * rhob2);
        }
    }

    // Viscosity on the vertical velocity of the water: only the shortest waves on the grid feel it.
    float4 lN = LoadState(s + int2(0, 1));
    float4 lS = LoadState(s + int2(0, -1));
    float4 lE = LoadState(s + int2(1, 0));
    float4 lW = LoadState(s + int2(-1, 0));
    float vC = h - hp;
    float vN = sH[c0.y + 1][c0.x] - lN.w - lN.y;
    float vS = sH[c0.y - 1][c0.x] - lS.w - lS.y;
    float vE = sH[c0.y][c0.x + 1] - lE.w - lE.y;
    float vW = sH[c0.y][c0.x - 1] - lW.w - lW.y;
    float lapV = vN + vS + vE + vW - 4 * vC;

    // Velocity damping (M8 fix: the iWave form h (2 - a) - hp also pulled every height back to 0, a spring that made
    // all waves longer than a few texels swing with the same period). The cap is on what can be shown, the height
    // beyond the dent the pressure hides (M8 fix: a fast hull's head can be far over the cap).
    float dt = Step.x;
    float hn = (2 * h - (1 - Step.z) * hp - Step.y * conv + accel * dt * dt + Step.w * lapV) / (1 + Step.z);
    hn = clamp(hn, -FoamP.w - max(press, 0), FoamP.w + max(-press, 0));
    float wave = hn + press;

    // Sponge: the last DYN_SPONGE texels damp the waves away before they can wrap round the torus.
    float edge = EdgeDistance(w);
    float keep = edge <= 0 ? 0 : 1 - 0.08 * pow(saturate((DYN_SPONGE - edge) / DYN_SPONGE), 2);

    // Foam: churned up by the contacts and by breaking crests: steep slopes of the waves as shown (M8 step F0: not of
    // height + head, whose edge round a fast hull is no crest).
    float2 slope2 = float2(ShownWaves(lE.x, lE.w) - ShownWaves(lW.x, lW.w), ShownWaves(lN.x, lN.w) - ShownWaves(lS.x, lS.w)) * (0.5 * CascadeP.y);
    float breaking = max(length(slope2) - FoamP.y, 0) * FoamP.x;

    // The foam moves (M8 step F0): foam and momentum carried one step by the foam's velocity here (at most 0.9 texel:
    // bilinear within the neighbours), pushed by the waves' slope (the deep-water surface: du/dt = -g grad(height +
    // head)), slowing down. They spread a little and fade, the spread taken on the neighbours as stored.
    float4 flow = LoadFlow(s);
    float2 u = flow.xy / max(foam, 0.01);
    float speed = length(u);
    if (speed > FlowP.y)
        u *= FlowP.y / speed;
    float2 back = (float2)s - u * (dt * CascadeP.y);
    int2 b0 = (int2)floor(back);
    float2 bf = back - (float2)b0;
    float4 a00 = float4(LoadFlow(b0).xy, LoadState(b0).z, 0);
    float4 a10 = float4(LoadFlow(b0 + int2(1, 0)).xy, LoadState(b0 + int2(1, 0)).z, 0);
    float4 a01 = float4(LoadFlow(b0 + int2(0, 1)).xy, LoadState(b0 + int2(0, 1)).z, 0);
    float4 a11 = float4(LoadFlow(b0 + int2(1, 1)).xy, LoadState(b0 + int2(1, 1)).z, 0);
    float4 carried = lerp(lerp(a00, a10, bf.x), lerp(a01, a11, bf.x), bf.y);
    float2 gradH = float2(sH[c0.y][c0.x + 1] - sH[c0.y][c0.x - 1], sH[c0.y + 1][c0.x] - sH[c0.y - 1][c0.x]);
    float2 m = (carried.xy - carried.z * FlowP.z * gradH) * FlowP.x;
    float4 fN = LoadFlow(s + int2(0, 1));
    float4 fS = LoadFlow(s + int2(0, -1));
    float4 fE = LoadFlow(s + int2(1, 0));
    float4 fW = LoadFlow(s + int2(-1, 0));
    float fn = (carried.z + CascadeP.w * (lN.z + lS.z + lE.z + lW.z - 4 * foam)) * CascadeP.z + (emit + breaking) * dt;
    float2 mn = (m + CascadeP.w * (fN.xy + fS.xy + fE.xy + fW.xy - 4 * flow.xy)) * CascadeP.z + kick * dt;
    mn *= min(1, FoamP.z / max(fn, 1e-9)); // the foam's cap keeps its velocity
    fn = clamp(fn, 0, FoamP.z);

    Output[s] = float4(wave * keep - press, (h + p) * keep - p, fn * keep, press);
    FlowOut[s] = float4(mn * keep, 0, 0);
}

#elif defined(DYN_MODE_DISPLAY)

// Height interpolated between the last two steps (smooth at frame rates above the 60 Hz step), its gradient along the
// map axes (per metre), and the foam. The window did not move since the last step, so nothing here was recycled.
float InterpolatedHeight(int2 s, out float foam)
{
    float4 v = State.Load(int3(s & DYN_MASK, 0));
    foam = v.z;
    // The waves: the water's height, its dents under the hulls hidden by their pressure head (ShownWaves). The head is
    // the latest step's for both times, so a hull's edge lags by up to one step of its motion.
    float h = ShownWaves(lerp(v.y, v.x, Misc.x), v.w);
    [branch] if (Misc.z > 0)
    {
        // The inherited layer shows where the finer cascade's display fade (DynamicWaves.hlsli) is below 1.
        float2 m = ((float2)(WorldTexel(s, Origin.xy) - Origin.xy) + 0.5) * CascadeP.x + Finer.xy;
        float2 local = m * Finer.z;
        float show = 1 - saturate((Finer.w - max(abs(local.x), abs(local.y))) * Misc.w);
        float4 vi = StateInherited.Load(int3(s & DYN_MASK, 0));
        h += ShownWaves(lerp(vi.y, vi.x, Misc.x), vi.w) * show;
        foam += vi.z * show;
    }
    return h;
}

[numthreads(DYN_TILE, DYN_TILE, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 s = (int2)id.xy;
    float foam, unused;
    float h = InterpolatedHeight(s, foam);
    float hE = InterpolatedHeight(s + int2(1, 0), unused);
    float hW = InterpolatedHeight(s + int2(-1, 0), unused);
    float hN = InterpolatedHeight(s + int2(0, 1), unused);
    float hS = InterpolatedHeight(s + int2(0, -1), unused);
    Output[s] = float4(h, (hE - hW) * (0.5 * CascadeP.y), (hN - hS) * (0.5 * CascadeP.y), foam);
}

#elif defined(DYN_MODE_REMAP)

// Old state at old world texel t (integer); 0 outside the old window.
float4 LoadOld(int2 t)
{
    int2 base = RemapOrigin.xy - DYN_N / 2;
    bool inside = all(t >= base) && all(t < base + DYN_N);
    return inside ? State.Load(int3(t & DYN_MASK, 0)) : 0;
}

// Old flow (momentum) at old world texel t; 0 outside the old window.
float4 LoadOldFlow(int2 t)
{
    int2 base = RemapOrigin.xy - DYN_N / 2;
    bool inside = all(t >= base) && all(t < base + DYN_N);
    return inside ? Flow.Load(int3(t & DYN_MASK, 0)) : 0;
}

[numthreads(DYN_TILE, DYN_TILE, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 s = (int2)id.xy;
    float2 wc = (float2)WorldTexel(s, Origin.xy) + 0.5;
    float2 t = float2(dot(Remap0.xy, wc) + Remap0.z, dot(Remap1.xy, wc) + Remap1.z) - 0.5;
    int2 t0 = (int2)floor(t);
    float2 f = t - (float2)t0;
    float4 v = lerp(lerp(LoadOld(t0), LoadOld(t0 + int2(1, 0)), f.x),
                    lerp(LoadOld(t0 + int2(0, 1)), LoadOld(t0 + int2(1, 1)), f.x), f.y);
    float4 fl = lerp(lerp(LoadOldFlow(t0), LoadOldFlow(t0 + int2(1, 0)), f.x),
                     lerp(LoadOldFlow(t0 + int2(0, 1)), LoadOldFlow(t0 + int2(1, 1)), f.x), f.y);
    // The momentum is a vector along the map axes: old = A new, A the remap's linear part, so new = A^-1 old.
    float2x2 a = float2x2(Remap0.xy, Remap1.xy);
    float det = determinant(a);
    float2 mNew = abs(det) > 1e-6 ? float2(a._22 * fl.x - a._12 * fl.y, -a._21 * fl.x + a._11 * fl.y) / det : 0;
    float edge = EdgeDistance(WorldTexel(s, Origin.xy));
    Output[s] = edge <= 0 ? 0 : v;
    FlowOut[s] = edge <= 0 ? 0 : float4(mNew, fl.zw);
}

#endif
