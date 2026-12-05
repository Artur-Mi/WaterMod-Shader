// Nascente water surface vertex shader (PLAN-NASCENTE.md, N1): one instance per 64 m chunk of a Nascente spring,
// instanced over a shared grid, no vertex buffer. Feeds the same pixel shader as the sea (WaterPS.hlsl).
//
// Nascente puts the corner (x, y) of its spring's plane at Centro + normalize(Origem + Dir x + Frente y - Centro) * (R0 + h)
// (Nascente.Mundo). Per chunk the CPU gives, in double then rounded: the chunk centre on the sphere of radius R0 relative
// to the camera (Pc), the length Lc of (Origem - Centro) + Dir xc + Frente yc, and its direction dirC. The shader then only
// works with offsets of at most 32 cells from the centre, so the error stays below 0.01 mm near the camera and 0.4 mm at
// 4 km, and neighbouring chunks meet without cracks (checked against Nascente.Mundo in double, PLAN-NASCENTE.md D4).
//
// Detailed chunks (slice >= 0): heights, flow and cell codes from the surface texture array (NascenteSurfaceBuilder.cs):
// 35 x 35 texels per slice for the corners -1..33; texel.w is the code of the cell whose lower-left corner it is
// (0 not drawn, 1 water, 2 bank). A vertex none of whose own cells is drawn becomes NaN, which drops its triangles.
// Still lakes (slice -1): one level and a 16-bit mask of 4 x 4 groups of 8 x 8 cells, on a coarse grid (step 8).
#include "WaterCommon.hlsli"

#define NASCENTE_STRIDE 7
#define NASCENTE_CELLS 32

Texture2DArray<float4> NascenteSurface : register(t20);

// Per chunk, NASCENTE_STRIDE float4 in the shared instance buffer (b9):
//  [0] xyz Pc: chunk centre at height 0 (radius R0), camera-relative world; w Lc
//  [1] xyz dirC: unit direction of the chunk centre from the planet centre; w R0
//  [2] xyz the spring's Dir (world axes); w cell size (m)
//  [3] xyz the spring's Frente (world axes); w slice of the surface texture (int bits; -1 = still lake)
//  [4] x lake level (m above R0); y lake mask (int bits); z grid step in cells (int bits: 1 detailed, 8 lake); w unused
//  [5], [6] unused

float4 SurfaceTexel(int2 corner, int slice)
{
    return NascenteSurface.Load(int4(corner + 1, slice, 0));
}

bool CellDrawn(int2 cell, int slice)
{
    cell = clamp(cell, 0, NASCENTE_CELLS - 1);
    return SurfaceTexel(cell, slice).w > 0.5;
}

WaterVertexOut __vertex_shader(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    uint b = instanceId * NASCENTE_STRIDE;
    float4 i0 = Instances[b + 0];
    float4 i1 = Instances[b + 1];
    float4 i2 = Instances[b + 2];
    float4 i3 = Instances[b + 3];
    float4 i4 = Instances[b + 4];
    float3 pc = i0.xyz;
    float lc = i0.w;
    float3 dirC = i1.xyz;
    float r0 = i1.w;
    float3 axisX = i2.xyz;
    float cs = i2.w;
    float3 axisY = i3.xyz;
    int slice = asint(i3.w);
    int step = max(asint(i4.z), 1);

    uint row = NASCENTE_CELLS / step + 1;
    int2 g = int2(vertexId % row, vertexId / row) * step;   // corner index 0..32

    float h;
    float2 flow = 0;
    float2 slope = 0;
    bool keep = false;
    [branch] if (slice >= 0)
    {
        float4 t = SurfaceTexel(g, slice);
        h = t.x;
        flow = t.yz;
        float hE = SurfaceTexel(g + int2(1, 0), slice).x;
        float hW = SurfaceTexel(g - int2(1, 0), slice).x;
        float hN = SurfaceTexel(g + int2(0, 1), slice).x;
        float hS = SurfaceTexel(g - int2(0, 1), slice).x;
        slope = float2(hE - hW, hN - hS) / (2 * cs);
        keep = CellDrawn(g + int2(-1, -1), slice) || CellDrawn(g + int2(0, -1), slice)
            || CellDrawn(g + int2(-1, 0), slice) || CellDrawn(g, slice);
    }
    else
    {
        h = i4.x;
        int mask = asint(i4.y);
        int2 gr = g / 8;   // groups gr - 1 and gr (clamped) touch this vertex
        [unroll] for (int dy = -1; dy <= 0; dy++)
        [unroll] for (int dx = -1; dx <= 0; dx++)
        {
            int2 q = clamp(gr + int2(dx, dy), 0, 3);
            keep = keep || ((mask >> (q.x + q.y * 4)) & 1) != 0;
        }
    }

    // Direction of this corner relative to the chunk centre's, without cancellation (see the header).
    float2 xy = (float2(g) - NASCENTE_CELLS / 2) * cs;
    float3 delta = axisX * xy.x + axisY * xy.y;
    float s = dot(dirC, delta);
    float dd = dot(delta, delta);
    float l = sqrt(lc * lc + 2 * lc * s + dd);
    float dl = (2 * lc * s + dd) / (l + lc);
    float3 dirMinus = (delta - dirC * dl) / l;
    float3 dir = dirC + dirMinus;

    float3 pos = pc + dirMinus * r0 + dir * h;
    // Lifted a little, more with distance, like Nascente's own 3-4 cm: the 2 m grid misses the terrain's detail and the
    // depth buffer loses precision far away (RiverParams.z base, .w per metre of distance).
    pos += dir * (RiverParams.z + RiverParams.w * length(pos));

    WaterVertexOut o;
    o.Position = keep ? mul(float4(pos, 1), ViewProj) : asfloat(0x7fc00000).xxxx;
    o.Normal = dir;
    o.ViewPos = pos;
    o.NoiseOffset = 0;
    o.NoiseCell = 0;
    o.BaseGrad = axisX * slope.x + axisY * slope.y;
    o.Flow = axisX * flow.x + axisY * flow.y;
    return o;
}
