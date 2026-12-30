// M8 step 7d (D27): ready-made splashes of small things that fall into the sea. No simulation: where each drop and bubble is, the vertex shaders
// work out from the splash's age and the drop's own number (HullSprayVS.hlsl and HullBubblesVS.hlsl with SPLASH). WaterPS.hlsl draws the foam and
// the rings of waves. The numbers of a splash come from Bridge/Splash.cs, bound by Render/Splashes.cs.
#ifndef SPLASH_HLSLI
#define SPLASH_HLSLI

#define SPLASH_MOST 24          // Splash.Most
#define SPLASH_DROPS 240        // quads in the air for each (Splash.Drops)
#define SPLASH_BUBBLES 128      // quads in the water for each

struct Splash
{
    float3 Pos; float Age;      // from the camera (m, world axes), on the sea with its swell; s
    float3 U; float Size;       // an axis along the sea, fixed in the world; half as wide as what fell (m)
    float3 Way; float Throw;    // what it carries along the sea (m/s); how fast the water is thrown (m/s)
    float Depth;                // how deep it drags air (m)
    float Foam;                 // how long the foam stays (s)
    float Much;                 // 0..1: all of it
    float Seed;                 // its own number, whole
};

cbuffer WaterSplashes : register(b13)
{
    float4 SplashHead;          // x how many
    Splash Splashes[SPLASH_MOST];
};

static const float SPLASH_G = 9.81;

uint SplashHash(uint x) { x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16; return x; }
// Four numbers 0..1 of the n-th drop
float4 SplashRandom(Splash s, uint n)
{
    uint a = SplashHash((uint)s.Seed * 7919 + n * 104729 + 1), b = SplashHash(a + 77);
    return float4(a & 0xffff, a >> 16, b & 0xffff, b >> 16) / 65536.0;
}
// Whoever falls in has all of it around their eyes, too near for a quad: that goes out to arm's length, all around. at: from the eye; reach: m
float3 SplashBeside(float3 at, float reach) { return at * sqrt(1 + reach * reach / max(dot(at, at), 1e-4)); }
// Thrown with speed v, held back by the air (k, 1/s): where after t, and how fast then
float3 SplashFlight(float3 v, float k, float t, float3 up, out float3 now)
{
    float e = exp(-k * t);
    float3 falls = up * (-SPLASH_G / k);
    now = falls + (v - falls) * e;
    return falls * t + (v - falls) * ((1 - e) / k);
}

#endif
