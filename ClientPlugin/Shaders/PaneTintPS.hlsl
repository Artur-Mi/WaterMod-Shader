// Dark glass under the sea (M8, D23): the game draws its glass after the sea and finds the sea before it, so a window lost its tint where it is
// seen through the sea's surface. Between the sea's two steps, with the first one's maps, each such pane goes into the copies of the scene that the
// sea looks through: what is behind it a fifteenth as bright, and the pane itself in the depth, so that the water on the way ends at it.
#include <Frame.hlsli>

Texture2D<float> SeaDepth : register(t4);           // m ahead, less than 0 from below, 0: no sea here (SeaPlacePS.hlsl)
Texture2D<float4> SeaSwell : register(t22);
Texture2D<float> PaneDepth : register(t31);         // the nearest dark pane, 0: none (GlassMap.cs)

struct PaneOut
{
    float4 Light : SV_Target0;      // times what is there
    float Depth : SV_Depth;         // only where the scene is farther
};

PaneOut __pixel_shader(float4 position : SV_Position)
{
    int3 pixel = int3(position.xy, 0);
    float hw = PaneDepth.Load(pixel);
    if (hw <= 0)
        discard;
    float sea = abs(SeaDepth.Load(pixel));
    // A pane before the sea is the game's own business: it draws that over it. (Not by a hair: on a window at the waterline the pixels beside
    // take their refracted light from here.) The water in a room looks for its panes itself (WaterPS.hlsl); 16: ROOM_WATER in DryRooms.hlsli.
    if (sea > 0 && (compute_depth(hw) < sea - 0.05 || SeaSwell.Load(pixel).w > 8))
        discard;
    PaneOut o;
    o.Light = 0.067;                // PaneLight in WaterPS.hlsl
    o.Depth = hw;
    return o;
}
