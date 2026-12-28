// Reads the small waves of the open sea (SeaWavesCS.hlsl), and what light does on a sea that is rough below what one can see.
// Also compiled by the prototype's picture of the sea (tools/fluidbox/Shaders/SeaPictureCS.hlsl). Needs SEA_SAMPLER, one that repeats.
#ifndef SEA_WAVES_HLSLI
#define SEA_WAVES_HLSLI

#define SEA_TILES 3
#ifndef SEA_MAP
#define SEA_MAP t18
#endif

Texture2DArray<float4> SeaSlopes : register(SEA_MAP);

struct SeaWaves
{
    float3 Slope;       // of all waves a pixel can show
    float3 Long;        // of the longest tile alone: smooth enough to bend what is seen through the water
    float Lost;         // the variance of the slope of those it cannot
    float Break;        // about -1..1: uneven, to break up foam
};

// p: metres from the camera (world axes); dx, dy: how it changes to the next pixel; rows: SeaPlacement.Rows; size: metres per tile;
// strength: of the slopes; rough: the variance of each whole tile.
SeaWaves SeaWavesAt(float3 p, float3 dx, float3 dy, float4 rows[2 * SEA_TILES], float3 size, float strength, float3 rough)
{
    SeaWaves o = (SeaWaves)0;
    // The narrow side of the pixel on the sea decides whether a tile still shows
    float footprint = min(length(dx), length(dy));
    [unroll] for (uint c = 0; c < SEA_TILES; c++)
    {
        float4 a = rows[2 * c], b = rows[2 * c + 1];
        // Beyond this the tile is one even grey: no need to look
        [branch] if (footprint > size[c] * 0.35)
            o.Lost += rough[c] * strength * strength;
        else
        {
            float4 m = SeaSlopes.SampleGrad(SEA_SAMPLER, float3(dot(a.xyz, p) + a.w, dot(b.xyz, p) + b.w, c),
                float2(dot(a.xyz, dx), dot(b.xyz, dx)), float2(dot(a.xyz, dy), dot(b.xyz, dy)));
            float3 slope = (a.xyz * m.x + b.xyz * m.y) * (size[c] * strength);
            o.Slope += slope;
            if (c == 0)
                o.Long = slope;
            o.Lost += max(m.z + m.w - dot(m.xy, m.xy), 0) * strength * strength;
            o.Break += (m.x - m.y) / sqrt(2 * rough[c]) * (c == 0 ? 0.45 : 0.3);
        }
    }
    return o;
}

// ---- light on rough water. variance: that of the slope, both directions together.

// The sea seen flat shows the sides of its waves that lean towards the eye: the normal of the middle one of those.
float3 SeaFacing(float3 n, float3 v, float variance)
{
    float nv = saturate(dot(n, v)), s = sqrt(0.5 * variance);
    float3 flat = v - n * dot(n, v);
    float l = length(flat);
    return l < 1e-4 ? n : normalize(n + flat / l * (s * s / (nv / max(l, 1e-4) + 0.8 * s + 1e-5)));
}

// The part of the light a rough sea mirrors, all its waves together (Bruneton, Neyret, Holzschuch 2010). Calm: Schlick's.
float SeaMirrors(float nv, float variance)
{
    float s = sqrt(0.5 * variance);
    return 0.02 + 0.98 * pow(1 - saturate(nv), 5 * exp(-2.69 * s)) / (1 + 22.7 * s * sqrt(s));
}

// The sun on the waves: how much of its light (on a plane across its rays) comes to the eye from here. l: towards the sun. The
// sun's own disc widens the path a little.
float SeaGlitter(float3 n, float3 v, float3 l, float variance)
{
    float3 h = normalize(v + l);
    float a2 = variance + 0.0008, c2 = max(dot(n, h), 0.01), nv = saturate(dot(n, v));
    c2 *= c2;
    float facets = exp((c2 - 1) / (c2 * a2)) / (3.14159265 * a2 * c2 * c2);
    float f = 0.02 + 0.98 * pow(1 - saturate(dot(v, h)), 5);
    // Seen flat, waves hide one another: never less sea in sight than the sides that lean this way
    return min(f * facets / (4 * sqrt(nv * nv + 0.08 * a2)), 4) * saturate(dot(n, l) * 20 + 0.5);
}

// The air in the game's sky maps is painted weaker and greyer than the air one sees: back to its strength and colour. sky: x how
// much stronger (0: no such air), y the part of grey mixed in.
float3 SeaSky(float3 c, float2 sky)
{
    return max(c - dot(c, float3(0.3, 0.59, 0.11)) * sky.y, 0) * (sky.x / (1 - sky.y));
}

#endif
