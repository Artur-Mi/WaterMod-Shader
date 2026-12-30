// The simulated hull (M8 step 3): a real ship as a volume of distances in its own frame (Bridge/HullField.cs), where it
// lies in the simulation's box, and the swell over the box. Read by the kernels (HullFluidCS.hlsl with HULL_FIELD) and by
// the debug view HullWater (WaterPS.hlsl), so that the view shows what the simulation uses. Written by Render/HullFluid.cs.
//
// The box is flat: its sea is level at BoxSize.w. The real sea has the swell on it, so a point of the box lies as much
// higher in the world as the swell is there (D10). Box metres: from the box's low corner; x ahead, y up, z to starboard.
#ifndef HULL_FIELD_HLSLI
#define HULL_FIELD_HLSLI

#ifndef HULL_REG
#define HULL_REG b12
#endif

#define FLEET_MOST 8
cbuffer HullField : register(HULL_REG)
{
    float4 FieldX;      // box metres (with the swell) to the volume's cells: dot(xyz, p) + w
    float4 FieldY;
    float4 FieldZ;
    float4 FieldSize;   // xyz: cells of the volume; w: its cell size (m)
    float4 HullAt0;     // xyz: the hull's velocity at the box's low corner (m/s, box axes); w: distance the value 1 stands for (m)
    float4 HullSpin;    // xyz: turning (rad/s, box axes); w: what the bow wave's height nears (m)
    float4 BoxMove;     // the box's move this step, x' = R x + t in cells: (cos, sin) of R about y, t (x, z)
    float4 BoxSize;     // x, z: columns; y: cell size (m); w: the calm sea's level (m)
    float4 SwellX;      // xyz: a metre along the box's x in the swell noise's space; w: wave height (m, 0: no swell)
    float4 SwellZ;      // the same along z; w: how fast the noise point moves along each axis (1/s)
    float4 SwellFrac;   // xyz: the noise point at the box's low corner, from the lattice cell; w: 1 / the sea's diameter (1/m)
    int4 SwellCell;     // xyz: the lattice cell; w: the foam map's texel in quarters of a metre, and over 256 the last map's (HullBox.FoamSizes)
    float4 BoxAxisX;    // for the sea: world metres from the camera to box metres, as the ship is drawn this frame
    float4 BoxAxisY;
    float4 BoxAxisZ;
    float4 PatchParams; // the height patch (step 5): x: from the last step but one (0) to the last (1); y: strength, 0: none; w: how fast the box runs ahead of a ship that brakes (m/s); z: time between them (s)
    float4 FoamBoxU;    // the foam map (step 6), for its kernels: box metres to texels, x * x + y * z + z; w: how far it moved on, in texels of the last map
    float4 FoamBoxV;
    float4 FoamAxisU;   // for the sea: world metres from the camera to texels
    float4 FoamAxisV;
    float4 FoamParams;  // x: what is left of the map's foam since it was written, 0: none; yz: the map's corner (m), so that patterns stay put; w: time since the last map (s)
    float4 RoomLow;     // a room the water bursts into (HullRoom.hlsli): its low and high corner, box metres; w: how high the swell lifts the box's sea now (m)
    float4 RoomHigh;    // w: 0 the simulation's water, 1 the level it has calmed down to
    float4 RoomPlane;   // x: that level (m over the box's floor), or from how deep a sinking ship's air boils up (m); y: the room's number in DryCells, or for how long a ship has been going under (s); z: over 0: the box is around a room, 1 where its sea is the real one, less the further it has gone down with the room; 0: around a ship, -1: where one goes under, -2: that box took over a room's water; w: the box's height (m)
#ifndef HULL_FIELD
    // For the sea only: the ships with light water (Fleet.hlsli)
    float4 FleetHead;   // x: how many
    float4 FleetShips[6 * FLEET_MOST];  // of each: BoxAxisX and BoxAxisZ of its box; texels a metre, columns and rows of its patch, over 0: it makes waves now;
                        // FoamAxisU and FoamAxisV of its foam map; FoamParams.xyz and a texel of that map (m)
#endif
};
#define FELL (RoomPlane.z < -1.1 && RoomPlane.z > -1.4)     // that ship falls into the sea (step 7e): -1.25
#define FELL_LUMPS RoomLow.z                                // how much larger than usual its drops are (1: up to 90 m of waterline)
#define FELL_THROWS RoomLow.w                               // and how fast its size lets it throw water: the root of g times its width
#define FOAM_N 512      // texels each way
#define FOAM_TEXEL (0.25 * (SwellCell.w & 255))     // m: 0.25, and larger around a long ship that goes under
#define FOAM_BEFORE (0.25 * (SwellCell.w >> 8))

// Per column of the box: the swell's height over the box's calm level (m), its slope along x and z, how fast it rises (m/s).
StructuredBuffer<float4> SwellMap : register(t8);
Texture3D<float> HullDistance : register(t9);
#ifndef HULL_SAMPLER
SamplerState HullSampler : register(s2);        // linear, clamped
#define HULL_SAMPLER HullSampler
#endif

static const int NumPrims = 1;                  // there is a hull
#define HULL_STEP 0.25                          // cells: the volume is filtered, a smaller step would only see its rounding

float4 SwellAt(float2 xz)
{
    int2 n = (int2)BoxSize.xz;
    int2 c = clamp((int2)floor(xz / BoxSize.y), 0, n - 1);
    float4 s = SwellMap[c.x + n.x * c.y];
    float2 d = clamp(xz - (c + 0.5) * BoxSize.y, -BoxSize.y, BoxSize.y);
    s.x += dot(s.yz, d);
    return s;
}

// Signed distance to the hull (m), negative inside; pm in metres, box coordinates over the flat sea.
float HullSdf(float3 pm)
{
    float4 p = float4(pm, 1);
    p.y += SwellAt(pm.xz).x;
    float3 q = float3(dot(FieldX, p), dot(FieldY, p), dot(FieldZ, p));
    float3 c = clamp(q, 0.5, FieldSize.xyz - 0.5);
    return HullDistance.SampleLevel(HULL_SAMPLER, c / FieldSize.xyz, 0) * HullAt0.w + length(q - c) * FieldSize.w;
}

// The hull's velocity at a point (m/s) against the flat sea: rising with the swell is standing still.
float3 HullVelAt(float3 pm)
{
    float4 s = SwellAt(pm.xz);
    float3 v = HullAt0.xyz + cross(HullSpin.xyz, float3(pm.x, pm.y + s.x, pm.z));
    v.y -= s.w + dot(s.yz, v.xz);
    return v;
}

#endif
