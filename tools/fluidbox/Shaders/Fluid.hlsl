// Interaction-volume prototype: APIC water on a staggered (MAC) grid.
// docs/milestones/interaction-volumes-prototype.md, steps P2 on.
//
// One file, one kernel per define (K_...), entry __compute_shader, cs_5_0: the way the game's
// MyComputeShaders.Create compiles, so these kernels can move into ClientPlugin/Shaders later.
//
// Units: particle positions are in cell units inside the box (cell (i,j,k) spans [i,i+1) x [j,j+1) x [k,k+1)),
// y is up; velocities in m/s; APIC affine rows in 1/s.
// Faces: the three velocity components live one after the other in one array. The axis-a face (i,j,k) is at
// Off[a] + i + D.x (j + D.y k), D = N + e_a, and sits at (i,j,k) + 0.5 (1 - e_a): the low face of cell (i,j,k).
// Pressure: q = p dt / rho, so a face's velocity changes by -(q_hi - q_lo) / Dx.
// No float atomics in cs_5_0: particles go to the grid as fixed-point integer sums (MOM_SCALE, W_SCALE).

cbuffer Sim : register(b0)
{
    int3 N;             // cells
    int NumParticles;
    int3 Off;           // offsets of the x, y and z faces in the face arrays
    int NumFaces;
    float Dx;           // cell size (m)
    float Dt;           // step (s)
    float Gravity;      // m/s^2, along -y
    float Omega;        // SOR over-relaxation
    float PPC;          // particles per full cell
    float DensityFix;   // 0..1: pushes over-full cells apart (volume drift); 0 = off
    int NumKeys;        // sort keys: NumTiles x 64 (tiles of 4 x 4 x 4 cells)
    int NumTiles;
    int3 Tiles;         // tiles along x, y, z: ceil(N / 4)
    int SimPad;
};

struct Particle
{
    float4 Pos;   // xyz: cell units
    float4 Vel;   // xyz: m/s
    float4 Cx;    // APIC: gradient of the x velocity (1/s)
    float4 Cy;
    float4 Cz;
};

#define MOM_SCALE 65536.0
#define W_SCALE 1048576.0
#define GROUP 256

static const int3 E[3] = { int3(1, 0, 0), int3(0, 1, 0), int3(0, 0, 1) };

int NumCells() { return N.x * N.y * N.z; }
bool CellInside(int3 c) { return all(c >= 0) && all(c < N); }
int CellIndex(int3 c) { return c.x + N.x * (c.y + N.y * c.z); }
int3 DecodeCell(int i)
{
    int3 c;
    c.x = i % N.x;
    i /= N.x;
    c.y = i % N.y;
    c.z = i / N.y;
    return c;
}

int3 FaceDim(int a) { return N + E[a]; }
bool FaceInside(int a, int3 c) { return all(c >= 0) && all(c < FaceDim(a)); }
int FaceIndex(int a, int3 c)
{
    int3 d = FaceDim(a);
    return Off[a] + c.x + d.x * (c.y + d.y * c.z);
}
void DecodeFace(int f, out int a, out int3 c)
{
    a = f >= Off.z ? 2 : (f >= Off.y ? 1 : 0);
    int3 d = FaceDim(a);
    int r = f - Off[a];
    c.x = r % d.x;
    r /= d.x;
    c.y = r % d.y;
    c.z = r / d.y;
}

// Open part of a face for the water: 0 on the box's walls (the four sides and the floor), 1 elsewhere.
// The top of the box is open air.
float FaceOpen(int a, int3 c)
{
    int along = c[a];
    if (along == 0) return 0;
    if (along == N[a] && a != 1) return 0;
    return 1;
}

// The trilinear stencil of a point s (in the face grid of one axis): corner o of 8.
void Corner(int o, float3 f, out int3 oc, out float3 w3, out float3 sgn)
{
    oc = int3(o & 1, (o >> 1) & 1, o >> 2);
    w3 = oc != 0 ? f : 1 - f;
    sgn = oc != 0 ? 1 : -1;
}

// Sort key of a cell: its tile of 4 x 4 x 4 cells, then the cell inside the tile, so a tile's particles are one range.
int CellKey(int3 c)
{
    int3 t = c >> 2;
    int3 l = c & 3;
    return (t.x + Tiles.x * (t.y + Tiles.y * t.z)) * 64 + l.x + 4 * (l.y + 4 * l.z);
}
int ParticleKey(float3 x) { return CellKey(clamp((int3)floor(x), 0, N - 1)); }

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_P2G)
// Particles to grid: fixed-point sums of weight x (velocity + affine part) and of weight, and particles per cell.
StructuredBuffer<Particle> Particles : register(t0);
RWStructuredBuffer<int> Mom : register(u0);
RWStructuredBuffer<int> Wt : register(u1);
RWStructuredBuffer<int> Count : register(u2);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    Particle p = Particles[id.x];
    float3 x = p.Pos.xyz;
    InterlockedAdd(Count[CellIndex(clamp((int3)floor(x), 0, N - 1))], 1);
    float3 C[3] = { p.Cx.xyz, p.Cy.xyz, p.Cz.xyz };
    [unroll] for (int a = 0; a < 3; a++)
    {
        float3 s = x - 0.5 + 0.5 * (float3)E[a];
        int3 b = (int3)floor(s);
        float3 f = s - b;
        [unroll] for (int o = 0; o < 8; o++)
        {
            int3 oc; float3 w3, sgn;
            Corner(o, f, oc, w3, sgn);
            int3 c = b + oc;
            if (!FaceInside(a, c)) continue;
            float w = w3.x * w3.y * w3.z;
            float m = w * (p.Vel[a] + dot(C[a], ((float3)oc - f) * Dx));
            int fi = FaceIndex(a, c);
            InterlockedAdd(Mom[fi], (int)round(m * MOM_SCALE));
            InterlockedAdd(Wt[fi], (int)round(w * W_SCALE));
        }
    }
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_NORMALIZE)
// Face velocity = momentum / weight; gravity; walls. Valid = the face got particles (or is a wall).
StructuredBuffer<int> Mom : register(t0);
StructuredBuffer<int> Wt : register(t1);
RWStructuredBuffer<float> Vel : register(u0);
RWStructuredBuffer<int> Valid : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int f = id.x;
    if (f >= NumFaces) return;
    int a; int3 c;
    DecodeFace(f, a, c);
    float w = Wt[f] / W_SCALE;
    float v = 0;
    int ok = 0;
    if (w > 1e-5)
    {
        v = Mom[f] / MOM_SCALE / w;
        ok = 1;
        if (a == 1) v -= Gravity * Dt;
    }
    if (FaceOpen(a, c) == 0) { v = 0; ok = 1; }
    Vel[f] = v;
    Valid[f] = ok;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_DIVERGENCE)
// Divergence of each water cell (air cells: 0). Not RESIDUAL: also the density fix, and the pressure of air cells set
// to 0 (water cells keep last step's pressure as the solver's start). RESIDUAL: the divergence left after the solve.
StructuredBuffer<float> Vel : register(t0);
StructuredBuffer<int> Count : register(t1);
RWStructuredBuffer<float> Div : register(u0);
#if !defined(RESIDUAL)
RWStructuredBuffer<float> P : register(u1);
#endif

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumCells()) return;
    int n = Count[i];
    if (n == 0)
    {
        Div[i] = 0;
#if !defined(RESIDUAL)
        P[i] = 0;
#endif
        return;
    }
    int3 c = DecodeCell(i);
    float d = 0;
    [unroll] for (int a = 0; a < 3; a++)
        d += FaceOpen(a, c + E[a]) * Vel[FaceIndex(a, c + E[a])] - FaceOpen(a, c) * Vel[FaceIndex(a, c)];
    d /= Dx;
#if !defined(RESIDUAL)
    if (DensityFix > 0) d -= DensityFix * max(0, n / PPC - 1) / Dt;
#endif
    Div[i] = d;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_JACOBI) || defined(K_SOR)
// One pressure iteration. Jacobi: Pin -> Pout. SOR: red-black Gauss-Seidel in place, cells of parity PARITY only.
StructuredBuffer<float> Div : register(t0);
StructuredBuffer<int> Count : register(t1);
#if defined(K_JACOBI)
StructuredBuffer<float> Pin : register(t2);
RWStructuredBuffer<float> Pout : register(u0);
#define PREAD(j) Pin[j]
#else
RWStructuredBuffer<float> Pout : register(u0);
#define PREAD(j) Pout[j]
#endif

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumCells()) return;
    int3 c = DecodeCell(i);
#if defined(K_SOR)
    if (((c.x + c.y + c.z) & 1) != PARITY) return;
#endif
    if (Count[i] == 0) { Pout[i] = 0; return; }
    float sumA = 0, sumP = 0;
    [unroll] for (int a = 0; a < 3; a++)
    {
        [unroll] for (int side = 0; side < 2; side++)
        {
            int3 fc = c + side * E[a];
            float A = FaceOpen(a, fc);
            if (A <= 0) continue;
            sumA += A;
            int3 nb = side ? c + E[a] : c - E[a];
            if (!CellInside(nb)) continue;
            int j = CellIndex(nb);
            if (Count[j] > 0) sumP += A * PREAD(j);
        }
    }
    float q = (sumP - Dx * Dx * Div[i]) / max(sumA, 1e-6);
#if defined(K_SOR)
    q = lerp(Pout[i], q, Omega);
#endif
    Pout[i] = q;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_GRADIENT)
// Subtract the pressure gradient on every face next to water; faces between two air cells become invalid.
StructuredBuffer<float> P : register(t0);
StructuredBuffer<int> Count : register(t1);
RWStructuredBuffer<float> Vel : register(u0);
RWStructuredBuffer<int> Valid : register(u1);

int CountAt(int3 c) { return CellInside(c) ? Count[CellIndex(clamp(c, 0, N - 1))] : 0; }

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int f = id.x;
    if (f >= NumFaces) return;
    int a; int3 c;
    DecodeFace(f, a, c);
    if (FaceOpen(a, c) == 0) { Vel[f] = 0; Valid[f] = 1; return; }
    int3 lo = c - E[a];
    bool lf = CountAt(lo) > 0;
    bool hf = CountAt(c) > 0;
    if (lf || hf)
    {
        float pl = lf ? P[CellIndex(clamp(lo, 0, N - 1))] : 0;
        float ph = hf ? P[CellIndex(clamp(c, 0, N - 1))] : 0;
        Vel[f] -= (ph - pl) / Dx;
        Valid[f] = 1;
    }
    else Valid[f] = 0;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_EXTRAP)
// One layer of velocity extrapolation: an invalid face takes the mean of its valid neighbours along the same axis.
StructuredBuffer<float> VelIn : register(t0);
StructuredBuffer<int> ValidIn : register(t1);
RWStructuredBuffer<float> VelOut : register(u0);
RWStructuredBuffer<int> ValidOut : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int f = id.x;
    if (f >= NumFaces) return;
    if (ValidIn[f]) { VelOut[f] = VelIn[f]; ValidOut[f] = 1; return; }
    int a; int3 c;
    DecodeFace(f, a, c);
    float s = 0;
    int n = 0;
    [unroll] for (int b = 0; b < 3; b++)
    {
        [unroll] for (int side = 0; side < 2; side++)
        {
            int3 nc = side ? c + E[b] : c - E[b];
            if (!FaceInside(a, nc)) continue;
            int j = FaceIndex(a, nc);
            if (ValidIn[j]) { s += VelIn[j]; n++; }
        }
    }
    VelOut[f] = n > 0 ? s / n : 0;
    ValidOut[f] = n > 0 ? 1 : 0;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_G2P)
// Grid to particles (APIC): velocity and affine rows from the faces, then move the particle; the walls stop it.
StructuredBuffer<float> Vel : register(t0);
RWStructuredBuffer<Particle> Particles : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    Particle p = Particles[id.x];
    float3 x = p.Pos.xyz;
    float3 v = 0;
    float3 C[3];
    [unroll] for (int a = 0; a < 3; a++)
    {
        float3 s = x - 0.5 + 0.5 * (float3)E[a];
        int3 b = (int3)floor(s);
        float3 f = s - b;
        float va = 0;
        float3 ca = 0;
        [unroll] for (int o = 0; o < 8; o++)
        {
            int3 oc; float3 w3, sgn;
            Corner(o, f, oc, w3, sgn);
            int3 c = b + oc;
            if (!FaceInside(a, c)) continue;
            float u = Vel[FaceIndex(a, c)];
            va += w3.x * w3.y * w3.z * u;
            ca += sgn * float3(w3.y * w3.z, w3.x * w3.z, w3.x * w3.y) * u;
        }
        v[a] = va;
        C[a] = ca / Dx;
    }
    x += v * Dt / Dx;
    const float eps = 1e-3;
    float3 lo = eps, hi = (float3)N - eps;
    if (x.x < lo.x) { x.x = lo.x; v.x = max(v.x, 0); }
    if (x.x > hi.x) { x.x = hi.x; v.x = min(v.x, 0); }
    if (x.y < lo.y) { x.y = lo.y; v.y = max(v.y, 0); }
    if (x.y > hi.y) { x.y = hi.y; v.y = min(v.y, 0); }
    if (x.z < lo.z) { x.z = lo.z; v.z = max(v.z, 0); }
    if (x.z > hi.z) { x.z = hi.z; v.z = min(v.z, 0); }
    p.Pos.xyz = x;
    p.Vel.xyz = v;
    p.Cx.xyz = C[0];
    p.Cy.xyz = C[1];
    p.Cz.xyz = C[2];
    Particles[id.x] = p;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
// Counting sort of the particles by key (tile, then cell): count, scan in three passes, scatter.

#if defined(K_SORTCOUNT)
StructuredBuffer<Particle> Particles : register(t0);
RWStructuredBuffer<int> KeyCount : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    InterlockedAdd(KeyCount[ParticleKey(Particles[id.x].Pos.xyz)], 1);
}
#endif

#if defined(K_SCAN1) || defined(K_SCAN2)
// Exclusive scan of 1024 values per group. SCAN1: the key counts -> key starts within each block of 1024, and each
// block's total. SCAN2: one group, the block totals -> block starts.
StructuredBuffer<int> In : register(t0);
RWStructuredBuffer<int> Out : register(u0);
#if defined(K_SCAN1)
RWStructuredBuffer<int> BlockSum : register(u1);
#endif
groupshared int sScan[1024];

[numthreads(1024, 1, 1)]
void __compute_shader(uint3 gid : SV_GroupID, uint gi : SV_GroupIndex)
{
#if defined(K_SCAN1)
    int count = NumKeys;
#else
    int count = (NumKeys + 1023) / 1024;
#endif
    int i = gid.x * 1024 + gi;
    int v = i < count ? In[i] : 0;
    sScan[gi] = v;
    GroupMemoryBarrierWithGroupSync();
    [unroll] for (uint offset = 1; offset < 1024; offset <<= 1)
    {
        int x = sScan[gi];
        if (gi >= offset) x += sScan[gi - offset];
        GroupMemoryBarrierWithGroupSync();
        sScan[gi] = x;
        GroupMemoryBarrierWithGroupSync();
    }
    if (i < count) Out[i] = sScan[gi] - v;
#if defined(K_SCAN1)
    if (gi == 1023) BlockSum[gid.x] = sScan[1023];
#endif
}
#endif

#if defined(K_SCAN3)
StructuredBuffer<int> BlockStart : register(t0);
RWStructuredBuffer<int> KeyStart : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumKeys) return;
    KeyStart[id.x] += BlockStart[id.x / 1024];
}
#endif

#if defined(K_SCATTER)
StructuredBuffer<Particle> Particles : register(t0);
StructuredBuffer<int> KeyStart : register(t1);
RWStructuredBuffer<int> Cursor : register(u0);
RWStructuredBuffer<Particle> Sorted : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    Particle p = Particles[id.x];
    int key = ParticleKey(p.Pos.xyz);
    int slot;
    InterlockedAdd(Cursor[key], 1, slot);
    Sorted[KeyStart[key] + slot] = p;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_P2G_TILE)
// Particles to grid by tiles: one group per tile of 4 x 4 x 4 cells takes the tile's particles (the range the last
// sort gave it) and adds them up in group-shared memory over the faces they can reach (the tile and a 1-face apron),
// then adds those sums to the grid: one global atomic per face per tile instead of 8 per particle. A particle that has
// drifted out of its tile since the sort adds what falls outside the window straight to the grid.
StructuredBuffer<Particle> Particles : register(t0);
StructuredBuffer<int> KeyStart : register(t1);
RWStructuredBuffer<int> Mom : register(u0);
RWStructuredBuffer<int> Wt : register(u1);
RWStructuredBuffer<int> Count : register(u2);

static const int3 WLow[3] = { int3(0, -1, -1), int3(-1, 0, -1), int3(-1, -1, 0) };
static const int3 WDim[3] = { int3(5, 6, 6), int3(6, 5, 6), int3(6, 6, 5) };
static const int WBase[3] = { 0, 180, 360 };
#define WSIZE 540
groupshared int sMom[WSIZE];
groupshared int sW[WSIZE];

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 gid : SV_GroupID, uint gi : SV_GroupIndex)
{
    int tile = gid.x;
    int3 t;
    t.x = tile % Tiles.x;
    int r = tile / Tiles.x;
    t.y = r % Tiles.y;
    t.z = r / Tiles.y;
    int3 origin = t * 4;
    for (int i = gi; i < WSIZE; i += GROUP) { sMom[i] = 0; sW[i] = 0; }
    GroupMemoryBarrierWithGroupSync();

    int start = KeyStart[tile * 64];
    int end = tile + 1 < NumTiles ? KeyStart[(tile + 1) * 64] : NumParticles;
    for (int pi = start + (int)gi; pi < end; pi += GROUP)
    {
        Particle p = Particles[pi];
        float3 x = p.Pos.xyz;
        InterlockedAdd(Count[CellIndex(clamp((int3)floor(x), 0, N - 1))], 1);
        float3 C[3] = { p.Cx.xyz, p.Cy.xyz, p.Cz.xyz };
        [unroll] for (int a = 0; a < 3; a++)
        {
            float3 s = x - 0.5 + 0.5 * (float3)E[a];
            int3 b = (int3)floor(s);
            float3 f = s - b;
            [unroll] for (int o = 0; o < 8; o++)
            {
                int3 oc; float3 w3, sgn;
                Corner(o, f, oc, w3, sgn);
                int3 c = b + oc;
                float w = w3.x * w3.y * w3.z;
                int mi = (int)round(w * (p.Vel[a] + dot(C[a], ((float3)oc - f) * Dx)) * MOM_SCALE);
                int wi = (int)round(w * W_SCALE);
                int3 l = c - origin - WLow[a];
                if (all(l >= 0) && all(l < WDim[a]))
                {
                    int li = WBase[a] + l.x + WDim[a].x * (l.y + WDim[a].y * l.z);
                    InterlockedAdd(sMom[li], mi);
                    InterlockedAdd(sW[li], wi);
                }
                else if (FaceInside(a, c))
                {
                    int fi = FaceIndex(a, c);
                    InterlockedAdd(Mom[fi], mi);
                    InterlockedAdd(Wt[fi], wi);
                }
            }
        }
    }
    GroupMemoryBarrierWithGroupSync();

    for (int j = gi; j < WSIZE; j += GROUP)
    {
        int w = sW[j];
        if (w == 0) continue;
        int a = j >= WBase[2] ? 2 : (j >= WBase[1] ? 1 : 0);
        int li = j - WBase[a];
        int3 d = WDim[a];
        int3 l;
        l.x = li % d.x;
        li /= d.x;
        l.y = li % d.y;
        l.z = li / d.y;
        int3 c = origin + WLow[a] + l;
        if (!FaceInside(a, c)) continue;
        int fi = FaceIndex(a, c);
        InterlockedAdd(Mom[fi], sMom[j]);
        InterlockedAdd(Wt[fi], w);
    }
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_TEST)
// P1: a timed test dispatch that writes i * 2 + 1.
RWStructuredBuffer<int> Out : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x < NumParticles) Out[id.x] = (int)id.x * 2 + 1;
}
#endif
