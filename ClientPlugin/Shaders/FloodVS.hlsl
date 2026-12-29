// M8 step 7b: the water in the flooding rooms of ships and bases (Render/FloodSurfaces.cs): a level square each, and a finer patch at every hole in which
// the water behind it stands higher or lower. FloodPS.hlsl keeps of them what lies in the room.
#define FLOOD_REG b11
#include "FloodMouths.hlsli"
#define PATCH_X 20              // FloodSurfaces.PatchVertices
#define PATCH_Y 12

FloodVertexOut __vertex_shader(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    // Counter-clockwise from above, as the sea's own triangles: Squares' sides and up make a right-handed system
    static const float2 corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
    float3 middle = Squares[4 * instanceId].xyz, u = Squares[4 * instanceId + 1].xyz, v = Squares[4 * instanceId + 2].xyz;
    FloodVertexOut o = (FloodVertexOut)0;
    o.Room.x = instanceId;
    o.Up = normalize(cross(u, v));
    [branch] if (vertexId < 6)
    {
        float2 c = corners[vertexId];
        o.ViewPos = middle + u * c.x + v * c.y;
    }
    else
    {
        vertexId -= 6;
        uint hole = vertexId / (PATCH_X * PATCH_Y * 6), cell = vertexId % (PATCH_X * PATCH_Y * 6);
        [branch] if (hole >= HoleCount(instanceId))
        {
            o.Position = float4(0, 0, -1, 1);       // not one of this room's
            return o;
        }
        RoomMouth m = HoleOf(FirstHole(instanceId) + hole);
        float2 c = corners[cell % 6] * 0.5 + 0.5 + float2(cell / 6 % PATCH_X, cell / (6 * PATCH_X));
        // From behind the wall's end, where the room's cells begin (a quarter of a block at most), closer together near it
        float along = (c.x / PATCH_X * 2 - 1) * (m.Half + m.Reach), into = c.y < 0.5 ? -0.75 : m.Reach * pow((c.y - 1) / (PATCH_Y - 1), 1.5);
        // The other way round where the hole's two axes are left-handed
        if (dot(cross(m.Along, m.In), o.Up) < 0) along = -along;
        float3 p = m.At + m.Along * along;
        p += o.Up * dot(middle - p, o.Up) + m.In * into;
        const float e = 0.1;
        float3 s = normalize(u), t = cross(o.Up, s);
        o.Slope.w = RoomRise(instanceId, o.Up, p);
        o.Slope.xyz = (s * (RoomRise(instanceId, o.Up, p + s * e) - RoomRise(instanceId, o.Up, p - s * e))
            + t * (RoomRise(instanceId, o.Up, p + t * e) - RoomRise(instanceId, o.Up, p - t * e))) / (2 * e);
        o.ViewPos = p + o.Up * o.Slope.w;
        o.Room.y = 1;
    }
    o.Position = mul(float4(o.ViewPos, 1), ViewProj);
    return o;
}
