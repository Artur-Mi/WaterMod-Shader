// The small waves of the open sea: every frame their spectrum (Render/SeaSpectrum.cs) is moved on in time and turned into slopes by
// an inverse Fourier transform, first along the rows (K_ROWS), then along the columns (K_COLUMNS). Three tiles of 256 x 256.
// Written: the slope along the tile's x and z, and both squared. The mip levels then hold the means of the slopes and of the
// squares, so the shader that reads them knows how rough the part is that it cannot see (SeaWaves.hlsli).
#define SEA_N 256
#define SEA_TILES 3

#ifdef SIM_REG              // the prototype
#define SEA_CLOCK SIM_REG
#else
#define SEA_CLOCK b11
#endif
cbuffer SeaClock : register(SEA_CLOCK)
{
    float4 SeaTime;             // x the clock as a part of the period (0..1)
    float4 SeaStep[SEA_TILES];  // x radians per metre from one wave number to the next
};

#ifdef K_ROWS
StructuredBuffer<float4> Waves : register(t0);
RWStructuredBuffer<float2> Half : register(u0);
#else
StructuredBuffer<float2> Half : register(t0);
RWTexture2DArray<float4> Slopes : register(u0);
#endif

groupshared float2 A[SEA_N];
groupshared float2 B[SEA_N];

float2 Times(float2 a, float2 b) { return float2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x); }
float2 Turned(float turns) { float s, c; sincos(6.28318530718 * turns, s, c); return float2(c, s); }

// One of four stages: 64 threads, each four values at a time (Stockham, so nothing has to be put in order).
void Stage(uint j, uint size, bool fromA)
{
    uint k = j % size;
    float2 v[4];
    [unroll] for (uint r = 0; r < 4; r++)
    {
        float2 x = fromA ? A[j + r * 64] : B[j + r * 64];
        v[r] = r == 0 ? x : Times(x, Turned((float)(r * k) / (4 * size)));
    }
    float2 p = v[0] + v[2], q = v[0] - v[2], s = v[1] + v[3], t = v[1] - v[3];
    t = float2(-t.y, t.x);
    float2 o[4] = { p + s, q + t, p - s, q - t };
    uint to = (j / size) * size * 4 + k;
    [unroll] for (uint w = 0; w < 4; w++)
    {
        if (fromA) B[to + w * size] = o[w];
        else A[to + w * size] = o[w];
    }
}

float WaveNumber(uint i) { return i < SEA_N / 2 ? (float)i : (float)i - SEA_N; }

#ifdef K_ROWS
// The slopes' spectrum now: the wave that runs along k and the one that runs against it. Both slopes in one transform, the one
// along z times i.
float2 Now(uint x, uint z, uint tile)
{
    float4 with = Waves[(tile * SEA_N + z) * SEA_N + x];
    float4 against = Waves[(tile * SEA_N + (SEA_N - z) % SEA_N) * SEA_N + (SEA_N - x) % SEA_N];
    float2 turn = Turned(-frac(with.z * SeaTime.x));
    float2 h = Times(with.xy, turn) + Times(float2(against.x, -against.y), float2(turn.x, -turn.y));
    return Times(h, float2(-WaveNumber(z), WaveNumber(x)) * SeaStep[tile].x);
}
#endif

[numthreads(64, 1, 1)]
void __compute_shader(uint3 group : SV_GroupID, uint j : SV_GroupIndex)
{
    uint r;
    [unroll] for (r = 0; r < 4; r++)
    {
        uint i = j + r * 64;
#ifdef K_ROWS
        A[i] = Now(i, group.x, group.y);
#else
        A[i] = Half[(group.y * SEA_N + i) * SEA_N + group.x];
#endif
    }
    GroupMemoryBarrierWithGroupSync();
    Stage(j, 1, true);
    GroupMemoryBarrierWithGroupSync();
    Stage(j, 4, false);
    GroupMemoryBarrierWithGroupSync();
    Stage(j, 16, true);
    GroupMemoryBarrierWithGroupSync();
    Stage(j, 64, false);
    GroupMemoryBarrierWithGroupSync();
    [unroll] for (r = 0; r < 4; r++)
    {
        uint i = j + r * 64;
#ifdef K_ROWS
        Half[(group.y * SEA_N + group.x) * SEA_N + i] = A[i];
#else
        Slopes[uint3(group.x, i, group.y)] = float4(A[i], A[i] * A[i]);
#endif
    }
}
