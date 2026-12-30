// Hull water (M8): APIC water on a staggered (MAC) grid, in a box that follows a hull.
// docs/milestones/m8-hull-water.md; how each kernel came about: interaction-volumes-prototype.md, steps P2 on.
//
// One file, one kernel per define (K_...), entry __compute_shader, cs_5_0, compiled by MyComputeShaders.Create
// (Render/HullFluid.cs) and by the prototype (tools/fluidbox), which passes its own registers for the two buffers.
#ifndef SIM_REG
#define SIM_REG b11
#define HULL_REG b12
#endif
//
// Units: particle positions are in cell units inside the box (cell (i,j,k) spans [i,i+1) x [j,j+1) x [k,k+1)),
// y is up; velocities in m/s; APIC affine rows in 1/s.
// Faces: the three velocity components live one after the other in one array. The axis-a face (i,j,k) is at
// Off[a] + i + D.x (j + D.y k), D = N + e_a, and sits at (i,j,k) + 0.5 (1 - e_a): the low face of cell (i,j,k).
// Pressure: q = p dt / rho, so a face's velocity changes by -(q_hi - q_lo) / Dx.
// No float atomics in cs_5_0: particles go to the grid as fixed-point integer sums (MOM_SCALE, W_SCALE).

cbuffer Sim : register(SIM_REG)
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
    float BandY;        // P6 narrow band: particles live only at y >= BandY (cells); below it the grid alone (-1e9: off)
    int MovePending;    // P6: this step's box move (BoxMove) is not yet applied to the stored particles
    int CullAbove;      // P6: the sort keeps at most this many particles per cell (0: no cull)
    int LooseCount;     // P6: particles refilled since the last sort, taken by the atomic pass (K_P2G LOOSE)
    int SeedLimit;      // P6: the refill appends at most this many particles after the last sort's living ones
    float4 AccMove;     // P6: the box's moves since the last sort, composed (cos, sin, tx, tz): moves the tile windows
    // P5: white water (secondary particles, K_WHITE*, K_DIFFUSE).
    int NumDiffuse;     // the secondary particles' ring pool (a power of two)
    int3 WhitePad;
    float4 WhiteK;      // new secondary particles per water particle and second: trapped air, crest, detached; spread (x |v|)
    float4 WhiteTauA;   // Ihmsen's clamps: trapped air min, max; crest min, max
    float4 WhiteTauB;   // kinetic energy min, max (J/kg); life min, max (s)
    float4 WhiteMisc;   // spray's terminal speed in air (m/s); bubble rise (m/s); bubble drag (1/s); ageing of spray and bubbles
    float4 WhitePhi;    // water fraction under which a secondary particle is spray, over which a bubble; unused x2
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

// How a particle is stored (P6). PFMT 80: the struct above as it is. PFMT 48: position and alive flag, velocity, and
// the APIC matrix in half floats (f32tof16). Kernels read and write PStore through Unpack / Pack; POS_OF reads only
// the first 16 bytes (position and alive flag); KILL marks a slot dead.
#ifndef PFMT
#define PFMT 80
#endif
#if PFMT == 80
struct PStore { float4 Pos; float4 Vel; float4 Cx; float4 Cy; float4 Cz; };
#define POS_OF(buf, i) (buf[i].Pos)
#define KILL(buf, i) buf[i].Pos.w = 0
Particle Unpack(PStore s)
{
    Particle p;
    p.Pos = s.Pos; p.Vel = s.Vel; p.Cx = s.Cx; p.Cy = s.Cy; p.Cz = s.Cz;
    return p;
}
PStore Pack(Particle p)
{
    PStore s;
    s.Pos = p.Pos; s.Vel = p.Vel; s.Cx = p.Cx; s.Cy = p.Cy; s.Cz = p.Cz;
    return s;
}
#else
struct PStore { uint4 A; uint4 B; uint4 C; };
#define POS_OF(buf, i) asfloat(buf[i].A)
#define KILL(buf, i) buf[i].A.w = 0
uint H2(float a, float b) { return f32tof16(a) | (f32tof16(b) << 16); }
float2 UH2(uint u) { return float2(f16tof32(u & 0xffff), f16tof32(u >> 16)); }
Particle Unpack(PStore s)
{
    Particle p;
    p.Pos = asfloat(s.A);
    p.Vel = float4(asfloat(s.B.xyz), 0);
    float2 c0 = UH2(s.B.w), c1 = UH2(s.C.x), c2 = UH2(s.C.y), c3 = UH2(s.C.z), c4 = UH2(s.C.w);
    p.Cx = float4(c0.x, c0.y, c1.x, 0);
    p.Cy = float4(c1.y, c2.x, c2.y, 0);
    p.Cz = float4(c3.x, c3.y, c4.x, 0);
    return p;
}
PStore Pack(Particle p)
{
    PStore s;
    s.A = asuint(p.Pos);
    s.B = uint4(asuint(p.Vel.xyz), H2(p.Cx.x, p.Cx.y));
    s.C = uint4(H2(p.Cx.z, p.Cy.x), H2(p.Cy.y, p.Cy.z), H2(p.Cz.x, p.Cz.y), H2(p.Cz.z, 0));
    return s;
}
#endif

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

uint Hash(uint x)
{
    x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16;
    return x;
}
float Rand(uint seed) { return (Hash(seed) & 0xffffff) / 16777216.0; }

// The hull (P3): a union of boxes and wedges in the hull's frame (x forward, y up, z to starboard), placed at HullPos
// (m, box coordinates) and turned by HullYaw about y (forward = (cos, 0, sin)). A wedge is a box with its
// bottom-front half cut off along the diagonal: a bow slope. The water never pushes the hull.
#ifdef HULL_FIELD
// In the game the hull is a real ship: a volume of distances (M8 step 3).
#include "HullField.hlsli"
#include "HullRing.hlsli"
#else
#define HULL_STEP 0.05
#define MAX_PRIMS 16
cbuffer Hull : register(HULL_REG)
{
    float3 HullPos;
    float HullYaw;
    float3 HullVel;     // m/s
    float HullYawRate;  // rad/s
    int NumPrims;
    int3 HullPad;
    float4 PrimA[MAX_PRIMS];   // xyz: centre in the hull frame (m); w: 0 box, 1 wedge, 2 prow
    float4 PrimB[MAX_PRIMS];   // xyz: half size (m); w: its own speed up (m/s, P6 swell: used when HullPad.x is 1)
    float4 BoxMove;            // P4, K_TRANSFORM: x' = R x + t in cells; xy = (cos, sin) of R about y, zw = t (x, z)
};
#endif

// Distance in cells from a point to the nearest open side or open floor (large when everything is closed).
float OpenDistance(float3 x)
{
    float d = 1e9;
    if (Boundary & OPEN_SIDES) d = min(min(x.x, N.x - x.x), min(x.z, N.z - x.z));
    if (Boundary & OPEN_FLOOR) d = min(d, x.y);
#ifdef HULL_FIELD
    // What is in a room is no calm sea, however near to the box's sides or floor its ship brings it (a hold that goes down filled itself from here)
    [branch] if (RoomPlane.z > 0) d += all(x * Dx > RoomLow.xyz) && all(x * Dx < RoomHigh.xyz) ? 1e4 : 0;
#endif
    return d;
}

// P4/P6: the box's move this step, x' = R x + t (cells), R about y by (BoxMove.x, BoxMove.y) = (cos, sin).
float3 Turn(float3 v, float c, float s) { return float3(c * v.x - s * v.z, v.y, s * v.x + c * v.z); }
bool OutsideSides(float3 x) { return (Boundary & OPEN_SIDES) && (x.x < 0 || x.x >= N.x || x.z < 0 || x.z >= N.z); }

// P6: the move is applied by the first kernel that writes the particles (the sort's scatter, or grid to particles);
// kernels that read them before that apply it on the fly. Same arithmetic as K_TRANSFORM.
float3 MovedPos(float3 x) { return MovePending ? Turn(x, BoxMove.x, BoxMove.y) + float3(BoxMove.z, 0, BoxMove.w) : x; }
// Its velocity and APIC matrix in axes turned by R.
void TurnFlow(inout Particle p, float c, float s)
{
    p.Vel.xyz = Turn(p.Vel.xyz, c, s);
    // C' = R C R^T: turn the rows' combination, then each row.
    float3 r0 = p.Cx.xyz, r1 = p.Cy.xyz, r2 = p.Cz.xyz;
    float3 m0 = c * r0 - s * r2, m1 = r1, m2 = s * r0 + c * r2;   // R C
    p.Cx.xyz = Turn(m0, c, s);                                    // (R C) R^T, row by row
    p.Cy.xyz = Turn(m1, c, s);
    p.Cz.xyz = Turn(m2, c, s);
}
void MoveParticle(inout Particle p)
{
    if (!MovePending) return;
    p.Pos.xyz = Turn(p.Pos.xyz, BoxMove.x, BoxMove.y) + float3(BoxMove.z, 0, BoxMove.w);
    TurnFlow(p, BoxMove.x, BoxMove.y);
}

#if defined(AROUND) || defined(K_CARRY) || defined(K_CARRYPATCH)
// D26: a new box takes over the water of the one before it (a hold that was blown open, and its ship goes under): K_FILL with AROUND fills
// only the sea where that box was not, K_CARRY brings its water, with WHITE its drops, foam and bubbles, K_CARRYPATCH its heights.
// For these kernels RoomLow says how the old box lies in this one, x' = scale R x + t in cells: (cos, sin) of R about y, t (x, z); RoomHigh: its columns along x
// and z, the scale, t (y).
float3 Carried(float3 x) { return RoomHigh.z * Turn(x, RoomLow.x, RoomLow.y) + float3(RoomLow.z, RoomHigh.w, RoomLow.w); }
float3 CarriedFrom(float3 x) { return Turn((x - float3(RoomLow.z, RoomHigh.w, RoomLow.w)) / RoomHigh.z, RoomLow.x, -RoomLow.y); }
bool WasCovered(float3 old) { return all(old.xz >= 0) && all(old.xz < RoomHigh.xy) && old.y >= 0; }
#endif

#ifndef HULL_FIELD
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
        if (PrimA[i].w > 1.5) sd = max(sd, (q.x * h.z + abs(q.z) * 2 * h.x - h.z * h.x) / length(float2(h.z, 2 * h.x)));   // seen from above, a point ahead
        else if (PrimA[i].w > 0.5) sd = max(sd, dot(q, normalize(float3(h.y, -h.x, 0))));
        s = min(s, sd);
    }
    return s;
}

// The hull's velocity at a point (m/s).
float3 HullVelAt(float3 pm)
{
    float3 r = pm - HullPos;
    float3 v = HullVel + HullYawRate * float3(-r.z, 0, r.x);
    if (HullPad.x)
    {
        // P6: riding a swell, each slice of the hull goes up and down on its own over the flat sea of the box
        float cs = cos(HullYaw), sn = sin(HullYaw), best = 1e9;
        float3 l = float3(cs * r.x + sn * r.z, r.y, -sn * r.x + cs * r.z);
        float up = 0;
        for (int i = 0; i < NumPrims; i++)
        {
            float sd = SdBox(l - PrimA[i].xyz, PrimB[i].xyz);
            if (sd < best) { best = sd; up = PrimB[i].w; }
        }
        v.y += up;
    }
    return v;
}
#endif

// The solid's velocity across a face (P6: computed where it is needed; K_SOLID used to store it every step): the walls
// are still, a face the hull closes in part moves with the hull, an open face 0.
float SolidVelOf(int a, int3 c, float open)
{
    if (open >= 1 || OnWall(a, c)) return 0;
    float3 centre = ((float3)c + 0.5 * (1 - (float3)E[a])) * Dx;
    return dot(HullVelAt(centre), (float3)E[a]);
}

// Grid velocity and APIC affine rows at a point (cells), as grid to particles takes them.
void GridVelocity(StructuredBuffer<float> Vel, float3 x, out float3 v, out float3 C[3])
{
    v = 0;
    [unroll] for (int a = 0; a < 3; a++)
    {
        float3 s = x - 0.5 + 0.5 * (float3)E[a];
        int3 b = (int3)floor(s);
        float3 f = s - b;
        float va = 0;
        float3 ca = 0;
        [unroll] for (int o = 0; o < 8; o++)
        {
            int3 oc = int3(o & 1, (o >> 1) & 1, o >> 2);
            float3 w3 = oc != 0 ? f : 1 - f;
            float3 sgn = oc != 0 ? 1 : -1;
            int3 c = b + oc;
            if (!FaceInside(a, c)) continue;
            float u = Vel[FaceIndex(a, c)];
            va += w3.x * w3.y * w3.z * u;
            ca += sgn * float3(w3.y * w3.z, w3.x * w3.z, w3.x * w3.y) * u;
        }
        v[a] = va;
        C[a] = ca / Dx;
    }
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
// LOOSE (P6): only the particles refilled since the last sort (after its living ones), which no tile range holds.
StructuredBuffer<PStore> Particles : register(t0);
#if defined(LOOSE)
StructuredBuffer<int> Counter : register(t1);
#endif
RWStructuredBuffer<int> Mom : register(u0);
RWStructuredBuffer<int> Wt : register(u1);
RWStructuredBuffer<int> Count : register(u2);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
#if defined(LOOSE)
    if ((int)id.x >= min(Counter[1], LooseCount)) return;
    int pi = Counter[0] + (int)id.x;
#else
    int pi = id.x;
#endif
    if (pi >= NumParticles) return;
    Particle p = Unpack(Particles[pi]);
    if (p.Pos.w == 0) return;
    MoveParticle(p);
    if (OutsideSides(p.Pos.xyz)) return;   // dies in grid to particles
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
// P6 narrow band: every cell under the band (y < BandY) is water; it holds no particles.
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
    if (c.y < BandY) { Fluid[i] = 1; return; }
    int water = 0, closed = 0, air = 0;
    [unroll] for (int a = 0; a < 3; a++)
    {
        [unroll] for (int side = 0; side < 2; side++)
        {
            if (Open[FaceIndex(a, c + side * E[a])] <= 0) { closed++; continue; }
            int3 nb = side ? c + E[a] : c - E[a];
            if (CellInside(nb))
            {
                if (Count[CellIndex(clamp(nb, 0, N - 1))] > 0) water++;
#if defined(ROOF)
                else if (Open[FaceIndex(1, nb + E[1])] >= 1 && nb.y >= BandY) air++;
#endif
            }
            else if (GhostQ(nb) > 0) water++;
        }
    }
#if defined(ROOF)
    // P6: a thin layer under the hull's bottom often holds no particle in some cell. As air, at pressure 0 deep under
    // the sea, it made water shoot in and out again as a jet. No air can be there: the hull is right above it, it lies
    // below the calm level, and no neighbour is open air. In a room that floods there can: under its ceiling, in its hole.
#ifdef HULL_FIELD
    if (RoomPlane.z <= 0)
#endif
    if (Open[FaceIndex(1, c + E[1])] < 1 && c.y + 1 <= RestY && water >= 1 && air == 0) { Fluid[i] = 1; return; }
#endif
    Fluid[i] = (water + closed >= 5 && water >= 3) ? 1 : 0;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_NORMALIZE)
// Face velocity = momentum / weight; gravity; closed faces (walls, the hull) take the solid's velocity.
// Valid = the face got particles (or is closed).
// P6 narrow band: a face under or at the band's bottom (BAND) blends the particles' sums with the grid's own velocity
// carried from the last step (VelDeep, K_DEEPADVECT), weighted by what the particles leave missing of a full face
// (PPC: the weight a face gets when its whole neighbourhood holds particles). Under the band that is the grid alone.
StructuredBuffer<int> Mom : register(t0);
StructuredBuffer<int> Wt : register(t1);
StructuredBuffer<float> Open : register(t2);
#if defined(BAND)
StructuredBuffer<float> VelDeep : register(t3);
#endif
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
#if defined(BAND)
    float fy = c.y + (a == 1 ? 0 : 0.5);
    if (fy < BandY + 0.75)
    {
        float g = max(0, PPC - w);
        v = (Mom[f] / MOM_SCALE + g * VelDeep[f]) / (w + g);
        ok = 1;
        if (a == 1) v -= Gravity * Dt;
    }
    else
#endif
    if (w > 1e-5)
    {
        v = Mom[f] / MOM_SCALE / w;
        ok = 1;
        if (a == 1) v -= Gravity * Dt;
    }
    float open = Open[f];
    if (open <= 0) { v = SolidVelOf(a, c, open); ok = 1; }
    Vel[f] = v;
    Valid[f] = ok;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_DIVERGENCE)
#ifndef ROOM_SPREAD
#define ROOM_SPREAD 3
#endif
#ifndef ROOM_CROWD
#define ROOM_CROWD 1.15
#endif
static const float RoomSpread = ROOM_SPREAD, RoomCrowd = ROOM_CROWD;        // 1/s for each time too full; times the particles of still water
// Divergence of each water cell (air cells: 0). Not RESIDUAL: also the density fix, and the pressure of air cells set
// to 0 (water cells keep last step's pressure as the solver's start). RESIDUAL: the divergence left after the solve.
// PACKED (P6): instead of the divergence, each cell's pressure coefficients for K_SOR PACKED (Coef): the open parts of
// its six faces towards cells inside the box (5 bits each, in 16ths, as K_SOLID makes them), the right-hand side with
// the calm sea's pressure behind open sides already in it, over the sum of the open parts, and 1 / that sum.
StructuredBuffer<float> Vel : register(t0);
StructuredBuffer<int> Count : register(t1);
StructuredBuffer<float> Open : register(t2);
#if defined(PACKED)
RWStructuredBuffer<uint4> Coef : register(u0);
#else
RWStructuredBuffer<float> Div : register(u0);
#endif
#if !defined(RESIDUAL)
RWStructuredBuffer<float> P : register(u1);
#endif
#if defined(SURFQ)
// P6: the pressure of the air cell right above the water, from how full the water's top cell is. Without it a top cell
// weighs the same with one particle or eight: any level within one cell was in balance, and a hull stirring the water
// let it drain by up to a cell with nothing to bring it back. As in GhostQ, the pressure of a column of level h is
// g (h + 1/2 - y), so here it is g (fill - 1): exact along the surface too. The fill is the mean over 3 x 3 columns
// clear of the hull; a drop in the air (nothing under it) gets none.
StructuredBuffer<int> Raw : register(t3);
float SurfaceQ(int3 c)
{
    if (c.y < 2 || Count[CellIndex(c - int3(0, 1, 0))] == 0 || Count[CellIndex(c - int3(0, 2, 0))] == 0) return 0;
    float sum = 0, n = 0;
    [unroll] for (int z = -1; z <= 1; z++) [unroll] for (int x = -1; x <= 1; x++)
    {
        int3 b = c + int3(x, -1, z);
        if (!CellInside(b)) continue;
        bool clear = true;
        [unroll] for (int a = 0; a < 3; a++) clear = clear && Open[FaceIndex(a, b)] >= 1 && Open[FaceIndex(a, b + E[a])] >= 1;
        if (!clear) continue;
        sum += Count[CellIndex(b + int3(0, 1, 0))] > 0 ? 1 : saturate(Raw[CellIndex(b)] / (float)PPC);
        n++;
    }
    return n > 0 ? Dt * Gravity * Dx * (sum / n - 1) : 0;
}
#endif

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumCells()) return;
    int n = Count[i];
    if (n == 0)
    {
#if defined(PACKED)
        Coef[i] = 0;
#else
        Div[i] = 0;
#endif
#if defined(SURFQ)
        P[i] = SurfaceQ(DecodeCell(i));
#elif !defined(RESIDUAL)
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
        int3 ch = c + E[a];
        int hi = FaceIndex(a, ch), lo = FaceIndex(a, c);
        float ah = Open[hi], al = Open[lo];
        d += ah * Vel[hi] + (1 - ah) * SolidVelOf(a, ch, ah) - al * Vel[lo] - (1 - al) * SolidVelOf(a, c, al);
        sumA += ah + al;
    }
    d /= Dx;
    if (sumA <= 0) d = 0;
#if defined(SURFQ) && defined(HULL_FIELD)
    [branch] if (RoomPlane.z > 0)
    {
        // Water that falls into a room and is stirred for a minute crowds together at the bottom, a bit in each step: nothing above pushes it apart
        // again. By the mean of a cell and its neighbours, as single cells are uneven in good water too (all of them pushed apart, the sea swelled).
        float crowd = 2 * Raw[i], cells = 2;
        [unroll] for (int a3 = 0; a3 < 3; a3++) [unroll] for (int s3 = -1; s3 <= 1; s3 += 2)
        {
            int3 nb3 = c + s3 * E[a3];
            if (!CellInside(nb3) || Open[FaceIndex(a3, s3 > 0 ? nb3 : c)] <= 0) continue;
            crowd += Raw[CellIndex(nb3)]; cells++;
        }
        d -= RoomSpread * clamp(crowd / (cells * PPC) - RoomCrowd, 0, 1);
    }
#endif
#if defined(PACKED)
    uint packed = 0;
    float ghost = 0;
    [unroll] for (int a2 = 0; a2 < 3; a2++)
    {
        [unroll] for (int side = 0; side < 2; side++)
        {
            float A = Open[FaceIndex(a2, c + side * E[a2])];
            if (A <= 0) continue;
            int3 nb = side ? c + E[a2] : c - E[a2];
            if (!CellInside(nb)) { ghost += A * GhostQ(nb); continue; }
            packed |= (uint)round(A * 16) << (5 * (2 * a2 + side));
        }
    }
    Coef[i] = sumA > 0 ? uint4(packed, asuint((ghost - Dx * Dx * d) / sumA), asuint(1 / sumA), 1) : 0;
#else
    Div[i] = d;
#endif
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
#if defined(K_SORP)
// P6: one red-black SOR half-sweep from the packed coefficients (K_DIVERGENCE PACKED): one thread per cell of parity
// PARITY only (half the threads of K_SOR), one 16-byte read for the cell's coefficients, and the six neighbours'
// pressure; air cells hold 0, so no neighbour test is needed.
StructuredBuffer<uint4> Coef : register(t0);
RWStructuredBuffer<float> P : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int hx = (N.x + 1) / 2;
    int t = id.x;
    int row = t / hx;
    int y = row % N.y, z = row / N.y;
    if (z >= N.z) return;
    int x = 2 * (t - row * hx) + ((PARITY + y + z) & 1);
    if (x >= N.x) return;
    int i = x + N.x * row;
    uint4 k = Coef[i];
    if (k.w == 0) return;
    int sx = 1, sy = N.x, sz = N.x * N.y;
    float s = 0;
    uint m = k.x;
    if (m & 31) s += (m & 31) * P[i - sx];
    if ((m >> 5) & 31) s += ((m >> 5) & 31) * P[i + sx];
    if ((m >> 10) & 31) s += ((m >> 10) & 31) * P[i - sy];
    if ((m >> 15) & 31) s += ((m >> 15) & 31) * P[i + sy];
    if ((m >> 20) & 31) s += ((m >> 20) & 31) * P[i - sz];
    if ((m >> 25) & 31) s += ((m >> 25) & 31) * P[i + sz];
    float q = asfloat(k.y) + asfloat(k.z) * s * (1.0 / 16);
    P[i] = lerp(P[i], q, Omega);
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_GRADIENT)
// Subtract the pressure gradient on every face next to water; faces between two air cells become invalid; closed
// faces take the solid's velocity.
StructuredBuffer<float> P : register(t0);
StructuredBuffer<int> Count : register(t1);
StructuredBuffer<float> Open : register(t2);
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
    float open = Open[f];
    if (open <= 0) { Vel[f] = SolidVelOf(a, c, open); Valid[f] = 1; return; }
    int3 lo = c - E[a];
    // A cell outside the box (behind an open side or floor, or above it) is the calm sea or air: GhostQ.
    float gl = CellInside(lo) ? 0 : GhostQ(lo), gh = CellInside(c) ? 0 : GhostQ(c);
    bool lf = CountAt(lo) > 0 || gl > 0;
    bool hf = CountAt(c) > 0 || gh > 0;
    if (lf || hf)
    {
#if defined(SURFQ)
        lf = hf = true;   // air cells hold 0, or SurfaceQ next to the water
#endif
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
// changes the faces smoothly instead of switching whole cells). P6: run only when the hull has moved in the box; the
// solid's velocity is computed where it is needed (SolidVelOf).
RWStructuredBuffer<float> Open : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int f = id.x;
    if (f >= NumFaces) return;
    int a; int3 c;
    DecodeFace(f, a, c);
    if (OnWall(a, c)) { Open[f] = 0; return; }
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
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_SWELL)
// M8 D10: the drawn swell over the box, a value per column (SwellMap in HullField.hlsli), once per step before K_SOLID.
// The box is flat and the sea is a sphere: the drop towards the box's edges goes in with the swell.
#include "WaveNoise.hlsli"
RWStructuredBuffer<float4> SwellOut : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 n = (int2)BoxSize.xz;
    int i = id.x;
    if (i >= n.x * n.y) return;
    float2 xz = (float2(i % n.x, i / n.x) + 0.5) * BoxSize.y;
    float2 out_ = xz - 0.5 * n * BoxSize.y;
    float4 s = float4(-dot(out_, out_) * SwellFrac.w, -2 * out_ * SwellFrac.w, 0);
    if (SwellX.w != 0)
    {
        float4 noise = WaveNoiseGrad(SwellCell.xyz, SwellFrac.xyz + SwellX.xyz * xz.x + SwellZ.xyz * xz.y) * SwellX.w;
        s += float4(noise.w, dot(noise.xyz, SwellX.xyz), dot(noise.xyz, SwellZ.xyz), dot(noise.xyz, 1) * SwellZ.w);
    }
    SwellOut[i] = s;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_G2P)
// Grid to particles (APIC): velocity and affine rows from the faces, then move the particle; the walls stop it.
// P4: in the band along open sides (and an open floor) velocities are damped (a sponge, so waves leave instead of
// coming back); a particle that leaves the box through an open side or floor dies (counted in Counter[3]).
// P6: reads only the position (the velocity and affine rows all come from the grid), applies this step's box move if
// the sort has not, and kills particles under the narrow band (Counter[4]).
StructuredBuffer<float> Vel : register(t0);
RWStructuredBuffer<PStore> Particles : register(u0);
RWStructuredBuffer<int> Counter : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    float4 pos = POS_OF(Particles, id.x);
    if (pos.w == 0) return;
    float3 x = MovedPos(pos.xyz);
    if (OutsideSides(x))
    {
        KILL(Particles, id.x);   // the box moved past it
        InterlockedAdd(Counter[2], 1);
        return;
    }
    float3 v;
    float3 C[3];
    GridVelocity(Vel, x, v, C);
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
            float e = HULL_STEP * Dx;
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
        KILL(Particles, id.x);   // left the box
        InterlockedAdd(Counter[3], 1);
        return;
    }
    if (x.y < BandY)
    {
        KILL(Particles, id.x);   // went under the narrow band: the grid carries it on
        InterlockedAdd(Counter[4], 1);
        return;
    }
    if (x.x < lo.x) { x.x = lo.x; v.x = max(v.x, 0); }
    if (x.x > hi.x) { x.x = hi.x; v.x = min(v.x, 0); }
    if (x.y < lo.y) { x.y = lo.y; v.y = max(v.y, 0); }
    if (x.y > hi.y) { x.y = hi.y; v.y = min(v.y, 0); }
    if (x.z < lo.z) { x.z = lo.z; v.z = max(v.z, 0); }
    if (x.z > hi.z) { x.z = hi.z; v.z = min(v.z, 0); }
    Particle p;
    p.Pos = float4(x, 1);
    p.Vel = float4(v, 0);
    p.Cx = float4(C[0], 0);
    p.Cy = float4(C[1], 0);
    p.Cz = float4(C[2], 0);
    Particles[id.x] = Pack(p);
}
#endif

//--------------------------------------------------------------------------------------------------------------------
// Counting sort of the particles by key (tile, then cell): count, scan in three passes, scatter.

// P6: the count and the scatter apply this step's box move (MovePending); particles it takes out of the box are
// dropped (Counter[2]); CullAbove > 0 keeps at most that many particles per cell (the scan clamps the counts, the
// scatter drops the rest).
#if defined(K_SORTCOUNT)
StructuredBuffer<PStore> Particles : register(t0);
RWStructuredBuffer<int> KeyCount : register(u0);
RWStructuredBuffer<int> Counter : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    float4 pos = POS_OF(Particles, id.x);
    if (pos.w == 0) return;
    float3 x = MovedPos(pos.xyz);
    if (OutsideSides(x)) { InterlockedAdd(Counter[2], 1); return; }
    InterlockedAdd(KeyCount[ParticleKey(x)], 1);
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
#if defined(K_SCAN1)
    if (CullAbove > 0) v = min(v, CullAbove);
#endif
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
StructuredBuffer<PStore> Particles : register(t0);
StructuredBuffer<int> KeyStart : register(t1);
RWStructuredBuffer<int> Cursor : register(u0);
RWStructuredBuffer<PStore> Sorted : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    PStore ps = Particles[id.x];
    Particle p = Unpack(ps);
    if (p.Pos.w == 0) return;
    if (MovePending)
    {
        MoveParticle(p);
        if (OutsideSides(p.Pos.xyz)) return;
        ps = Pack(p);
    }
    int key = ParticleKey(p.Pos.xyz);
    int slot;
    InterlockedAdd(Cursor[key], 1, slot);
    if (CullAbove > 0 && slot >= CullAbove) return;   // an over-full cell: culled
    Sorted[KeyStart[key] + slot] = ps;
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_P2G_TILE)
// Particles to grid by tiles: one group per tile of 4 x 4 x 4 cells takes the tile's particles (the range the last
// sort gave it) and adds them up in group-shared memory over the faces they can reach (the tile and a 1-face apron),
// then adds those sums to the grid: one global atomic per face per tile instead of 8 per particle. A particle that has
// drifted out of its tile since the sort adds what falls outside the window straight to the grid.
// P6: when the sort does not run every step, the tile's particles have moved with the box since: the window follows
// the tile's centre through the box's moves since the sort (AccMove), and APRON more cells across (x and z) catch
// the particles' own drift; the particles refilled since the sort go to the grid in K_P2G LOOSE.
StructuredBuffer<PStore> Particles : register(t0);
StructuredBuffer<int> KeyStart : register(t1);
StructuredBuffer<int> Counter : register(t2);
RWStructuredBuffer<int> Mom : register(u0);
RWStructuredBuffer<int> Wt : register(u1);
RWStructuredBuffer<int> Count : register(u2);

#ifndef APRON
#define APRON 0
#endif
#define AP APRON
static const int3 WLow[3] = { int3(-AP, -1, -1 - AP), int3(-1 - AP, 0, -1 - AP), int3(-1 - AP, -1, -AP) };
static const int3 WDim[3] = { int3(5 + 2 * AP, 6, 6 + 2 * AP), int3(6 + 2 * AP, 5, 6 + 2 * AP), int3(6 + 2 * AP, 6, 5 + 2 * AP) };
#define WV0 ((5 + 2 * AP) * 6 * (6 + 2 * AP))
#define WV1 ((6 + 2 * AP) * 5 * (6 + 2 * AP))
static const int WBase[3] = { 0, WV0, WV0 + WV1 };
#define WSIZE (2 * WV0 + WV1)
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
    if (AccMove.x != 1 || AccMove.z != 0 || AccMove.w != 0)
    {
        float3 m = Turn((float3)origin + 2, AccMove.x, AccMove.y) + float3(AccMove.z, 0, AccMove.w);
        origin.xz = (int2)floor(m.xz) - 2;
    }
    for (int i = gi; i < WSIZE; i += GROUP) { sMom[i] = 0; sW[i] = 0; }
    GroupMemoryBarrierWithGroupSync();

    int start = KeyStart[tile * 64];
    int end = tile + 1 < NumTiles ? KeyStart[(tile + 1) * 64] : Counter[0];   // the last sort's living particles
    for (int pi = start + (int)gi; pi < end; pi += GROUP)
    {
        Particle p = Unpack(Particles[pi]);
        if (p.Pos.w == 0) continue;   // died since the sort
        MoveParticle(p);
        if (OutsideSides(p.Pos.xyz)) continue;   // dies in grid to particles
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

#if defined(K_FILL)
// M8: the calm sea at the start, on the GPU: one particle per sub-cell from the band's bottom row to the calm level
// (RestY and BandY are whole cells). Slots inside the hull and after the last particle are dead; the first sort packs them.
RWStructuredBuffer<PStore> Particles : register(u0);
RWStructuredBuffer<int> Counter : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumParticles) return;
    int bottom = (int)round(max(BandY, 0)), layer = N.x * N.z;
    int total = min(layer * ((int)round(RestY) - bottom) * 8, NumParticles);
#if !defined(AROUND)
    if (i < 8) Counter[i] = i == 0 ? total : 0;
#endif
    Particle p = (Particle)0;
    if (i < total)
    {
        int cell = i / 8, sub = i % 8;
        float3 c = float3(cell % N.x, bottom + cell / layer, (cell % layer) / N.x);
        uint seed = (uint)i * 3u + 1u;
        p.Pos.xyz = c + 0.5 * float3(sub & 1, (sub >> 1) & 1, sub >> 2) + 0.5 * float3(Rand(seed), Rand(seed + 1), Rand(seed + 2));
        p.Pos.w = NumPrims > 0 && HullSdf(p.Pos.xyz * Dx) < 0.1 * Dx ? 0 : 1;
    }
#if defined(AROUND)
    // Into empty buffers, one after the other: K_CARRY goes on behind them
    if (p.Pos.w == 0 || WasCovered(CarriedFrom(p.Pos.xyz))) return;
    InterlockedAdd(Counter[0], 1, i);
    if (i >= NumParticles) return;
#endif
    Particles[i] = Pack(p);
}
#endif

#if defined(K_CARRY) && !defined(WHITE)
StructuredBuffer<PStore> Old : register(t0);
RWStructuredBuffer<PStore> Particles : register(u0);
RWStructuredBuffer<int> Counter : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    uint slots, stride;
    Old.GetDimensions(slots, stride);
    if (id.x >= slots) return;
    Particle p = Unpack(Old[id.x]);
    if (p.Pos.w == 0) return;
    float3 at = Carried(p.Pos.xyz);
    TurnFlow(p, RoomLow.x, RoomLow.y);
    // Each stands for the water of its box's cells: into larger ones go fewer of them, into smaller ones more, spread out
    float scale = RoomHigh.z, share = scale * scale * scale;
    int n = min((int)floor(share + Rand(id.x * 5u + 1u)), 8);
    for (int k = 0; k < n; k++)
    {
        uint seed = (id.x * 8u + k) * 3u + 77u;
        p.Pos.xyz = at + (n > 1 ? 0.5 * scale * (float3(Rand(seed), Rand(seed + 1), Rand(seed + 2)) - 0.5) : 0);
        float3 x = p.Pos.xyz;
        if (any(x < 0) || any(x >= (float3)N) || x.y < BandY || HullSdf(x * Dx) < 0) continue;
        int slot;
        InterlockedAdd(Counter[0], 1, slot);
        if (slot >= NumParticles) return;
        Particles[slot] = Pack(p);
    }
}
#endif

#if defined(K_SORTTOTAL)
StructuredBuffer<int> KeyStart : register(t0);
StructuredBuffer<int> KeyCount : register(t1);
RWStructuredBuffer<int> Counter : register(u0);

[numthreads(1, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int last = KeyCount[NumKeys - 1];
    if (CullAbove > 0) last = min(last, CullAbove);
    Counter[0] = KeyStart[NumKeys - 1] + last;
    Counter[1] = 0;
}
#endif

#if defined(K_MARKTAIL)
RWStructuredBuffer<int> Counter : register(u0);
RWStructuredBuffer<PStore> Sorted : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles || (int)id.x < Counter[0]) return;
    KILL(Sorted, id.x);
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_TRANSFORM)
// P4: the box has moved and turned with the hull. Each living particle is re-expressed in the new box: position
// x' = R x + t (cells, about y), velocity and the APIC matrix turned by R (C' = R C R^T). The water itself does not
// move: this only changes the frame. Particles now outside an open side die (counted in Counter[2]).
// P6: a separate pass only with --fusemove 0 (to time it); otherwise the sort or grid to particles applies the move.
RWStructuredBuffer<PStore> Particles : register(u0);
RWStructuredBuffer<int> Counter : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    Particle p = Unpack(Particles[id.x]);
    if (p.Pos.w == 0) return;
    MoveParticle(p);   // the C# side sets MovePending for this pass
    if (OutsideSides(p.Pos.xyz))
    {
        KILL(Particles, id.x);
        InterlockedAdd(Counter[2], 1);
        return;
    }
    Particles[id.x] = Pack(p);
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
// (3) P6 narrow band, in the bottom row of the band, anywhere in the box: water that came up from under the band this
//     step. One random point per sub-cell, kept if tracing it back along the grid's velocity puts it under the band
//     (the same rule as (1), in y); it takes the grid's velocity and affine rows there.
// New particles go after the last sort's living ones (Counter[0] + Counter[1]); at most SeedLimit since that sort.
StructuredBuffer<int> Count : register(t0);
StructuredBuffer<float> Vel : register(t1);
RWStructuredBuffer<int> Counter : register(u0);
RWStructuredBuffer<PStore> Particles : register(u1);

bool WasOutside(float3 p)
{
    float c = BoxMove.x, s = BoxMove.y;
    float2 q = p.xz - BoxMove.zw;
    float2 old = float2(c * q.x + s * q.y, -s * q.x + c * q.y);   // R^-1 (p - t)
    return old.x < 0 || old.x >= N.x || old.y < 0 || old.y >= N.z;
}

void Spawn(int slot, float3 pos, float3 v, float3 C[3])
{
    Particle p;
    p.Pos = float4(pos, 1);
    p.Vel = float4(v, 0);
    p.Cx = float4(C[0], 0);
    p.Cy = float4(C[1], 0);
    p.Cz = float4(C[2], 0);
    Particles[slot] = Pack(p);
}

bool SlotOk(int index) { return index < SeedLimit && Counter[0] + index < NumParticles; }

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumCells()) return;
    int3 c = DecodeCell(i);
    float3 centre = (float3)c + 0.5;
    if (c.y < BandY) return;
    float3 zero3[3] = { (float3)0, (float3)0, (float3)0 };

    if (c.y == (int)floor(BandY))
    {
        // (3) From under the band.
        float3 up[8];
        int nu = 0;
        [unroll] for (int k = 0; k < 8; k++)
        {
            uint seed = (uint)(i * 8 + k) * 3u + (uint)Frame * 1597334677u + 11u;
            float3 p = (float3)c + 0.5 * float3(k & 1, (k >> 1) & 1, k >> 2) + 0.5 * float3(Rand(seed), Rand(seed + 1), Rand(seed + 2));
            float3 v; float3 C[3];
            GridVelocity(Vel, p, v, C);
            if (p.y - v.y * Dt / Dx >= BandY) continue;
            if (WasOutside(p)) continue;   // new sea at a side: (1)'s
            if (NumPrims > 0 && HullSdf(p * Dx) < 0.1 * Dx) continue;
            up[nu++] = p;
        }
        if (nu > 0)
        {
            int first;
            InterlockedAdd(Counter[1], nu, first);
            InterlockedAdd(Counter[5], nu);
            for (int m = 0; m < nu; m++)
            {
                if (!SlotOk(first + m)) break;
                float3 v; float3 C[3];
                GridVelocity(Vel, up[m], v, C);
                Spawn(Counter[0] + first + m, up[m], v, C);
            }
        }
    }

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
            if (!SlotOk(first + m)) return;
            Spawn(Counter[0] + first + m, pts[m], 0, zero3);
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
        if (!SlotOk(first2 + m2)) return;
        uint seed = (uint)(i * 16 + m2) * 3u + (uint)Frame * 2246822519u + 7u;
        Spawn(Counter[0] + first2 + m2, float3(c.x + Rand(seed), c.y + Rand(seed + 1) * below, c.z + Rand(seed + 2)), 0, zero3);
    }
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_DEEPADVECT)
// P6 narrow band: the grid's own velocity under the band, carried from the last step (VelDeep, read by K_NORMALIZE
// BAND). Semi-Lagrangian: each face under or at the band's bottom takes, through this step's box move (BoxMove), the
// last step's velocity where its water was a step ago, turned into the new box's axes. The calm sea (0) beyond an
// open side; damped in the sponge band as the particles are.
StructuredBuffer<float> VelIn : register(t0);
RWStructuredBuffer<float> VelDeep : register(u0);

float SampleAxis(int a, float3 x)
{
    float3 s = clamp(x - 0.5 + 0.5 * (float3)E[a], 0, (float3)(FaceDim(a) - 1) - 1e-3);
    int3 b = (int3)floor(s);
    float3 f = s - b;
    float r = 0;
    [unroll] for (int o = 0; o < 8; o++)
    {
        int3 oc = int3(o & 1, (o >> 1) & 1, o >> 2);
        float3 w3 = oc != 0 ? f : 1 - f;
        r += w3.x * w3.y * w3.z * VelIn[FaceIndex(a, b + oc)];
    }
    return r;
}
float3 SampleVel(float3 x) { return float3(SampleAxis(0, x), SampleAxis(1, x), SampleAxis(2, x)); }

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int f = id.x;
    if (f >= NumFaces) return;
    int a; int3 c;
    DecodeFace(f, a, c);
    float fy = c.y + (a == 1 ? 0 : 0.5);
    if (fy >= BandY + 0.75) return;
    float3 x = (float3)c + 0.5 * (1 - (float3)E[a]);
    float cs = BoxMove.x, sn = BoxMove.y;
    float3 xo = Turn(x - float3(BoxMove.z, 0, BoxMove.w), cs, -sn);   // R^-1 (x - t): where it was in the old box
    if (OutsideSides(xo)) { VelDeep[f] = 0; return; }
    float3 u = SampleVel(xo);
    float3 v = Turn(SampleVel(xo - u * Dt / Dx), cs, sn);
    float band = OpenDistance(x);
    if (band < SpongeCells)
    {
        float k = 1 - band / SpongeCells;
        v *= 1 / (1 + SpongeRate * Dt * k * k);
    }
    VelDeep[f] = v[a];
}
#endif

//--------------------------------------------------------------------------------------------------------------------
// P5: white water, after Ihmsen et al. 2012 ("Unified spray, foam and air bubbles for particle-based fluids"), on the
// grid instead of SPH neighbours. Runs after grid to particles, on this step's grid (Vel, Count, Flag).
//   K_WHITEPHI:    per cell, the cell-centre velocity and the water fraction phi (particles / PPC up to 1; a water
//                  cell with no particles 1; air 0; a cell whose centre is in the hull -1).
//   K_WHITENORMAL: per surface cell (water with an air neighbour), the outward normal from phi's gradient.
//   K_DIFFUSE:     the secondary particles: moved with the box, classified by phi where they are (spray, foam,
//                  bubble), moved by their own rule, aged.
//   K_WHITEEMIT:   per water cell with particles, the potentials (trapped air, crest, kinetic energy) and the
//                  detached-water test; new secondary particles into the ring pool.
// A secondary particle: float4 (position in cells, life in s; dead at <= 0), float4 (velocity m/s, kind).
#define KIND_CROWN -1     // spray that a ship throws up as it falls into the sea (step 7e): heavier drops, that fly on over the box and beyond its sides
#define KIND_SPRAY 0
#define KIND_FOAM 1
#define KIND_BUBBLE 2
#define VENT_LIFE 10      // s: lives longer than this are those of air that streams out of a ship (Vent), and end here
#define CROWN_LIFE 6      // s, and how old such a drop is says how it is drawn
static const float CrownBeyond = 24;        // m beyond the box's sides that they, and the foam where they come down, may lie
float LifeLeft(float life) { return life > VENT_LIFE ? life - VENT_LIFE : life; }
struct Diffuse { float4 PosLife; float4 VelKind; };
#ifdef HULL_FIELD
#define SINKS (RoomPlane.z < 0)     // the box is around a ship that goes under
#else
#define SINKS false
#endif

#if defined(K_CARRY) && defined(WHITE)
StructuredBuffer<Diffuse> Old : register(t0);
StructuredBuffer<uint> OldCounter : register(t1);
RWStructuredBuffer<Diffuse> Parts : register(u0);
RWStructuredBuffer<uint> WCounter : register(u1);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumDiffuse) return;
    if (id.x == 0) WCounter[0] = OldCounter[0];     // the ring goes on where it was
    Diffuse d = Old[id.x];
    if (d.PosLife.w <= 0) return;
    d.PosLife.xyz = Carried(d.PosLife.xyz);
    d.VelKind.xyz = Turn(d.VelKind.xyz, RoomLow.x, RoomLow.y);
    if (any(d.PosLife.xyz < 0) || any(d.PosLife.xyz >= (float3)N)) return;
    Parts[id.x] = d;
}
#endif

// The water fraction outside the box: the calm sea behind an open side (water under the calm level), air above the
// top; a closed wall or the hull: -1 (callers take the centre's value instead).
float GhostPhi(int3 c)
{
    if (c.y >= N.y) return 0;
    if (c.y < 0) return (Boundary & OPEN_FLOOR) ? 1 : -1;
    if (Boundary & OPEN_SIDES) return c.y + 0.5 < RestY ? 1 : 0;
    return -1;
}

#if defined(K_WHITEPHI)
StructuredBuffer<int> Count : register(t0);
StructuredBuffer<int> Flag : register(t1);
StructuredBuffer<float> Vel : register(t2);
StructuredBuffer<float> Open : register(t3);
RWStructuredBuffer<float4> CellV : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumCells()) return;
    int3 c = DecodeCell(i);
    float3 v;
    // The water's velocity: faces weighted by their open part. A face the hull closes carries the hull's velocity
    // (30 m/s for the jetski), which is not the water's.
    [unroll] for (int a = 0; a < 3; a++)
    {
        int f0 = FaceIndex(a, c), f1 = FaceIndex(a, c + E[a]);
        float o0 = Open[f0], o1 = Open[f1];
        v[a] = o0 + o1 > 1e-3 ? (o0 * Vel[f0] + o1 * Vel[f1]) / (o0 + o1) : 0;
    }
    float phi;
    if (NumPrims > 0 && HullSdf(((float3)c + 0.5) * Dx) < 0) phi = -1;
    else if (Flag[i] == 0) phi = 0;
    else phi = Count[i] > 0 ? min(Count[i] / PPC, 1) : 1;
    CellV[i] = float4(v, phi);
}
#endif

#if defined(K_WHITENORMAL) || defined(K_WHITEEMIT) || defined(K_DIFFUSE)
StructuredBuffer<float4> CellV : register(t0);

float PhiAt(int3 c, float centre)
{
    float p = CellInside(c) ? CellV[CellIndex(c)].w : GhostPhi(c);
    return p < 0 ? centre : p;
}
#endif

#if defined(K_WHITENORMAL)
RWStructuredBuffer<float4> CellN : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumCells()) return;
    int3 c = DecodeCell(i);
    float phi = CellV[i].w;
    float4 o = 0;
    if (phi > 0)
    {
        bool surface = false;
        [unroll] for (int a = 0; a < 3; a++)
        {
            int3 lo = c - E[a], hi = c + E[a];
            if (PhiAt(lo, phi) == 0 || PhiAt(hi, phi) == 0) surface = true;
        }
        if (surface)
        {
            // Gradient of phi over the 26 neighbours (each offset weighted by 1 / |d|^2): smoother than central
            // differences, which the particle count's scatter (7..9 per cell) makes noisy.
            float3 g = 0;
            for (int dz = -1; dz <= 1; dz++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int3 d = int3(dx, dy, dz);
                        if (all(d == 0)) continue;
                        g += (PhiAt(c + d, phi) - phi) * (float3)d / dot((float3)d, (float3)d);
                    }
            float len = length(g);
            if (len > 1e-4) o = float4(-g / len, 1);
        }
    }
    CellN[i] = o;
}
#endif

// Ihmsen's clamp of a potential to 0..1 between two thresholds.
float Clamp01(float v, float lo, float hi) { return (min(v, hi) - min(v, lo)) / (hi - lo); }

#if defined(K_DIFFUSE) || defined(K_WHITEEMIT)
// The water's velocity at a point (cells): trilinear over the faces, each weighted by its open part (a face the hull
// closes carries the hull's velocity, not the water's).
float3 WaterVelocity(StructuredBuffer<float> Vel, StructuredBuffer<float> Open, float3 x)
{
    float3 v = 0;
    [unroll] for (int a = 0; a < 3; a++)
    {
        float3 s = x - 0.5 + 0.5 * (float3)E[a];
        int3 b = (int3)floor(s);
        float3 f = s - b;
        float sv = 0, sw = 0;
        [unroll] for (int o = 0; o < 8; o++)
        {
            int3 oc = int3(o & 1, (o >> 1) & 1, o >> 2);
            float3 w3 = oc != 0 ? f : 1 - f;
            int3 c = b + oc;
            if (!FaceInside(a, c)) continue;
            int fi = FaceIndex(a, c);
            float w = w3.x * w3.y * w3.z * Open[fi];
            sv += w * Vel[fi];
            sw += w;
        }
        v[a] = sw > 1e-4 ? sv / sw : 0;
    }
    return v;
}

// The water fraction at a point (cells), trilinear over the cell centres; the hull counts as air.
float PhiSample(float3 x)
{
    float3 s = x - 0.5;
    int3 b = (int3)floor(s);
    float3 f = s - b;
    float r = 0;
    [unroll] for (int o = 0; o < 8; o++)
    {
        int3 oc = int3(o & 1, (o >> 1) & 1, o >> 2);
        float3 w3 = oc != 0 ? f : 1 - f;
        int3 c = b + oc;
        float p = CellInside(c) ? CellV[CellIndex(c)].w : GhostPhi(c);
        if (p < 0) p = CellInside(c) ? 0 : CellV[CellIndex(clamp(c, 0, N - 1))].w;
        r += w3.x * w3.y * w3.z * max(p, 0);
    }
    return r;
}
float KindAt(float3 x)
{
    float phi = PhiSample(x);
    return phi < WhitePhi.x ? KIND_SPRAY : (phi > WhitePhi.y ? KIND_BUBBLE : KIND_FOAM);
}
#endif

#if defined(K_DIFFUSE)
// Secondary particles: Ihmsen's three rules. Spray: ballistic with quadratic air drag (the air is still in the world, and
// velocities are world velocities). Foam: carried by the water's velocity. Bubbles: pulled towards the water's
// velocity plus a rise speed. Foam ages at full rate, spray and bubbles slower (WhiteMisc.w); a particle dies when
// its life runs out, when it leaves the box or goes under the narrow band, or when it enters the hull.
// Counter: [0] emitted so far (the ring's head), [1] died leaving, [2] died in the hull.
StructuredBuffer<float> Vel : register(t1);
StructuredBuffer<float> Open : register(t2);
RWStructuredBuffer<Diffuse> Parts : register(u0);
RWStructuredBuffer<uint> WCounter : register(u1);
// Water that just broke churns in eddies smaller than a cell, which the grid does not have: without them foam follows the mean flow
// exactly and gathers in a few lines along the hull. A random walk, m2/s.
static const float Churn = 0.4;

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumDiffuse) return;
    Diffuse d = Parts[id.x];
    if (d.PosLife.w <= 0) return;
    // This step's box move (identity in a fixed box): the same re-expression as the water's.
    float3 x = Turn(d.PosLife.xyz, BoxMove.x, BoxMove.y) + float3(BoxMove.z, 0, BoxMove.w);
    float3 v = Turn(d.VelKind.xyz, BoxMove.x, BoxMove.y);
    float life = d.PosLife.w;
    float kind = KindAt(x);
    float2 past = max(-x.xz, x.xz - N.xz) * Dx;
    bool beyond = FELL && max(past.x, past.y) > 0;
    [branch] if (d.VelKind.w == KIND_CROWN && (v.y > 0 || kind == KIND_SPRAY))
    {
        // Whole lumps of water at first: the air holds back the small ones among them only
        kind = KIND_CROWN;
        float heavy = (Hash(id.x + 5) & 0xffffff) / 16777216.0, fall = lerp(24, 11, heavy * heavy);
        v.y -= Gravity * Dt;
        v *= 1 / (1 + Gravity * length(v) * Dt / (fall * fall));
        life -= Dt;
    }
    else if (d.VelKind.w == KIND_CROWN || beyond)
    {
        // Come down: foam where it fell. Beyond the box's sides the sea is calm
        if (d.VelKind.w == KIND_CROWN) life = lerp(2, 7, Rand(id.x * 31u + 7u));
        kind = beyond ? KIND_FOAM : kind;
        v = 0;
        life -= Dt;
    }
    else if (kind == KIND_SPRAY)
    {
        // Quadratic air drag with terminal speed WhiteMisc.x: dv/dt = -g |v| v / vt^2 (implicit).
        v.y -= Gravity * Dt;
        v *= 1 / (1 + Gravity * length(v) * Dt / (WhiteMisc.x * WhiteMisc.x));
        life -= Dt * WhiteMisc.w;
    }
    else
    {
        float3 vf = WaterVelocity(Vel, Open, x);
        if (kind == KIND_FOAM) { v = vf; life -= Dt; }
        else
        {
            float3 target = vf + float3(0, WhiteMisc.y, 0);
            v += (target - v) * (1 - exp(-WhiteMisc.z * Dt));
            life -= Dt * WhiteMisc.w;
        }
    }
    x += v * Dt / Dx;
    if (kind == KIND_FOAM)
    {
        uint s = id.x * 31u + (uint)Frame * 2654435761u;
        x.xz += (float2(Rand(s + 1), Rand(s + 2)) * 2 - 1) * (sqrt(6 * Churn * Dt) / Dx);      // even over -1..1: a third is its variance
    }
    bool dead = life <= 0 || life > VENT_LIFE - 2 && life <= VENT_LIFE;
    // (Around a ship that goes under they live under the band of particles, too: the grid knows how the water moves there)
    bool gone = any(x < 0) || any(x >= (float3)N);
    [flatten] if (FELL) gone = x.y < 0 || max(past.x, past.y) > CrownBeyond || x.y >= N.y && kind != KIND_CROWN;
    if (gone || x.y < BandY && !SINKS) { dead = true; InterlockedAdd(WCounter[1], 1); }
    else if (NumPrims > 0 && HullSdf(x * Dx) < 0) { dead = true; InterlockedAdd(WCounter[2], 1); }
    d.PosLife = float4(x, dead ? 0 : life);
    d.VelKind = float4(v, kind);
    Parts[id.x] = d;
}
#endif

#if defined(K_WHITEEMIT)
#ifdef HULL_FIELD
// Air that streams out of a ship that goes under, from a few spots on her that stay where they are on her, in fits: thin columns of bubbles that
// she leaves behind as she sinks. Most are gone before they reach the surface. Returns how many now.
static const float VentShare = 0.03, VentRate = 26;     // of all spots; bubbles a second
int Vent(int3 c, uint seed)
{
    float3 pm = ((float3)c + 0.5) * Dx;
    float away = HullSdf(pm);
    if (away < 0 || away > 1.1 * Dx) return 0;
    float4 p = float4(pm, 1);
    p.y += SwellAt(pm.xz).x;
    int3 spot = (int3)floor(float3(dot(FieldX, p), dot(FieldY, p), dot(FieldZ, p)) * (FieldSize.w / 0.6));
    uint s = (uint)spot.x * 73856093u ^ (uint)spot.y * 19349663u ^ (uint)spot.z * 83492791u;
    if (Rand(s) > VentShare) return 0;
    float fit = Rand(s ^ (uint)(Frame / 18) * 2654435761u);
    return (int)floor(VentRate * (0.1 + 1.8 * fit * fit) * saturate((-HullVelAt(pm).y - 0.1) * 2) * Dt + Rand(seed));
}
#endif
// Per water cell with particles: Ihmsen's potentials on the grid. Trapped air: sum over the 26 neighbour water cells
// of |v_ij| (1 - v^_ij . x^_ij) W_ij (velocity differences, more where the water closes in); crest: on a surface cell
// whose water moves out of the surface (v^ . n^ >= 0.6), sum over the neighbour surface cells below its tangent
// plane of (1 - n^_i . n^_j) W_ij; kinetic energy 1/2 |v|^2 scales all three. W = 1 - r / 2 cells. Detached water
// (the prototype's white squares so far): particles with air under them, or with at most two water neighbours: they
// shed spray. New particles per cell this step: Count Phi_k (k_ta Phi_ta + k_wc Phi_wc + k_det [detached]) Dt, the
// fraction drawn at random; each at a random point of the cell (in its water part, unless detached) with the grid's
// velocity there plus a random spread.
// POT: also writes the potentials per cell (Pot: trapped air, crest, kinetic energy, new particles) for statistics.
StructuredBuffer<float4> CellN : register(t1);
StructuredBuffer<float> Vel : register(t2);
StructuredBuffer<int> Count : register(t3);
StructuredBuffer<float> Open : register(t4);
RWStructuredBuffer<Diffuse> Parts : register(u0);
RWStructuredBuffer<uint> WCounter : register(u1);
#if defined(POT)
RWStructuredBuffer<float4> Pot : register(u2);
#endif
#ifdef HULL_FIELD
// Step 7e: the water that shoots out from under a hull that comes down on it, along the waterline: a sheet much thinner than a cell, so the grid
// has none of it. By how fast the hull comes down there; torn into fingers some metres wide.
static const float CrownRate = 75;     // new drops per cell at the waterline and second, for cells of half a metre
void Crown(int3 c, uint seed)
{
    float3 pm = ((float3)c + 0.5) * Dx;
    float away = HullSdf(pm), down = -HullVelAt(pm).y, hit = saturate((down - 2) / 8) * max(1, down / 14);
    if (hit <= 0 || away > 1.6 * Dx) return;
    float e = 0.5 * Dx;
    float3 g = float3(HullSdf(pm + float3(e, 0, 0)) - HullSdf(pm - float3(e, 0, 0)), HullSdf(pm + float3(0, e, 0)) - HullSdf(pm - float3(0, e, 0)), HullSdf(pm + float3(0, 0, e)) - HullSdf(pm - float3(0, 0, e)));
    float side = length(g.xz) / max(length(g), 1e-4);
    if (side < 0.5) return;     // under it
    down = min(down, 1.15 * sqrt(down * FELL_THROWS));      // a narrow hull throws less high than a wide one
    float2 n = g.xz / max(length(g.xz), 1e-4), along = float2(-n.y, n.x);
    // A finger stays where it is on the hull and dies down and comes up again
    float at = dot(pm.xz, along) / 2.2, f = frac(at); int place = (int)floor(at);
    float finger = lerp(Rand((uint)(place + 512) * 73856093u ^ (uint)(Frame / 24) * 83492791u), Rand((uint)(place + 513) * 73856093u ^ (uint)(Frame / 24) * 83492791u), f * f * (3 - 2 * f));
    int many = min((int)floor(CrownRate / (FELL_LUMPS * FELL_LUMPS) * (Dx / 0.5) * hit * (0.35 + 1.3 * finger) * Dt + Rand(seed)), 24), first;
    if (many <= 0) return;
    InterlockedAdd(WCounter[0], (uint)many, first);
    [loop] for (int m = 0; m < many; m++)
    {
        uint s = seed * 31u + (uint)m * 97u;
        // Most of it stays low; a few strands out of each finger fly far over the rest
        float fast = Rand(s + 4); fast = (0.25 + 0.75 * fast + 0.45 * fast * fast * fast * fast) * (0.5 + 0.65 * finger);
        float steep = lerp(0.75, 1.4, Rand(s + 5));
        float3 v = float3(n.x, 0, n.y) * cos(steep) + float3(0, sin(steep), 0);
        v = v * (fast * down) + float3(along.x, 0, along.y) * ((Rand(s + 6) - 0.5) * 0.25 * down);
        Diffuse d;
        d.PosLife = float4((float3)c + float3(Rand(s + 1), 1 + Rand(s + 2), Rand(s + 3)) + float3(n.x, 0, n.y) * 0.5, CROWN_LIFE);
        d.VelKind = float4(v, KIND_CROWN);
        Parts[((uint)first + (uint)m) & (uint)(NumDiffuse - 1)] = d;
    }
}
#endif
static const float CollarWide = 2.5, CollarRate = 70;     // cells; new particles per cell and second
static const float RoomTorn = 0.16, SeaTorn = 0.10;
static const float WashTorn = 0.24, BoilTorn = 0.20, AirTorn = 0.10;
#define BoilDepth RoomPlane.x      // m of water over a ship that goes under (Plunge.Boils)

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int i = id.x;
    if (i >= NumCells()) return;
    float4 cv = CellV[i];
    int count = Count[i];
#if defined(POT)
    Pot[i] = 0;
#endif
    int3 c = DecodeCell(i);
#ifdef HULL_FIELD
    [branch] if (SINKS && NumPrims > 0 && cv.w > 0 && c.y + 1.5 < RestY)
    {
        uint seed = (uint)i * 13u + (uint)Frame * 2654435761u;
        int n = Vent(c, seed), first;
        [branch] if (n > 0)
        {
            InterlockedAdd(WCounter[0], (uint)n, first);
            [loop] for (int m = 0; m < n; m++)
            {
                uint s = seed * 31u + (uint)m * 97u;
                Diffuse d;
                d.PosLife = float4((float3)c + 0.3 + 0.4 * float3(Rand(s + 1), Rand(s + 2), Rand(s + 3)), VENT_LIFE + lerp(0.5, 1.7, Rand(s + 4)));
                d.VelKind = float4(0.5 * HullVelAt(((float3)c + 0.5) * Dx), KIND_BUBBLE);
                Parts[((uint)first + (uint)m) & (uint)(NumDiffuse - 1)] = d;
            }
        }
    }
#endif
    if (count == 0 || cv.w <= 0) return;
#ifdef HULL_FIELD
    [branch] if (FELL && CellN[i].w > 0) Crown(c, (uint)i * 17u + (uint)Frame * 2654435761u);
#endif
    float3 vi = cv.xyz;
    float ek = 0.5 * dot(vi, vi);
    float phiK = Clamp01(ek, WhiteTauB.x, WhiteTauB.y);

    // Detached: air under it (inside the box), or at most two of its six neighbours water.
    int water6 = 0;
    [unroll] for (int a = 0; a < 3; a++)
    {
        if (PhiAt(c - E[a], 0) > 0) water6++;
        if (PhiAt(c + E[a], 0) > 0) water6++;
    }
    bool airUnder = c.y > 0 && CellV[CellIndex(c - E[1])].w == 0;
    bool detached = airUnder || water6 <= 2;
    float4 ni = CellN[i];
    // The collar: at the waterline the hull shoves the water aside and it breaks along it, long before the water itself is
    // fast enough for the potentials below (3.2 m/s; at 9 m/s a small boat's bow wave is slower). By how fast the hull comes at
    // the water, and a little by how fast it slides along it.
    float collar = 0, short_ = 1;
    if (NumPrims > 0 && ni.w > 0 && !airUnder && abs(c.y + 0.5 - RestY) < 3)
    {
        float3 pm = ((float3)c + 0.5) * Dx;
        float away = HullSdf(pm);
        if (away < CollarWide * Dx)
        {
            float e = 0.5 * Dx;
            float2 g = float2(HullSdf(pm + float3(e, 0, 0)) - HullSdf(pm - float3(e, 0, 0)), HullSdf(pm + float3(0, 0, e)) - HullSdf(pm - float3(0, 0, e)));
            float2 hv = HullVelAt(pm).xz;
            collar = (saturate((dot(hv, g / max(length(g), 1e-4)) - 0.8) / 2.5) + 0.2 * saturate((length(hv) - 3) / 6)) * saturate(1.5 - away / (CollarWide * Dx));
            // A thin stem cuts the water; it breaks further back, where the hull gets wide
            float2 n = g / max(length(g), 1e-4);
            float thick = saturate(-HullSdf(pm - float3(n.x, 0, n.y) * (away + 1)));
            // Torn, not a rope: it comes in bursts, each two cells wide and a quarter of a second long
            uint burst = (uint)(c.x / 2) * 73856093u ^ (uint)(c.z / 2) * 19349663u ^ (uint)(Frame / 8) * 83492791u;
            float torn = Rand(burst);
            collar *= thick * (0.15 + 2.2 * torn * torn);
        }
    }
#ifdef HULL_FIELD
    // (Also in the box that took the water over from such a room's, for as long as that would have run on: BurstTime.Wreck)
    float shoots = RoomPlane.z > 0 ? 1 : RoomPlane.z < -1.5 ? saturate((6.5 - RoomPlane.y) / 2.5) : 0;
    [branch] if (shoots > 0 && ni.w > 0)
    {
        // Water that shoots in through a torn plate is white from the start, in patches as above
        uint patch = (uint)(c.x / 2) * 73856093u ^ (uint)(c.z / 2) * 19349663u ^ (uint)(Frame / 8) * 83492791u;
        float torn = Rand(patch);
        collar = RoomTorn * saturate((length(vi) - 3) / 5) * (0.15 + 2.2 * torn * torn);
        // The sea before the hole sinks within two metres of it only and would look asleep: flecks of foam where it begins to run show
        // the pull, as the water carries them in. In larger patches that last longer. In the room, water so high up is the jet, or still
        [branch] if (abs(c.y + 1 - RestY) < 2.5)
        {
            patch = (uint)(c.x / 3) * 73856093u ^ (uint)(c.z / 3) * 19349663u ^ (uint)(Frame / 24) * 83492791u;
            torn = Rand(patch);
            float atSea = SeaTorn * smoothstep(0.2, 1.0, length(vi.xz)) * (0.1 + 2.4 * torn * torn);
            if (atSea > collar) { collar = atSea; short_ = 0.4; }       // soon in the room, or it would wander off over the still sea
        }
        collar *= shoots;
    }
    [branch] if (RoomPlane.z < 0 && c.y < RestY + 3)
    {
        // A ship that goes under: white where the sea washes along and over steel that sinks away under it, and for as long as her air
        // boils up from below. In torn patches, those of the wash smaller and shorter
        float3 pm = ((float3)c + 0.5) * Dx;
        float falls = saturate((-HullVelAt(pm).y - 0.2) / 1.3), away = HullSdf(pm);
        [branch] if (falls > 0 && ni.w > 0)
        {
            float wash = Rand((uint)(c.x / 2) * 73856093u ^ (uint)(c.z / 2) * 19349663u ^ (uint)(Frame / 8) * 83492791u);
            wash = WashTorn * saturate(1.5 - away / (CollarWide * Dx)) * (0.25 + 0.75 * saturate((length(vi) - 1) / 3)) * (0.1 + 2.4 * wash * wash);
            float over = 0;
            [unroll] for (int h = 1; h <= 6; h++) over = max(over, HullSdf(pm - float3(0, BoilDepth / 6 * h, 0)) < 0 ? 1 - (h - 1) / 6.0 : 0);
            float boil = Rand((uint)(c.x / 3) * 73856093u ^ (uint)(c.z / 3) * 19349663u ^ (uint)(Frame / 20) * 83492791u);
            boil = BoilTorn * over * (0.05 + 2.6 * boil * boil * boil);
            collar = max(shoots > 0 ? collar : 0, falls * max(wash, boil));
        }
        else if (falls > 0 && away < 1.5 * Dx)
            collar = AirTorn * falls * (FELL ? 1 + 4 * saturate((-HullVelAt(pm).y - 2) / 8) : 1);       // bubbles that stream off her
    }
#endif
    if (phiK <= 0 && collar <= 0) return;   // calm water makes nothing, detached or not (a lone particle poking out of a calm surface)

    float ita = 0, kappa = 0;
    bool crest = ni.w > 0 && dot(vi, ni.xyz) >= 0.6 * length(vi);
    for (int dz = -1; dz <= 1; dz++)
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int3 d = int3(dx, dy, dz);
                if (all(d == 0)) continue;
                int3 cj = c + d;
                if (!CellInside(cj)) continue;
                int j = CellIndex(cj);
                float4 vj = CellV[j];
                if (vj.w <= 0) continue;
                float r = length((float3)d);
                float w = 1 - r / 2;
                float3 vij = vi - vj.xyz;
                float lv = length(vij);
                if (lv > 1e-5) ita += lv * (1 - dot(vij / lv, -(float3)d / r)) * w;
                if (crest)
                {
                    float4 nj = CellN[j];
                    if (nj.w > 0 && dot((float3)d, ni.xyz) < 0) kappa += (1 - dot(ni.xyz, nj.xyz)) * w;
                }
            }
    float phiTa = Clamp01(ita, WhiteTauA.x, WhiteTauA.y);
    float phiWc = Clamp01(kappa, WhiteTauA.z, WhiteTauA.w);
    float rate = count * phiK * (WhiteK.x * phiTa + WhiteK.y * phiWc + (detached ? WhiteK.z : 0)) + CollarRate * collar;
    uint seed = (uint)i * 7u + (uint)Frame * 2654435761u + 5u;
    int n = min((int)floor(rate * Dt + Rand(seed)), 32);
#if defined(POT)
    Pot[i] = float4(ita, kappa, ek, n);
#endif
    if (n <= 0) return;
    uint first;
    InterlockedAdd(WCounter[0], (uint)n, first);
    for (int m = 0; m < n; m++)
    {
        uint s = seed * 31u + (uint)m * 97u;
        float3 x = (float3)c + float3(Rand(s + 1), Rand(s + 2), Rand(s + 3));
        // Trapped air and crests start in the water part of the cell (Ihmsen seeds around the water particles):
        // a few tries, then none. Detached water starts anywhere in its cell.
        if (!detached)
        {
            [unroll] for (int t = 0; t < 3; t++)
                if (KindAt(x) == KIND_SPRAY) x = (float3)c + float3(Rand(s + 11 + 3 * t), Rand(s + 12 + 3 * t), Rand(s + 13 + 3 * t));
            if (KindAt(x) == KIND_SPRAY) continue;
        }
        if (NumPrims > 0 && HullSdf(x * Dx) < 0.05 * Dx) continue;
        float3 v = WaterVelocity(Vel, Open, x);
        float3 rnd = float3(Rand(s + 4), Rand(s + 5), Rand(s + 6)) * 2 - 1;
        v += rnd * WhiteK.w * length(v);
        float life = lerp(WhiteTauB.z, WhiteTauB.w, Rand(s + 7)) * short_;
        Diffuse dd;
        dd.PosLife = float4(x, life);
        dd.VelKind = float4(v, KindAt(x));
        Parts[(first + (uint)m) & (uint)(NumDiffuse - 1)] = dd;
    }
}
#endif

//--------------------------------------------------------------------------------------------------------------------
#if defined(K_TOP) || defined(K_PSPLAT) || defined(K_PATCH) || defined(K_PSMOOTH) || defined(K_PSLOPE)
// Step 5: the height patch, with the values the user chose the look of (step 2; tools/fluidbox/Look.cs has the same defaults).
#define PATCH_POOL NumParticles
#define PATCH_REST BoxSize.w
#define PATCH_BOX (N.xz * Dx)
#ifdef HULL_FIELD
#define PATCH_MOST HullSpin.w
#define PATCH_ROOM (RoomPlane.z > 0)
#define PATCH_SINKS (RoomPlane.z < 0)
#define PATCH_FELL FELL
#define PATCH_RINGS RINGS
#define PATCH_DEPTH(c) HullSdf((float3(c) + 0.5) * Dx)
#define PATCH_STEEL(c) (HullSdf((float3(c) + 0.5) * Dx) < 0)
#define PATCH_FALLS(c) max(-HullVelAt((float3(c) + 0.5) * Dx).y, 0)     // m/s
#else
#define PATCH_MOST Dx
#endif
static const float Thin = 1.5, Full = 8;                // cells; particles: fewer than that behind a height lower it
static const float PatchBias = 0.74 * Dx;               // m: the highest particle lies that much over the true level
static const float BallR = 0.9 * Dx;                    // m
#ifdef PATCH_ROOM
#define CalmLow (PATCH_ROOM ? 0.01 : 0.02)              // m: the particles' grain on calm water is no wave. Before a hole all that
#define CalmHigh (PATCH_ROOM ? 0.07 : 0.14)             // moves is little, and seen from close by
#define EdgeFade (PATCH_ROOM ? 3.0 : 5.0)               // m: the patch ends in the calm sea; around a room there are 7 m of it
#else
static const float CalmLow = 0.02, CalmHigh = 0.14, EdgeFade = 5;
#endif
static const float Fresh = 1 - exp(-Dt / 0.2);          // averaged over 0.2 s in the ship's frame
#include "HullPatchKernels.hlsli"
#endif

// Foam and drops that run out of the box ahead or abeam thin out over its last metres, or they would end there as at a wall. Not
// astern: there the trail goes on. b: m along the box and across
#ifdef HULL_FIELD
#define AROUND_ROOM (RoomPlane.z > 0 && RoomPlane.y > 0)      // that still is one: its number is 0 when it is gone
// The room lies there, seen from above; b: box metres, more: m around it
bool OverRoom(float2 b, float more) { return all(b > RoomLow.xz - more) && all(b < RoomHigh.xz + more); }
#endif
float ToSides(float2 b)
{
    float2 size = N.xz * Dx;
#ifdef HULL_FIELD
    // Around a room, where a ship goes under and over a wreck the foam spreads over the open sea, on all sides. Before a room's hole there is less of that
    [branch] if (FELL) return smoothstep(-CrownBeyond, 0.3 - CrownBeyond, min(min(b.x, size.x - b.x), min(b.y, size.y - b.y)));
    [branch] if (RoomPlane.z != 0) return smoothstep(0, AROUND_ROOM ? 3 : 4, min(min(b.x, size.x - b.x), min(b.y, size.y - b.y)));
#endif
    return smoothstep(0, 5, size.x - b.x) * smoothstep(0, 4, min(b.y, size.y - b.y));
}

#if defined(K_PBLEND)
// Once per frame: the patch between the last two steps, so that 20 to 30 steps a second do not show as jumps.
Texture2D<float4> Before : register(t0);
Texture2D<float4> Now : register(t1);
RWTexture2D<float4> Out : register(u0);
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if (any((int2)id.xy >= N.xz * 2)) return;
    Out[id.xy] = lerp(Before[id.xy], Now[id.xy], PatchParams.x) * PatchParams.y;
}
#endif

#if defined(K_RING)
// After K_PSLOPE of every step (step 7e): the heights along the line round a ship that fell, for each row of the clock that has gone by since the last step.
Texture2D<float4> Now : register(t0);
Texture2D<float4> Before : register(t1);
RWTexture2D<float4> Out : register(u0);          // the patch that is drawn, with the rows for this under its own
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int row = (int)floor(RING_BEFORE) + 1 + (int)id.y;
    if (id.x >= RING_S || row > RING_NOW) return;
    float2 low, side, n; float len = RingLine(low, side), wide = max(1.5, 0.5 * len / RING_S), late = saturate((row - RING_BEFORE) / max(RING_NOW - RING_BEFORE, 1e-3)), h = 0;
    // Averaged over some metres along it: every lump there would run out over the sea as a ridge
    [unroll] for (int i = -3; i <= 3; i++)
    {
        float2 uv = RingPoint(frac((id.x + 0.0) / RING_S + i * wide / (3 * len)) * len, low, side, n) / (N.xz * Dx);
        h += (4 - abs(i)) / 16.0 * lerp(Before.SampleLevel(HULL_SAMPLER, uv, 0).x, Now.SampleLevel(HULL_SAMPLER, uv, 0).x, late);
    }
    Out[int2(id.x, 2 * N.z + (row & (RING_T - 1)))] = float4(h, 0, 0, 0);
}
#endif

#if defined(K_CARRYPATCH)
Texture2D<float4> Old : register(t0);
RWTexture2D<float4> Out : register(u0);
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if (any((int2)id.xy >= N.xz * 2)) return;
    float3 old = CarriedFrom(float3(id.x + 0.5, 0, id.y + 0.5) * 0.5);
    old.y = 0;
    float4 h = WasCovered(old) ? Old.SampleLevel(HULL_SAMPLER, old.xz / RoomHigh.xy, 0) : 0;
    float3 slope = Turn(float3(h.y, 0, h.z), RoomLow.x, RoomLow.y);
    Out[id.xy] = float4(h.x, slope.x, slope.z, h.w);
}
#endif

#if defined(K_FOAMSPLAT) || defined(K_FOAM)
// Step 6: the foam map in world axes, as the prototype draws it (Look.hlsl, K_FOAMSPLAT with GAME, and K_FOAM).
// Coarser cells make less foam, so each fleck counts for more. Finer ones make as much as cells of 0.5 m do (HullFluid.Allocate, share).
static const float FoamGain = 0.32 * 0.95 * max(1, 4 * Dx * Dx), FoamFade = 7;      // s
#endif

#if defined(K_FOAMSPLAT)
StructuredBuffer<Diffuse> Parts : register(t0);
RWStructuredBuffer<int> FoamSum : register(u0);     // 2 per texel: foam, bubbles

uint FoamHash(uint x) { x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16; return x; }

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumDiffuse) return;
    Diffuse d = Parts[id.x];
    if (d.PosLife.w <= 0 || d.VelKind.w < -0.5) return;
    // Spray counts as foam: it is thrown up where the water breaks, and the water under it is white
    bool foam = d.VelKind.w < 1.5;
    float3 m = float3(d.PosLife.xz * Dx, 1);
    float2 t = float2(dot(FoamBoxU.xyz, m), dot(FoamBoxV.xyz, m)) - 0.5;
    float depth = BoxSize.w - d.PosLife.y * Dx;
    float a = foam ? saturate(LifeLeft(d.PosLife.w)) : exp(-0.8 * max(0, depth));
#ifdef HULL_FIELD
    [branch] if (AROUND_ROOM && OverRoom(d.PosLife.xz * Dx, 0) && d.PosLife.y * Dx > RoomLow.y && d.PosLife.y * Dx < RoomHigh.y)
        a *= lerp(1 - RoomHigh.w, 1, RoomPlane.z);
    else
#endif
    // Around a wreck the bubbles, too. A box that has gone down with a room holds a sea of its own: none of that on the real one (HullBox.Place)
    if (foam || RoomPlane.z != 0) a *= ToSides(d.PosLife.xz * Dx) * (RoomPlane.z > 0 ? RoomPlane.z : 1);
    float r = foam ? 1.0 + 1.1 * ((FoamHash(id.x * 7 + 3) & 0xffffff) / 16777216.0) : 2.2 + 1.5 * saturate(depth);
    // A texel is larger than a fleck of foam: share its area (r in eighths of a metre, for texels of a quarter) between the four around it
    int2 b = (int2)floor(t); float2 f = t - b; a *= r * r * 1.571 / 4 * 256 * (0.0625 / (FOAM_TEXEL * FOAM_TEXEL));
    if (any(b < 0) || any(b >= FOAM_N - 1)) return;
    int at = 2 * (b.x + FOAM_N * b.y) + (foam ? 0 : 1);
    InterlockedAdd(FoamSum[at], (int)(a * (1 - f.x) * (1 - f.y)));
    InterlockedAdd(FoamSum[at + 2], (int)(a * f.x * (1 - f.y)));
    InterlockedAdd(FoamSum[at + 2 * FOAM_N], (int)(a * (1 - f.x) * f.y));
    InterlockedAdd(FoamSum[at + 2 * FOAM_N + 2], (int)(a * f.x * f.y));
}
#endif

#if defined(K_FOAM)
StructuredBuffer<int> FoamSum : register(t0);
Texture2D<float2> Old : register(t1);
RWTexture2D<float2> New : register(u0);
#ifdef HULL_FIELD
// 0 to 1, in patches some way metres wide that stay where they are in the world
float Patches(float2 p)
{
    float2 i = floor(p), f = p - i; f *= f * (3 - 2 * f);
    float4 h = frac(sin(float4(dot(i, float2(12.99, 78.23)), dot(i + float2(1, 0), float2(12.99, 78.23)), dot(i + float2(0, 1), float2(12.99, 78.23)), dot(i + 1, float2(12.99, 78.23)))) * 43758.5);
    return lerp(lerp(h.x, h.y, f.x), lerp(h.z, h.w, f.x), f.y);
}
#endif
[numthreads(8, 8, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int2 c = id.xy;
    if (any(c >= FOAM_N)) return;
    int2 o = (int2)floor((c + 0.5) * (FOAM_TEXEL / FOAM_BEFORE) + float2(FoamBoxU.w, FoamBoxV.w)); float2 old = 0;
    if (all(o >= 0) && all(o < FOAM_N)) old = Old[o];
    // Back to box metres: the two axes stand at right angles
    float2 t = c + 0.5 - float2(FoamBoxU.z, FoamBoxV.z);
    float2 b = (FoamBoxU.xy * t.x + FoamBoxV.xy * t.y) * (FOAM_TEXEL * FOAM_TEXEL), size = N.xz * Dx;
    float inside = saturate(min(min(b.x, size.x - b.x), min(b.y, size.y - b.y)) / 1.5);
    // Beyond the box there is only what fades: most of the map
    [branch] if (inside <= 0 && !FELL) { New[c] = old * exp(-FoamParams.w / float2(FoamFade, FoamFade * 0.5)); return; }
    int i = 2 * (c.x + FOAM_N * c.y);
    float2 now = float2(FoamSum[i], FoamSum[i + 1]) / 256.0;
    // The sea that closes over a wreck or a ship is white all over: at its thickest some water shows between, or it looks like snow. As the sea calms it opens into a web, and fades from there
    float2 thin = RoomPlane.z > 0 && RoomPlane.y == 0 ? float2(0.8, lerp(0.88, 0.6, RoomHigh.w)) : RoomPlane.z < 0 ? float2(0.6, 0.86) : 1;
    now = thin.y * (1 - exp(-now * float2(FoamGain, 0.10) * thin.x));
#ifdef HULL_FIELD
    // Where it is white all over, thinning its flecks (ToSides) does not show: they still cover all, up to a line along the box's edge. So here the white itself
    // thins out, and not along a line: it opens into a web, in patches
    [branch] if (AROUND_ROOM)
    {
        // Not the foam in the room. Its outermost metres are the hole in the wall, with the sea before it
        float2 p = c * FOAM_TEXEL + FoamParams.yz, beside = max(RoomLow.xz - b, b - RoomHigh.xz);
        float side = min(min(b.x, size.x - b.x), min(b.y, size.y - b.y)) - 1.8 * Patches(p / 1.7) - 0.7 * Patches(p / 0.6);
        now *= max(smoothstep(0, 2.2, side), saturate((-max(beside.x, beside.y) - 0.5) / 1.5));
    }
#endif
    // Inside, the particles carry the foam: follow them within a few frames. Behind, it stays where it was left (coming
    // up at once: a boat at 10 m/s is a metre further after 0.1 s; going slowly, so that it does not flicker)
    // Around a ship that goes under (RoomPlane.y: for so long) foam lies there already, of a room that burst: that fades by itself
    float down = RoomPlane.z < 0 ? lerp(0.3, 5, saturate(RoomPlane.y / 8)) : 5;
    // So does what lies before a room's hole once the box goes down with the room and makes no more of it
    [branch] if (AROUND_ROOM && !OverRoom(b, 0)) down = lerp(0.3, 5, RoomPlane.z);
    float2 follow = 1 - exp(-FoamParams.w * (now > old ? 60 : down));
    float2 kept = old * exp(-FoamParams.w / float2(FoamFade, FoamFade * 0.5));
    [flatten] if (FELL) kept = max(kept, lerp(old, now, follow));      // of what it threw up some comes down beyond the box
    New[c] = lerp(kept, lerp(old, now, follow), inside);
}
#endif

// Flattened, a file is there once only (ShaderSet): this one for all that need it
#if defined(K_ROOMSPLAT) || defined(K_ROOMFIELD) || defined(K_ROOMSMOOTH) || defined(K_ROOMBLEND) || defined(K_SPRAYLIST)
#include "HullRoom.hlsli"
#endif

#if defined(K_ROOMSPLAT) || defined(K_ROOMFIELD) || defined(K_ROOMSMOOTH) || defined(K_ROOMBLEND)
// Step 7b (D22), after each step of a burst: the surface of the water in the room (HullRoom.hlsli), on cells half as large. The prototype's
// film draws the same (Look.hlsl, K_SPLAT, K_FIELD, K_SMOOTH), after Zhu and Bridson 2005: the distance to the particles' weighted middle.
#define RN (N * 2)
#define RH (0.5 * Dx)
#define ROOM_W 512.0       // two sums in one number, 16 bits each: they hold 128 particles right at the cell, some ten times what still water has
#define ROOM_X 100.0
#define ROOM_R 2.3         // fine cells: how far a particle reaches, a bit over one of the simulation's
static const float RoomBall = 0.5 * RH, RoomLone = 0.35;        // m; weight: less than that is a drop, which the spray draws
int RIndex(int3 c) { return c.x + RN.x * (c.y + RN.y * c.z); }
float3 Lifted(float3 pm) { return float3(pm.x, pm.y + SwellAt(pm.xz).x, pm.z); }
bool Steel(int3 c) { return HullSdf((c + 0.5) * Dx) < 0; }
#endif

#if defined(K_ROOMSPLAT)
StructuredBuffer<PStore> Particles : register(t0);
StructuredBuffer<int> Flag : register(t1);
RWStructuredBuffer<uint> Sum : register(u0);        // 2 per fine cell: weight and, times weight, the way from the cell's centre (+ ROOM_R)
bool Wet(int3 c)
{
    if (c.y < 0 || any(c.xz < 0) || any(c.xz >= N.xz)) return true;
    if (c.y >= N.y) return false;
    [branch] if (Flag[CellIndex(c)] > 0) return true;
    return Steel(c);
}

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x >= NumParticles) return;
    float4 p = POS_OF(Particles, id.x);
    if (p.w == 0) return;
    float3 pm = p.xyz * Dx;
    if (any(pm < RoomLow.xyz - Dx) || any(pm > RoomHigh.xyz + Dx)) return;
    float shut = ShutSdf(Lifted(pm));
    if (shut > 2 * Dx) return;      // the sea outside is drawn as ever
    int3 c = clamp((int3)floor(p.xyz), 0, N - 1);
    // Two cells from any air it cannot touch the surface
    bool dry = false;
    [unroll] for (int a = 0; a < 3; a++) [unroll] for (int m = 1; m <= 2; m++)
        dry = dry || !Wet(c + m * E[a]) || !Wet(c - m * E[a]);
    if (!dry) return;
    // Water outside stays out of the ship's plates: a window would show it as the room's
    bool outside = shut > 0 && HullSdf(pm) < 3 * Dx;
    float3 x = p.xyz * 2;
    int3 b = (int3)floor(x);
    [loop] for (int k = -2; k <= 2; k++) [loop] for (int j = -2; j <= 2; j++)
    {
        float2 yz = x.yz - (b.yz + int2(j, k) + 0.5);
        float left = ROOM_R * ROOM_R - dot(yz, yz);
        if (left <= 0 || any(b.yz + int2(j, k) < 0) || any(b.yz + int2(j, k) >= RN.yz)) continue;
        left = sqrt(left);
        int from = max((int)ceil(x.x - left - 0.5), 0), to = min((int)floor(x.x + left - 0.5), RN.x - 1);
        [loop] for (int i = from; i <= to; i++)
        {
            int3 f = int3(i, b.y + j, b.z + k);
            [branch] if (outside) { if (HullSdf((f + 0.5) * RH) < 0) continue; }
            float3 d = float3(x.x - (i + 0.5), yz); float s = saturate(1 - dot(d, d) / (ROOM_R * ROOM_R));
            float w = s * s * s; int at = 2 * RIndex(f); float3 way = w * (d + ROOM_R) * ROOM_X + 0.5;
            InterlockedAdd(Sum[at], (uint)(w * ROOM_W + 0.5) | (uint)way.x << 16);
            InterlockedAdd(Sum[at + 1], (uint)way.y | (uint)way.z << 16);
        }
    }
}
#endif

#if defined(K_ROOMFIELD)
StructuredBuffer<uint> Sum : register(t0);
StructuredBuffer<int> Flag : register(t1);
RWTexture3D<float> Field : register(u0);            // distance to the surface (m), less than 0 in the water

[numthreads(4, 4, 4)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int3 f = id;
    if (any(f >= RN)) return;
    int at = 2 * RIndex(f); uint one = Sum[at], two = Sum[at + 1]; float w = (one & 0xffff) / ROOM_W;
    int3 c = f / 2;
    [branch] if (HullSdf((f + 0.5) * RH) < 0)
    {
        // In a plate: water as far as there is some on it in the room, or the smoothing takes a thin sheet off the floor, and a surface would stand
        // before each wall. Through and through: a window with water on both sides shows none either.
        bool on = w >= RoomLone;
        [unroll] for (int a = 0; a < 3; a++) [unroll] for (int m = -2; m <= 2; m++)
        {
            int3 b = c + m * E[a];
            if (m == 0 || on || !CellInside(b) || Flag[CellIndex(b)] <= 0) continue;
            bool covered = b.y + 1 < N.y && Flag[CellIndex(b + E[1])] > 0 || Steel(b + E[1]);
            on = covered && !Steel(b) && ShutSdf(Lifted((b + 0.5) * Dx)) < 0;
        }
        Field[f] = on ? -2 * RH : 2 * RH;
        return;
    }
    // The sea outside, against a plate: smoothed, it would come through and stand in the windows. At a hole's mouth there is no plate behind it.
    float3 pl = Lifted((f + 0.5) * RH); float shut = ShutSdf(pl);
    [branch] if (shut > 0 && shut < 1.5 * Dx)
    {
        float2 e = float2(0.5 * Dx, 0);
        float3 out3 = float3(ShutSdf(pl + e.xyy) - ShutSdf(pl - e.xyy), ShutSdf(pl + e.yxy) - ShutSdf(pl - e.yxy), ShutSdf(pl + e.yyx) - ShutSdf(pl - e.yyx));
        if (HullSdf((f + 0.5) * RH - out3 / max(length(out3), 1e-4) * (shut + 0.35)) < 0) { Field[f] = 2 * RH; return; }
    }
    bool deep = Flag[CellIndex(c)] > 0 && c.y + 1 < N.y && Flag[CellIndex(c + E[1])] > 0;
    float d;
    if (w < RoomLone) d = deep ? -2 * RH : 2 * RH;
    else
    {
        float3 way = (float3(one >> 16, two & 0xffff, two >> 16) / (ROOM_X * w) - ROOM_R) * RH;
        d = length(way) - RoomBall;
        if (deep) d = min(d, -0.35 * RH);           // no holes where the particles only lie unevenly
        d += 0.6 * RH * saturate(1 - (w - RoomLone) / RoomLone);
    }
    Field[f] = clamp(d, -2 * RH, 2 * RH);
}
#endif

#if defined(K_ROOMSMOOTH)
// 3 x 3 x 3, the middle twice as much each way
Texture3D<float> In : register(t0);
RWTexture3D<float> Out : register(u0);
[numthreads(4, 4, 4)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    int3 f = id;
    if (any(f >= RN)) return;
    // Eight looks between the cells weigh the 27 as 1 2 1
    float s = 0;
    [unroll] for (int i = 0; i < 8; i++)
        s += In.SampleLevel(HullSampler, (f + 0.5 + float3(i & 1 ? 0.5 : -0.5, i & 2 ? 0.5 : -0.5, i & 4 ? 0.5 : -0.5)) / RN, 0);
    Out[f] = s / 8;
}
#endif

#if defined(K_ROOMBLEND)
// Once per frame: between the last two steps, and at last the level. And in the hole it meets the sea: that is drawn as far as the room's cells and ends
// there as if cut, while a jet has left the hole's sides by then, so one saw that cut beside it. There the water fills the hole up to the sea's height
// and draws in from its sides from there on, until it is the jet; and nothing stands higher than the sea.
Texture3D<float> Before : register(t0);
Texture3D<float> Now : register(t1);
Texture2D<float4> Patch : register(t2);         // the sea's height this frame (K_PBLEND)
RWTexture3D<float> Out : register(u0);
[numthreads(4, 4, 4)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if (any((int3)id >= RN)) return;
    float d = lerp(Before[id], Now[id], PatchParams.x), still = (id.y + 0.5) * RH - RoomPlane.x;
    d = lerp(d, clamp(still, -2 * RH, 2 * RH), RoomHigh.w);
    // As it is drawn, all of it is lifted by the swell at the room's middle (BurstPS)
    float3 at = (id + 0.5) * RH, up = float3(0, RoomLow.w, 0);
    float in_ = -ShutSdf(at + up);              // m into the room from where the sea ends; from its other walls much more, as they are solid here
    [branch] if (in_ > -1 && in_ < 2)
    {
        float clear = HullSdf(at + up - float3(0, SwellAt(at.xz).x, 0));
        [branch] if (in_ < clear + 0.5)
        {
            const float e = 0.3;
            float2 way = float2(ShutSdf(at + up + float3(e, 0, 0)) - ShutSdf(at + up - float3(e, 0, 0)), ShutSdf(at + up + float3(0, 0, e)) - ShutSdf(at + up - float3(0, 0, e)));
            float2 there = at.xz + way / max(length(way), 0.1) * (max(in_, 0) + 0.3);
            float over = at.y - (BoxSize.w + SwellAt(there).x - RoomLow.w + Patch.SampleLevel(HullSampler, there / (N.xz * Dx), 0).x);
            float fill = 0.75 * max(in_ - 0.2 - 0.8 * clear, over + 0.3 * max(in_, 0)), h = saturate(0.5 + 2.5 * (fill - d));
            d = lerp(fill, d, h) - 0.2 * h * (1 - h);
            d = max(d, over - 0.8 * max(in_, 0) - 10 * smoothstep(0.2, 0.5, in_ - clear));
        }
    }
    Out[id] = clamp(d, -2 * RH, 2 * RH);
}
#endif

#if defined(K_SPRAYLIST)
// Step 7: what is drawn as spray. SOURCE 0: the drops; SOURCE 1: the water itself where it flies over a gap, which the height
// patch cannot show (a lip that breaks, a sheet thrown at the bow). SOURCE 2 (step 6): the bubbles in the water and the foam on it, a list
// of their own for an eye under water (HullBubblesVS.hlsl).
#include "HullSpray.hlsli"
RWStructuredBuffer<Drop> List : register(u0);
RWBuffer<uint> Args : register(u1);                 // of the draw: vertices, instances, 0, 0
#if SOURCE == 0
StructuredBuffer<Diffuse> Parts : register(t0);
#elif SOURCE == 2
StructuredBuffer<Diffuse> Parts : register(t0);
Texture2D<float2> FoamNow : register(t1);           // the foam map: how many bubbles there are under a point, all in all
#else
struct SprayParticle { uint4 A; uint4 B; uint4 C; };        // PStore of PFMT 48
StructuredBuffer<SprayParticle> Particles : register(t0);
StructuredBuffer<int> Top : register(t1);           // K_TOP
StructuredBuffer<int> Count : register(t2);         // particles per cell, for a room
#endif

// 1 beside the ship, 0 over it: the air holds drops back, the ship drives on under them, and they rained on the deck. An open hold
// is filled in the hull's volume, so it counts as deck. Asks how near the hull comes to the line straight down, not how deep that
// line goes: a deck one block thick is nowhere deep, and a panel fills so little of its cell that it is never inside at all.
float OffDeck(float3 pm)
{
    float least = 0.5 * FieldSize.w, near = 1e9, d = 0;     // half a cell; a panel in the middle of its cell is a little nearer
    [loop] for (int i = 0; i < 70 && d < 7 && near > least; i++)
    {
        float s = HullSdf(pm - float3(0, d, 0));
        near = min(near, s);
        d += max(s - least, 0.1);
    }
    return saturate((near / least - 1) / 0.6);
}

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    float3 b, v;
    Drop o;
    float any = (Hash(id.x + 5) & 0xffffff) / 16777216.0;
#if SOURCE == 0
    if ((int)id.x >= NumDiffuse) return;
    Diffuse q = Parts[id.x];
    if (q.PosLife.w <= 0 || q.VelKind.w > 0.5) return;
    b = q.PosLife.xyz * Dx; v = q.VelKind.xyz;
    o.Strength = saturate(LifeLeft(q.PosLife.w) * 2); o.Size = 0.26 + 0.16 * any;
    bool crown = q.VelKind.w < -0.5;
    float old = CROWN_LIFE - q.PosLife.w;
    [flatten] if (crown)
    {
        // Lumps that tear apart as they fly; the small ones among them (see K_DIFFUSE) hang in the air as mist
        o.Size = FELL_LUMPS * lerp(0.3, 0.75, any) * (1 + (any > 0.7 ? 1.0 : 0.35) * min(old, 1.5));
        o.Strength = saturate(old / 0.05) * exp(-0.5 * old) * (any > 0.7 ? 0.35 : 1.5);
    }
#elif SOURCE == 2
    if ((int)id.x >= NumDiffuse) return;
    Diffuse q = Parts[id.x];
    uint number = (uint)(any * 1023);           // it says what the bubble is drawn as (HullBubblesVS.hlsl): one in four as nothing
    if (q.PosLife.w <= 0 || q.VelKind.w < 0.5 || (number & 3) == 3) return;
    b = q.PosLife.xyz * Dx; v = q.VelKind.xyz;
    float deep = max(BoxSize.w - b.y, 0);
    // They grow as they are torn apart and rise: small and dense where they come from, wide and thin near the end. Those of a stream stay thin
    bool vent = q.PosLife.w > VENT_LIFE;
    float life = LifeLeft(q.PosLife.w), old = 1 - saturate(life / (vent ? 1.7 : WhiteTauB.w));
    bool haze = (number & 3) == 0;
    o.Size = (vent ? lerp(0.14, 0.42, old) * (haze ? 1.7 : 1) : lerp(0.34, 0.95, old)) * (0.75 + 0.5 * any);
    o.Strength = saturate(life * 1.5) * lerp(1, 0.45, old) * (q.VelKind.w < 1.5 ? 0.6 : 1);
    // What the ones over it leave of the daylight. As far as these are known: how many under each point of the sea
    int2 texel = (int2)float2(dot(FoamBoxU.xyz, float3(b.xz, 1)), dot(FoamBoxV.xyz, float3(b.xz, 1)));
    float over = all(texel >= 0) && all(texel < FOAM_N) ? FoamNow[texel].y : 0;
    // In a thick cloud fewer do, each for more: drawing all of them there cost as much as the whole sea around the eye
    // And in a room that runs full a fifth: all of them at once in so little water were a wall before the eye
    bool inRoom = RoomPlane.z > 0 && OverRoom(b.xz, 0);
    float share = 1 / (1 + 3.5 * over), drawn = saturate((share * (inRoom ? 0.2 : 1) - frac(any * 1023)) * 5 + (inRoom ? 0.1 : 0.5));
    o.Strength *= haze ? drawn / share * (vent ? 0.45 : 1) : drawn;
    [flatten] if (inRoom) over *= 0.2;          // its light comes off the walls, too
    o.Mist = number + min(exp(-(1.5 * over + 0.12) * min(deep, 4) * 0.7) * (0.8 + 0.4 * frac(any * 7)), 0.99);     // before the point: its own number
#else
    if ((int)id.x >= NumParticles) return;
    float4 p = asfloat(Particles[id.x].A);
    if (p.w == 0) return;
    int2 c = (int2)floor(p.xz);
    if (c.x < 1 || c.y < 1 || c.x >= N.x - 1 || c.y >= N.z - 1) return;
    [branch] if (RoomPlane.z > 0)
    {
        // A few of them, off the rest: a lone one is no surface (K_ROOMFIELD)
        int3 m = clamp((int3)floor(p.xyz), 1, N - 2); int around = 0;
        [unroll] for (int n = 0; n < 27; n++) around += Count[CellIndex(m + int3(n % 3, n / 3 % 3, n / 9) - 1)];
        if (around > 10) return;
    }
    else
    {
        int top = Top[c.x + N.x * c.y];
        if (p.y < (top < 0 ? BoxSize.w / Dx + 1 : top + 0.6)) return;
    }
    b = p.xyz * Dx; v = asfloat(Particles[id.x].B.xyz);
    o.Strength = 1; o.Size = 0.26 + 0.14 * any;
#endif
    // Nothing pops at the box's sides
    float2 size = N.xz * Dx;
#if SOURCE == 0
    if (!crown)
#endif
    o.Strength *= saturate(min(min(b.x, size.x - b.x), min(b.z, size.y - b.z)) / 2);
#if SOURCE == 2
    o.Strength *= inRoom ? 1 - RoomHigh.w : ToSides(b.xz);
#else
    if (RoomPlane.z > 0)
    {
        if (ShutSdf(float3(b.x, b.y + SwellAt(b.xz).x, b.z)) > 0) return;      // the drops in the room only: its floor is no deck
        o.Strength *= 1 - RoomHigh.w;
    }
#if SOURCE == 0
    else if (!crown) o.Strength *= ToSides(b.xz) * OffDeck(b);
#else
    else o.Strength *= ToSides(b.xz) * OffDeck(b);
#endif
#endif
    o.Strength *= min(pow(Dx / 0.5, 3), 1);      // with finer cells a drop stands for less water
    if (o.Strength <= 0.01) return;
#if SOURCE != 2
    o.Mist = smoothstep(7, 16, length(v));          // only fast water is torn into mist
#if SOURCE == 0
    [flatten] if (crown) o.Mist = any > 0.7 ? 6 : 0.4;
#endif
#endif
    o.Pos = float3(b.x, b.y + SwellAt(b.xz).x, b.z);
    o.Vel = v - float3(1, 0, 1) * (HullAt0.xyz + cross(HullSpin.xyz, b)) - float3(PatchParams.w, 0, 0);
    uint at;
    InterlockedAdd(Args[1], 1, at);
    Args[0] = SOURCE == 2 ? 4 : 6;                  // cleared to 0 before: without drops nothing is drawn
    if (at < (SOURCE == 2 ? BUBBLES_MOST : SPRAY_MOST)) List[at] = o;
}
#endif

#if defined(K_TEST)
// P1: a timed test dispatch that writes i * 2 + 1.
RWStructuredBuffer<int> Out : register(u0);

[numthreads(GROUP, 1, 1)]
void __compute_shader(uint3 id : SV_DispatchThreadID)
{
    if ((int)id.x < NumParticles) Out[id.x] = (int)id.x * 2 + 1;
}
#endif
