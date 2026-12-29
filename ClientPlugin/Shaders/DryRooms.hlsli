// Dry rooms and open holds of ships and bases (M8 step 4): which points near the camera are dry, and how much of a ray is.
// Filled by Render/DryWater.cs from Bridge/DryVolume.cs, whose Along() is the same walk in C#; tools/fluidbox compares
// the two. Only in the shaders compiled with DRY_ROOMS: the plain ones stay as they were.
#ifndef DRY_ROOMS_HLSLI
#define DRY_ROOMS_HLSLI

#ifndef DRY_REG
#define DRY_REG b11
#define DRY_CELLS t7
#endif
#define DRY_STEPS 96            // DryVolume.MaxSteps

cbuffer WaterDryRooms : register(DRY_REG)
{
    int4 DryHead;               // x grids, y 1 = the camera is in a dry room or right beside one, z 1 = there are rooms with water of their own,
                                // w 1 = the camera itself is in a dry one
    float4 DryRow[12];          // three per grid: metres from the camera (world axes) to its cells, dot(xyz, p) + w
    int4 DrySize[4];            // xyz cells, w where the grid's cells start in DryCells
    float4 DryUp[4];            // the sea's up per grid: dot(xyz, cells) + w is a height (m)
    float4 DryLevel[8];         // two per grid: how high the water stands in rooms 2 to 5 and 6 to 9 (step 7b)
    float4 LitLow, LitHigh;     // the flooded room whose light RoomLightVS.hlsl measures: its cells, w its number (0: none) and its grid + 0.9 x how much of
                                // the sky its water has over it (FloodRoom.Sky)
};

#define ROOM_WATER 16           // the w of SeaSwell where the water of such a room is drawn, far over any swell; up to 7 more: how high over the room's level (FloodPS.hlsl)
#define BURST_WATER 32          // and where the simulation's water in one is: then xyz is the surface's normal (BurstPS.hlsl)

// Four cells each. High four bits: 0 wet, 1 dry, from 2 on the number of a room with water of its own, dry above that. Low four bits: the distance
// in cells to the nearest cell with another number.
StructuredBuffer<uint> DryCells : register(DRY_CELLS);

uint DryCell(uint g, int3 c)
{
    uint i = c.x + DrySize[g].x * (c.y + DrySize[g].y * c.z);
    return (DryCells[DrySize[g].w + (i >> 2)] >> ((i & 3) * 8)) & 255;
}

float3 DryPoint(uint g, float3 p)
{
    float4 q = float4(p, 1);
    return float3(dot(DryRow[3 * g], q), dot(DryRow[3 * g + 1], q), dot(DryRow[3 * g + 2], q));
}

float RoomSky() { return LitLow.w > 1 ? saturate(frac(LitHigh.w) / 0.9) : 1; }

uint DryNumber(uint g, int3 c) { return all(c >= 0) && all(c < DrySize[g].xyz) ? DryCell(g, c) >> 4 : 0; }

#ifdef WATER_VOLUME
// The room the simulation floods (D22) with the eye in it: its water stands where the simulation has it and not at the level. All that eye sees up
// to the water's surface is on its own side of that: 1 under water, -1 over it; 0: another room, or none
static float BurstSide = 0;
static uint BurstGrid = 0;
#endif

float RoomLevel(uint g, uint number)
{
#ifdef WATER_VOLUME
    if (BurstSide != 0 && g == BurstGrid && number == (uint)RoomPlane.y) return BurstSide * 1e6;
#endif
    return DryLevel[2 * g + (number - 2) / 4][(number - 2) % 4];
}

// Two level directions that lie still in grid g, s x t along up: for the slope of a room's water, two numbers in SeaSwell
void LevelAxes(uint g, float3 up, out float3 s, out float3 t)
{
    float3 a = abs(DryUp[g].xyz), least = a.x <= a.y && a.x <= a.z ? DryRow[3 * g].xyz : a.y <= a.z ? DryRow[3 * g + 1].xyz : DryRow[3 * g + 2].xyz;
    s = normalize(least - up * dot(least, up));
    t = cross(up, s);
}

// Is this point (metres from the camera) in a dry room, or over the water in one?
bool DryAt(float3 p)
{
    [loop] for (uint g = 0; g < (uint)DryHead.x; g++)
    {
        float3 q = DryPoint(g, p);
        uint number = DryNumber(g, (int3)floor(q));
        if (number == 1)
            return true;
        [branch] if (number > 1)
        {
            if (dot(DryUp[g], float4(q, 1)) > RoomLevel(g, number))
                return true;
        }
    }
    return false;
}

// Is it in a room at all, dry or with water of its own? The sea is in none
bool InRoom(float3 p)
{
    [loop] for (uint g = 0; g < (uint)DryHead.x; g++)
        if (DryNumber(g, (int3)floor(DryPoint(g, p))) > 0)
            return true;
    return false;
}

// Is it in a room with water of its own, wherever that stands?
bool RoomAt(float3 p)
{
    [loop] for (uint g = 0; g < (uint)DryHead.x; g++)
        if (DryNumber(g, (int3)floor(DryPoint(g, p))) > 1)
            return true;
    return false;
}

#ifdef WATER_VOLUME
Texture3D<float> BurstField : register(t13);        // BurstPS.hlsl's RoomField, bound while there is such a room

// p: the eye (metres from the camera)
void FindBurst(float3 p)
{
    [branch] if (DryHead.z <= 0 || RoomPlane.z <= 0) return;
    [loop] for (uint g = 0; g < (uint)DryHead.x; g++)
        [branch] if (DryNumber(g, (int3)floor(DryPoint(g, p))) == (uint)RoomPlane.y)
        {
            float4 q = float4(p, 1);
            float3 at = float3(dot(BoxAxisX, q), dot(BoxAxisY, q) - RoomLow.w, dot(BoxAxisZ, q));
            [branch] if (all(at > RoomLow.xyz) && all(at < RoomHigh.xyz))
            {
                BurstGrid = g;
                BurstSide = BurstField.SampleLevel(LinearSampler, at / float3(BoxSize.x * BoxSize.y, RoomPlane.w, BoxSize.z * BoxSize.y), 0) < 0 ? 1 : -1;
                return;
            }
        }
}

// Of the last DryAlong: where the way is in the water of rooms, from the first of it to the last
static float2 RoomSpan = float2(1e9, -1e9);
#endif

// Metres of dry room on the way o + t d (d of length 1), t from t0 to t1. lead: those before the first water.
float DryAlong(float3 o, float3 d, float t0, float t1, out float lead)
{
    float total = 0;
    lead = 0;
    [loop] for (uint g = 0; g < (uint)DryHead.x; g++)
    {
        float3 q = DryPoint(g, o);
        float3 v = DryPoint(g, o + d) - q;
        v = float3(abs(v.x) < 1e-6 ? 1e-6 : v.x, abs(v.y) < 1e-6 ? 1e-6 : v.y, abs(v.z) < 1e-6 ? 1e-6 : v.z);
        int3 n = DrySize[g].xyz;
        float3 x = -q / v, y = (n - q) / v;
        float3 near = min(x, y), far = max(x, y);
        float a = max(t0, max(near.x, max(near.y, near.z)));
        float b = min(t1, min(far.x, min(far.y, far.z)));
        float least = 0.002 / length(v);
        bool leading = a <= t0;
        float height = dot(DryUp[g], float4(q, 1)), climb = dot(DryUp[g].xyz, v);
        climb = abs(climb) < 1e-6 ? 1e-6 : climb;
        [loop] for (uint i = 0; i < DRY_STEPS && a < b; i++)
        {
            int3 c = clamp((int3)floor(q + v * (a + least)), 0, n - 1);
            uint s = DryCell(g, c);
            int reach = (int)(s & 15) - 1;      // all cells within it have the same number
            float3 border = (float3(v > 0 ? c + reach + 1 : c - reach) - q) / v;
            float next = min(max(min(border.x, min(border.y, border.z)), a + least), b);
            uint number = s >> 4;
            float from = number == 0 ? next : a, to = next;      // the dry part of this stretch
            [branch] if (number > 1)
            {
                float border = clamp((RoomLevel(g, number) - height) / climb, a, next);     // where the way crosses the room's water
                if (climb > 0) from = border;
                else to = border;
#ifdef WATER_VOLUME
                float2 wet = climb > 0 ? float2(a, border) : float2(border, next);
                if (wet.y > wet.x)
                    RoomSpan = float2(min(RoomSpan.x, wet.x), max(RoomSpan.y, wet.y));
#endif
            }
            total += to - from;
            leading = leading && from <= a && to > from;
            if (leading)
                lead = max(lead, to - t0);
            leading = leading && to >= next;
            a = next;
        }
    }
    total = min(total, max(t1 - t0, 0));
    return total;
}

#endif
