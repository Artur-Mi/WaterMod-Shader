// The sea in two steps. This is the first: where it is, on every pixel that shows it, and its swell there. WaterPS.hlsl then lights each
// of those pixels once. In one step it did many of them two to four times: the card works on squares of 2 x 2 pixels, for each triangle
// anew, and far off the sea's triangles are thinner than a pixel.
#include "WaterCommon.hlsli"
#ifdef DRY_ROOMS
#include "DryRooms.hlsli"
#endif

struct SeaPlace
{
    float Depth : SV_Target0;       // how far ahead of the camera (m)
    float4 Swell : SV_Target1;      // the swell's slope and height, for a wave 1 m high
};

SeaPlace __pixel_shader(WaterVertexOut input)
{
#ifdef DRY_ROOMS
    // M8 step 4: no sea inside a watertight room.
    if (DryAt(input.ViewPos))
        discard;
#endif
    SeaPlace o;
    o.Depth = input.Position.w;
    o.Swell = input.Swell;
    return o;
}
