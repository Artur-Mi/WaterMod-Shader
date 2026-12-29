// What the command "surface" (SurfaceScene.cs) puts around the plugin's real sea shader: a picture of a seabed, a shore, an island and a
// boat with its depth, the same things in the sun's shadow maps, an even sky, and the finished picture as the screen shows it.
cbuffer Test : register(b0)
{
    float4 Right, Up, Ahead;    // of the camera, or of a shadow map; w: half the picture's width and height at 1 m (a shadow map: half its size, m), near plane
    float4 East, Top, North;    // the place's own axes in the world; East.w: the camera's height over the sea; Top.w: 1 / the sea's diameter; North.w 1: things cast shadows on each other and the seabed
    float4 Place;               // x: metres east to the shore, y: how steep it is, z: height of the hill behind it, w: 1 = the island is there
    float4 Sun;                 // xyz: towards the sun, w: exposure
    float4 From;                // xyz: where a shadow map's rays start, w: their length (0: this is the camera's picture)
    float4 BoxLo[24], BoxHi[24];  // in the place's axes (east, up from the sea, north); BoxLo[0].w: how many; BoxHi[0].w 1: with a sky, 2: without its air, a dark one
    float4 PaneLo, PaneHi;        // a window's glass, as thin a box; PaneLo.w: how much of what is behind it it covers (2: a black wall); PaneHi.w: a dark room, how bright its walls are
    float4 BoxTurn;               // the boxes lie turned about the third axis: cos, sin; zw: where their zero is (east, up)
};

struct Corner { float4 Position : SV_Position; float2 At : TEXCOORD0; };
Corner __vertex_shader(uint id : SV_VertexID)
{
    Corner o;
    o.At = float2(id == 2 ? 3 : -1, id == 1 ? 3 : -1);
    o.Position = float4(o.At, 0, 1);       // as far as the sky
    return o;
}

float3 Local(float3 p) { return float3(dot(p, East.xyz), dot(p, Top.xyz) + East.w, dot(p, North.xyz)); }
float Bumps(float2 p) { return sin(p.x * 0.9 + sin(p.y * 0.7)) * sin(p.y * 1.1 + 2 * sin(p.x * 0.33)); }
float Ground(float2 p)
{
    float d = p.x - Place.x + 6 * sin(p.y * 0.05) + 1.5 * sin(p.y * 0.23 + 1);
    float h = d < 0 ? max(d * Place.y, -40) : min(d * Place.y, 3) + Place.z * smoothstep(5, 60, d);
    h += (0.12 * Bumps(p) + 0.3 * Bumps(p * 0.21)) * saturate(1 + h * 0.05);
    float2 q = p - float2(1500, 4000);
    return Place.w > 0 ? max(h, 300 * exp(-dot(q, q) / 250000) - 60) : h;
}
// How far a point lies over the ground, the earth's bend put in
float Over(float3 q) { return q.y + dot(q.xz, q.xz) * Top.w - Ground(q.xz); }

static bool OnBox = false;
float Hit(float3 o, float3 d, float reach, out float3 n, out float3 paint)
{
    float best = reach, before = 0, t = 0;
    n = float3(0, 1, 0); paint = 0;
    [loop] for (uint i = 0; i < 220 && t < reach; i++)
    {
        t = min(From.w > 0 ? reach * (i + 1) / 220.0 : (t + 0.05) * 1.045 + 0.02, reach);
        if (Over(o + d * t) < 0)
        {
            float lo = before, hi = t;
            [loop] for (uint k = 0; k < 16; k++) { float m = 0.5 * (lo + hi); if (Over(o + d * m) < 0) hi = m; else lo = m; }
            best = hi;
            float2 p = (o + d * hi).xz;
            n = normalize(float3(Ground(p - float2(0.05, 0)) - Ground(p + float2(0.05, 0)), 0.1, Ground(p - float2(0, 0.05)) - Ground(p + float2(0, 0.05))));
            paint = (Ground(p) > 1.5 ? float3(0.09, 0.14, 0.05) : float3(0.45, 0.38, 0.27)) * (0.85 + 0.15 * Bumps(p * 7));
            break;
        }
        before = t;
    }
    float2 s = o.xy - BoxTurn.zw;
    o.xy = float2(dot(s, BoxTurn.xy), dot(s, float2(-BoxTurn.y, BoxTurn.x))); d.xy = float2(dot(d.xy, BoxTurn.xy), dot(d.xy, float2(-BoxTurn.y, BoxTurn.x)));
    float3 m = 0;
    [loop] for (uint b = 0; b < (uint)BoxLo[0].w; b++)
    {
        float3 a = (BoxLo[b].xyz - o) / d, c = (BoxHi[b].xyz - o) / d, near = min(a, c), far = max(a, c);
        float in_ = max(near.x, max(near.y, near.z)), out_ = min(far.x, min(far.y, far.z));
        if (in_ > 0.01 && in_ < out_ && in_ < best)
        {
            best = in_; OnBox = true;
            n = m = -sign(d) * (near == in_);
            paint = b % 2 ? float3(0.7, 0.7, 0.68) : float3(0.05, 0.13, 0.35);
            [branch] if (b >= 4 || BoxLo[0].w > 8)      // all of a ship
            {
                // Tiles of a metre in the flooded room
                int3 tile = (int3)floor(o + d * in_ + 100 - n * 0.01);
                paint = lerp(0.22, 0.5, (tile.x + tile.y + tile.z) & 1);
                if (BoxLo[0].w > 8) paint = paint * 0.2 + 0.07;      // a ship's plates
            }
        }
    }
    if (OnBox) n = float3(m.x * BoxTurn.x - m.y * BoxTurn.y, m.x * BoxTurn.y + m.y * BoxTurn.x, m.z);
    [branch] if (PaneLo.w > 1)
    {
        float3 a = (PaneLo.xyz - o) / d, c = (PaneHi.xyz - o) / d, near = min(a, c), far = max(a, c);
        float in_ = max(near.x, max(near.y, near.z));
        if (in_ > 0.01 && in_ < min(far.x, min(far.y, far.z)) && in_ < best) { best = in_; paint = 0; }
    }
    return best;
}

#ifdef TEST_SCENE
Texture2D<float> Mask : register(t0);       // of the sun's shadows: the game's, or what the plugin made of it
struct Seen { float4 Color : SV_Target0; float Depth : SV_Depth; };
Seen __pixel_shader(Corner i)
{
    float3 d = normalize(Ahead.xyz + Right.xyz * (i.At.x * Right.w) + Up.xyz * (i.At.y * Up.w)), n, paint;
    float t = Hit(float3(0, East.w, 0), float3(dot(d, East.xyz), dot(d, Top.xyz), dot(d, North.xyz)), 9000, n, paint);
    Seen o;
    float3 sun = float3(dot(Sun.xyz, East.xyz), dot(Sun.xyz, Top.xyz), dot(Sun.xyz, North.xyz));
    float lit = saturate(dot(n, sun));
    if (North.w > 0)
        lit *= lerp(0.05, 1, Mask.Load(int3(i.Position.xy, 0)));        // as Lighting/LightDir.hlsl, with the tool's shadowFadeout
    o.Color = float4(paint * (OnBox && PaneHi.w > 0 ? 0.5 * PaneHi.w : lit * 3 + 0.5), 1);
    if (t >= 9000 && BoxHi[0].w > 0) o.Color.rgb = lerp(float3(0.75, 0.85, 1), float3(0.16, 0.33, 0.75), sqrt(saturate(dot(d, Top.xyz)))) * (BoxHi[0].w > 1 ? 0.002 : 0.9);      // as TEST_AIR
    o.Depth = t < 9000 ? Ahead.w / (t * dot(d, Ahead.xyz)) : 0;
    return o;
}
#endif

#ifdef TEST_GLASS
// A pane with a little light of its own, for the sum the game makes of all glass: colour and weight, and how much is covered
struct Glass { float4 Sum : SV_Target0; float4 Cover : SV_Target1; float Depth : SV_Depth; };
Glass __pixel_shader(Corner i)
{
    float3 d = normalize(Ahead.xyz + Right.xyz * (i.At.x * Right.w) + Up.xyz * (i.At.y * Up.w)), l = float3(dot(d, East.xyz), dot(d, Top.xyz), dot(d, North.xyz));
    float3 o = float3(0, East.w, 0), a = (PaneLo.xyz - o) / l, c = (PaneHi.xyz - o) / l, near = min(a, c), far = max(a, c);
    float t = max(near.x, max(near.y, near.z));
    if (PaneLo.w <= 0 || t < 0.01 || t > min(far.x, min(far.y, far.z))) discard;
    Glass g;
    g.Sum = float4(PaneLo.w < 1 ? float3(0.008, 0.01, 0.012) : 0, PaneLo.w) * 0.7;
    g.Cover = PaneLo.w;
    g.Depth = Ahead.w / (t * dot(d, Ahead.xyz));
    return g;
}
#endif

#ifdef TEST_RESOLVE
Texture2D<float4> Sum : register(t0);
Texture2D<float> Cover : register(t1);
float4 __pixel_shader(Corner i) : SV_Target0
{
    float4 s = Sum.Load(int3(i.Position.xy, 0));
    float left = Cover.Load(int3(i.Position.xy, 0));
    return float4(s.rgb / max(s.a, 1e-3) * (1 - left), left);
}
#endif

#ifdef TEST_SHADOW
float __pixel_shader(Corner i) : SV_Depth
{
    float3 n, paint, p = From.xyz + Right.xyz * (i.At.x * Right.w) + Up.xyz * (i.At.y * Up.w), d = Ahead.xyz;
    return Hit(Local(p), float3(dot(d, East.xyz), dot(d, Top.xyz), dot(d, North.xyz)), From.w, n, paint) / From.w;
}
#endif

#ifdef TEST_SHOW
Texture2D<float4> Picture : register(t0);
float4 __pixel_shader(Corner i) : SV_Target0
{
    float3 c = Picture.Load(int3(i.Position.xy, 0)).rgb * Sun.w;
    c = c * (2.51 * c + 0.03) / (c * (2.43 * c + 0.59) + 0.14);
    return float4(pow(saturate(c), 1 / 2.2), 1);
}
#endif

#ifdef TEST_AIR
#define SEA_AIR_MAP
#include "SeaAir.hlsli"
float4 __pixel_shader(Corner i) : SV_Target0
{
    float3 d = SeaAirDirection(i.Position.xy / SEA_AIR_SIZE, Top.xyz);
    float up = saturate(dot(d, Top.xyz)), at = saturate(dot(d, Sun.xyz));
    float3 c = lerp(float3(0.75, 0.85, 1), float3(0.16, 0.33, 0.75), pow(up, 0.5)) * 0.9 + float3(1, 0.8, 0.5) * pow(at, 40);
    uint2 p = (uint2)i.Position.xy;
    return float4(c, p.y == 0 && p.x < 3 ? float3(0.35, 0.5, 0.8)[p.x] : 1);
}
#endif
