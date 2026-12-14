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
    float RestY;        // the calm sea's level outside the box (cells), for open sides and floor (P4)
    int NumKeys;        // sort keys: NumTiles x 64 (tiles of 4 x 4 x 4 cells)
    int NumTiles;
    int3 Tiles;         // tiles along x, y, z: ceil(N / 4)
    int Frame;          // step counter (random seeds)
    int Boundary;       // bit 1: the four sides are open sea; bit 2: the floor is open (deep water below); else walls
    int SpongeCells;    // open sides: width of the band that damps velocities and is refilled with calm water
    float SpongeRate;   // 1/s at the box's edge, falling to 0 across the band
    float SimPad;
};

#define OPEN_SIDES 1
#define OPEN_FLOOR 2

// NumParticles is the pool's size (P4): a particle is alive when Pos.w is 1. Particles that leave the box die; the
// sort packs the living ones at the front; refilling the open sides revives slots after them.
struct Particle
{
    float4 Pos;   // xyz: cell units; w: 1 alive, 0 dead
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

// The box's walls: the four sides and the floor are closed unless Boundary opens them; the top is open air.
bool OnWall(int a, int3 c)
{
    int along = c[a];
    if (a == 1) return along == 0 && (Boundary & OPEN_FLOOR) == 0;
    return (along == 0 || along == N[a]) && (Boundary & OPEN_SIDES) == 0;
}

// Pressure (q = p dt / rho) of a cell outside the box behind an open side or floor: the calm sea at rest,
// hydrostatic below RestY, air above it and above the box's top. Inside the box the pressure is 0 at the centre of
// the first air cell, half a cell above the top water cell, so a calm column filled to RestY has its pressure measured
// from RestY + 0.5: the sea outside must use the same, or water drains out until the top layer of cells empties
// (seen in P4: the level fell by about a cell).
float GhostQ(int3 c)
{
    if (c.y >= N.y) return 0;
    float depth = RestY - c.y;   // (RestY + 0.5) - (c.y + 0.5)
    return depth > 0 ? Dt * Gravity * depth * Dx : 0;
}

// Distance in cells from a point to the nearest open side or open floor (large when everything is closed).
float OpenDistance(float3 x)
{
    float d = 1e9;
    if (Boundary & OPEN_SIDES) d = min(min(x.x, N.x - x.x), min(x.z, N.z - x.z));
    if (Boundary & OPEN_FLOOR) d = min(d, x.y);
    return d;
}

uint Hash(uint x)
{
    x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16;
    return x;
}
float Rand(uint seed) { return (Hash(seed) & 0xffffff) / 16777216.0; }

// The hull (P3): a union of boxes and wedges in the hull's frame (x forward, y up, z to starboard), placed at HullPos
// (m, box coordinates) and turned by HullYaw about y (forward = (cos, 0, sin)). A wedge is a box with its
// bottom-front half cut off along the diagonal: a bow slope. The water never pushes the hull.
#define MAX_PRIMS 16
cbuffer Hull : register(b1)
{
    float3 HullPos;
    float HullYaw;
    float3 HullVel;     // m/s
    float HullYawRate;  // rad/s
    int NumPrims;
    int3 HullPad;
    float4 PrimA[MAX_PRIMS];   // xyz: centre in the hull frame (m); w: 0 box, 1 wedge
    float4 PrimB[MAX_PRIMS];   // xyz: half size (m)
    float4 BoxMove;            // P4, K_TRANSFORM: x' = R x + t in cells; xy = (cos, sin) of R about y, zw = t (x, z)
};

float SdBox(float3 p, float3 h)
{
    float3 q = abs(p) - h;
    return length(max(q, 0)) + min(max(q.x, max(q.y, q.z)), 0);
}

// Signed distance to the hull (m), negative inside; pm in metres, box coordinates.
float HullSdf(float3 pm)
{
    float3 d = pm - HullPos;
    float cs = cos(HullYaw), sn = sin(HullYaw);
    float3 l = float3(cs * d.x + sn * d.z, d.y, -sn * d.x + cs * d.z);
    float s = 1e9;
    for (int i = 0; i < NumPrims; i++)
    {
        float3 q = l - PrimA[i].xyz;
        float3 h = PrimB[i].xyz;
        float sd = SdBox(q, h);
        if (PrimA[i].w > 0.5) sd = max(sd, dot(q, normalize(float3(h.y, -h.x, 0))));
        s = min(s, sd);
    }
    return s;
}

// The hull's velocity at a point (m/s).
float3 HullVelAt(float3 pm)
{
    float3 r = pm - HullPos;
    return HullVel + HullYawRate * float3(-r.z, 0, r.x);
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
    if (p.Pos.w == 0) return;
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
#if defined(K_FLUIDMARK)
// Which cells are water (P3). A cell with particles is water; so is an empty cell whose neighbours are mostly water
// (at least 5 of its 6 sides water or closed, at least 3 of them water). Particles drift apart as the water moves and
// leave empty cells deep in the water; treated as air (pressure 0) they act as bubbles the water rushes into.
// The kernels after this one read this flag where they read "Count", so the name stays.
StructuredBuffer<int> Count : register(t0);
StructuredBuffer<float> Open : register(t1);
RWStructuredBuffer<int> Fluid : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumCells()) return;
    if (Count[i] > 0) { Fluid[i] = 1; return; }
    int3 c = DecodeCell(i);
    int water = 0, closed = 0;
    [unroll] for (int a = 0; a < 3; a++)
    {
        [unroll] for (int side = 0; side < 2; side++)
        {
            if (Open[FaceIndex(a, c + side * E[a])] <= 0) { closed++; continue; }
            int3 nb = side ? c + E[a] : c - E[a];
            if (CellInside(nb)) { if (Count[CellIndex(clamp(nb, 0, N - 1))] > 0) water++; }
            else if (GhostQ(nb) > 0) water++;
        }
    }
    Fluid[i] = (water + closed >= 5 && water >= 3) ? 1 : 0;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_NORMALIZE)
// Face velocity = momentum / weight; gravity; closed faces (walls, the hull) take the solid's velocity.
// Valid = the face got particles (or is closed).
StructuredBuffer<int> Mom : register(t0);
StructuredBuffer<int> Wt : register(t1);
StructuredBuffer<float> Open : register(t2);
StructuredBuffer<float> SolidVel : register(t3);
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
    if (Open[f] <= 0) { v = SolidVel[f]; ok = 1; }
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
StructuredBuffer<float> Open : register(t2);
StructuredBuffer<float> SolidVel : register(t3);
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
    float sumA = 0;
    [unroll] for (int a = 0; a < 3; a++)
    {
        // Each face carries water through its open part and the solid's velocity through its closed part.
        int hi = FaceIndex(a, c + E[a]), lo = FaceIndex(a, c);
        float ah = Open[hi], al = Open[lo];
        d += ah * Vel[hi] + (1 - ah) * SolidVel[hi] - al * Vel[lo] - (1 - al) * SolidVel[lo];
        sumA += ah + al;
    }
    d /= Dx;
    if (sumA <= 0) d = 0;
    Div[i] = d;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_JACOBI) || defined(K_SOR)
// One pressure iteration. Jacobi: Pin -> Pout. SOR: red-black Gauss-Seidel in place, cells of parity PARITY only.
StructuredBuffer<float> Div : register(t0);
StructuredBuffer<int> Count : register(t1);
StructuredBuffer<float> Open : register(t2);
#if defined(K_JACOBI)
StructuredBuffer<float> Pin : register(t3);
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
            float A = Open[FaceIndex(a, fc)];
            if (A <= 0) continue;
            sumA += A;
            int3 nb = side ? c + E[a] : c - E[a];
            if (!CellInside(nb)) { sumP += A * GhostQ(nb); continue; }   // 0 above the box; the calm sea elsewhere
            int j = CellIndex(nb);
            if (Count[j] > 0) sumP += A * PREAD(j);
        }
    }
    if (sumA <= 0) { Pout[i] = 0; return; }   // a cell closed on every side (inside the hull)
    float q = (sumP - Dx * Dx * Div[i]) / sumA;
#if defined(K_SOR)
    q = lerp(Pout[i], q, Omega);
#endif
    Pout[i] = q;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_GRADIENT)
// Subtract the pressure gradient on every face next to water; faces between two air cells become invalid; closed
// faces take the solid's velocity.
StructuredBuffer<float> P : register(t0);
StructuredBuffer<int> Count : register(t1);
StructuredBuffer<float> Open : register(t2);
StructuredBuffer<float> SolidVel : register(t3);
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
    if (Open[f] <= 0) { Vel[f] = SolidVel[f]; Valid[f] = 1; return; }
    int3 lo = c - E[a];
    // A cell outside the box (behind an open side or floor, or above it) is the calm sea or air: GhostQ.
    float gl = CellInside(lo) ? 0 : GhostQ(lo), gh = CellInside(c) ? 0 : GhostQ(c);
    bool lf = CountAt(lo) > 0 || gl > 0;
    bool hf = CountAt(c) > 0 || gh > 0;
    if (lf || hf)
    {
        float pl = CellInside(lo) ? (lf ? P[CellIndex(clamp(lo, 0, N - 1))] : 0) : gl;
        float ph = CellInside(c) ? (hf ? P[CellIndex(clamp(c, 0, N - 1))] : 0) : gh;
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
#if defined(K_SOLID)
// Each face's open part (outside the walls and the hull, from 4 x 4 samples of the hull's distance over the face) and
// the solid's velocity across it (Batty et al. 2007: fractional face areas, so a hull moving by part of a cell
// changes the faces smoothly instead of switching whole cells).
RWStructuredBuffer<float> Open : register(u0);
RWStructuredBuffer<float> SolidVel : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int f = id.x;
    if (f >= NumFaces) return;
    int a; int3 c;
    DecodeFace(f, a, c);
    if (OnWall(a, c)) { Open[f] = 0; SolidVel[f] = 0; return; }
    float3 ea = (float3)E[a];
    float3 centre = ((float3)c + 0.5 * (1 - ea)) * Dx;
    float open = 1;
    if (NumPrims > 0 && HullSdf(centre) < Dx)
    {
        float3 t1 = (float3)E[(a + 1) % 3], t2 = (float3)E[(a + 2) % 3];
        int outside = 0;
        [unroll] for (int i = 0; i < 4; i++)
            [unroll] for (int j = 0; j < 4; j++)
                if (HullSdf(centre + (((i + 0.5) / 4 - 0.5) * t1 + ((j + 0.5) / 4 - 0.5) * t2) * Dx) > 0) outside++;
        open = outside / 16.0;
    }
    Open[f] = open;
    SolidVel[f] = open < 1 ? dot(HullVelAt(centre), ea) : 0;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_G2P)
// Grid to particles (APIC): velocity and affine rows from the faces, then move the particle; the walls stop it.
// P4: in the band along open sides (and an open floor) velocities are damped (a sponge, so waves leave instead of
// coming back); a particle that leaves the box through an open side or floor dies (counted in Counter[3]).
StructuredBuffer<float> Vel : register(t0);
RWStructuredBuffer<Particle> Particles : register(u0);
RWStructuredBuffer<int> Counter : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    Particle p = Particles[id.x];
    if (p.Pos.w == 0) return;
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
    float band = OpenDistance(x);
    if (band < SpongeCells)
    {
        float k = 1 - band / SpongeCells;
        float keep = 1 / (1 + SpongeRate * Dt * k * k);
        v *= keep;
        [unroll] for (int a2 = 0; a2 < 3; a2++) C[a2] *= keep;
    }
    x += v * Dt / Dx;
    if (NumPrims > 0)
    {
        // Out of the hull: to a tenth of a cell outside it, and no velocity into it relative to the hull.
        float3 pm = x * Dx;
        float margin = 0.1 * Dx;
        float phi = HullSdf(pm);
        if (phi < margin)
        {
            float e = 0.05 * Dx;
            float3 g = float3(HullSdf(pm + float3(e, 0, 0)) - HullSdf(pm - float3(e, 0, 0)),
                              HullSdf(pm + float3(0, e, 0)) - HullSdf(pm - float3(0, e, 0)),
                              HullSdf(pm + float3(0, 0, e)) - HullSdf(pm - float3(0, 0, e)));
            float3 n = g / max(length(g), 1e-6);
            x += n * (margin - phi) / Dx;
            float vn = dot(v - HullVelAt(pm), n);
            if (vn < 0) v -= vn * n;
        }
    }
    const float eps = 1e-3;
    float3 lo = eps, hi = (float3)N - eps;
    bool sides = (Boundary & OPEN_SIDES) != 0, floorOpen = (Boundary & OPEN_FLOOR) != 0;
    if ((sides && (x.x < 0 || x.x >= N.x || x.z < 0 || x.z >= N.z)) || (floorOpen && x.y < 0))
    {
        Particles[id.x].Pos.w = 0;   // left the box
        InterlockedAdd(Counter[3], 1);
        return;
    }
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
    float4 pos = Particles[id.x].Pos;
    if (pos.w == 0) return;
    InterlockedAdd(KeyCount[ParticleKey(pos.xyz)], 1);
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
    if (p.Pos.w == 0) return;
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
        if (p.Pos.w == 0) continue;   // the last tile's range runs to the pool's end, over the dead slots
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
// P4: the particle pool. After the scatter, SORTTOTAL writes the number of living particles (Counter[0]) and clears
// the refill count (Counter[1]); MARKTAIL marks the slots after them dead.

#if defined(K_SORTTOTAL)
StructuredBuffer<int> KeyStart : register(t0);
StructuredBuffer<int> KeyCount : register(t1);
RWStructuredBuffer<int> Counter : register(u0);

[numthreads(1, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    Counter[0] = KeyStart[NumKeys - 1] + KeyCount[NumKeys - 1];
    Counter[1] = 0;
}
#endif

#if defined(K_MARKTAIL)
RWStructuredBuffer<int> Counter : register(u0);
RWStructuredBuffer<Particle> Sorted : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles || (int)id.x < Counter[0]) return;
    Sorted[id.x].Pos.w = 0;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_TRANSFORM)
// P4: the box has moved and turned with the hull. Each living particle is re-expressed in the new box: position
// x' = R x + t (cells, about y), velocity and the APIC matrix turned by R (C' = R C R^T). The water itself does not
// move: this only changes the frame. Particles now outside an open side die (counted in Counter[2]).
RWStructuredBuffer<Particle> Particles : register(u0);
RWStructuredBuffer<int> Counter : register(u1);

float3 Turn(float3 v, float c, float s) { return float3(c * v.x - s * v.z, v.y, s * v.x + c * v.z); }

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    Particle p = Particles[id.x];
    if (p.Pos.w == 0) return;
    float c = BoxMove.x, s = BoxMove.y;
    float3 x = Turn(p.Pos.xyz, c, s) + float3(BoxMove.z, 0, BoxMove.w);
    if ((Boundary & OPEN_SIDES) && (x.x < 0 || x.x >= N.x || x.z < 0 || x.z >= N.z))
    {
        Particles[id.x].Pos.w = 0;
        InterlockedAdd(Counter[2], 1);
        return;
    }
    p.Pos.xyz = x;
    p.Vel.xyz = Turn(p.Vel.xyz, c, s);
    // C' = R C R^T: turn the rows' combination, then each row.
    float3 r0 = p.Cx.xyz, r1 = p.Cy.xyz, r2 = p.Cz.xyz;
    float3 m0 = c * r0 - s * r2, m1 = r1, m2 = s * r0 + c * r2;   // R C
    p.Cx.xyz = Turn(m0, c, s);                                    // (R C) R^T, row by row
    p.Cy.xyz = Turn(m1, c, s);
    p.Cz.xyz = Turn(m2, c, s);
    Particles[id.x] = p;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_SEED)
// P4: refill the band along open sides (and an open floor) with calm water at rest, in slots after the living ones.
// (1) Where the box has just moved into new sea: in each of the cell's 8 sub-cells, one random point; if that point
//     was outside the box before this step's move (K_TRANSFORM, BoxMove), a particle goes there. That fills the new
//     volume at exactly PPC per cell whatever the move. Topping up whole cells instead, as first built, spread the
//     new particles over the part of the cell that still held old ones and packed the water entering the box to
//     about 9.5 per cell (the water then took less room: the level fell, the pool filled).
// (2) Elsewhere in the band, a cell below the calm level holding under half its particles (water drawn in through a
//     side, or a trough reaching the band) is filled up to PPC.
StructuredBuffer<int> Count : register(t0);
RWStructuredBuffer<int> Counter : register(u0);
RWStructuredBuffer<Particle> Particles : register(u1);

bool WasOutside(float3 p)
{
    float c = BoxMove.x, s = BoxMove.y;
    float2 q = p.xz - BoxMove.zw;
    float2 old = float2(c * q.x + s * q.y, -s * q.x + c * q.y);   // R^-1 (p - t)
    return old.x < 0 || old.x >= N.x || old.y < 0 || old.y >= N.z;
}

void Spawn(int slot, float3 pos)
{
    Particle p;
    p.Pos = float4(pos, 1);
    p.Vel = 0;
    p.Cx = 0;
    p.Cy = 0;
    p.Cz = 0;
    Particles[slot] = p;
}

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumCells()) return;
    int3 c = DecodeCell(i);
    float3 centre = (float3)c + 0.5;
    if (OpenDistance(centre) >= SpongeCells) return;
    if (c.y >= RestY) return;
    if (NumPrims > 0 && HullSdf(centre * Dx) < Dx) return;

    // (1) New sea: one candidate point per sub-cell, kept if it was outside the old box and under the calm level.
    float3 pts[8];
    int n = 0;
    bool moved = false;
    [unroll] for (int k = 0; k < 8; k++)
    {
        uint seed = (uint)(i * 8 + k) * 3u + (uint)Frame * 2654435761u;
        float3 p = (float3)c + 0.5 * float3(k & 1, (k >> 1) & 1, k >> 2) + 0.5 * float3(Rand(seed), Rand(seed + 1), Rand(seed + 2));
        if (WasOutside((float3)c + 0.25 + 0.5 * float3(k & 1, (k >> 1) & 1, k >> 2))) moved = true;
        if (WasOutside(p) && p.y < RestY) pts[n++] = p;
    }
    if (n > 0)
    {
        int first;
        InterlockedAdd(Counter[1], n, first);
        for (int m = 0; m < n; m++)
        {
            int slot = Counter[0] + first + m;
            if (slot >= NumParticles) return;
            Spawn(slot, pts[m]);
        }
    }
    if (moved || n > 0) return;   // a cell the box moved into is (1)'s, not (2)'s

    // (2) Under half full.
    float below = saturate(RestY - c.y);
    int target = (int)round(PPC * below);
    if (Count[i] * 2 >= target) return;
    int want = target - Count[i];
    int first2;
    InterlockedAdd(Counter[1], want, first2);
    for (int m2 = 0; m2 < want; m2++)
    {
        int slot = Counter[0] + first2 + m2;
        if (slot >= NumParticles) return;
        uint seed = (uint)(i * 16 + m2) * 3u + (uint)Frame * 2246822519u + 7u;
        Spawn(slot, float3(c.x + Rand(seed), c.y + Rand(seed + 1) * below, c.z + Rand(seed + 2)));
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
