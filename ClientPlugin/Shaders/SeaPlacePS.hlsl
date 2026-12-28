// The sea in two steps. This is the first: where it is, on every pixel that shows it, and its swell there. WaterPS.hlsl then lights each
// of those pixels once. In one step it did many of them two to four times: the card works on squares of 2 x 2 pixels, for each triangle
// anew, and far off the sea's triangles are thinner than a pixel.
#include "WaterCommon.hlsli"
#ifdef DRY_ROOMS
#include "DryRooms.hlsli"
#endif

struct SeaPlace
{
    float Depth : SV_Target0;       // how far ahead of the camera (m); less than 0 where its underside is seen
    float4 Swell : SV_Target1;      // the swell's slope and height, for a wave 1 m high
};

// The triangles run counter-clockwise seen from the air, on every face of the cube (OceanQuadtree.Select), so their front is what a diver
// sees. Only the drawn sea itself can tell: it is flat between its points, a few centimetres off the waves, and at the lens a millimetre is
// ten pixels.
SeaPlace __pixel_shader(WaterVertexOut input, bool below : SV_IsFrontFace)
{
#ifdef DRY_ROOMS
    // M8 step 4: no sea inside a watertight room. Nor in one full of water up to the sea's own level: that has its own surface, and a trough of the
    // sea a hand lower hid it from an eye below: daylight on the ceiling of a dark room.
    if (InRoom(input.ViewPos))
        discard;
#endif
    SeaPlace o;
    o.Depth = below ? -input.Position.w : input.Position.w;
    o.Swell = input.Swell;
    return o;
}
