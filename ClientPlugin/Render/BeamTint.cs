using System;
using ClientPlugin.Bridge;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>
/// M7 fix: the game's light beams (the ReflectorCone* line billboards of spotlight blocks, searchlights and the
/// character's headlamp) are drawn the same in air and in water, so under water they stayed white next to the glow the
/// plugin draws in the water. A beam whose middle is under the sea now takes the glow's colour law
/// (<c>UnderwaterColor x extinction</c>, as in <c>LocalLightsInScatter</c>, scaled so its strongest channel keeps the
/// game's brightness), and every beam is dimmed by the water between the camera and its middle, like the light glare
/// (<see cref="GlareDimming"/>). The sea is taken as a sphere at the mean surface; the swell is ignored.
/// Game thread: the beams are added from the render components' Draw.
/// </summary>
public static class BeamTint
{
    private static readonly MyStringId CharacterCone = MyStringId.GetOrCompute("ReflectorConeCharacter");

    private static volatile WaterSnapshot[] handled = new WaterSnapshot[0];
    private static volatile bool failed;

    // Set around a block's DrawReflectorCone: its beam billboard is local to the grid.
    [ThreadStatic] private static bool inBlock;
    [ThreadStatic] private static MatrixD blockParent;

    /// <summary>The seas the plugin draws, from <see cref="WaterTakeover.Update"/>.</summary>
    public static void Publish(WaterSnapshot[] planets) => handled = planets;

    public static void BeginBlock(MatrixD gridWorld)
    {
        blockParent = gridWorld;
        inBlock = true;
    }

    public static void EndBlock() => inBlock = false;

    /// <summary>World-space line billboards: only the character's headlamp beams are changed.</summary>
    public static void TintWorldLine(MyStringId material, ref Vector4 color, Vector3D origin, Vector3 direction, float length)
    {
        if (material != CharacterCone || failed)
            return;
        Tint(ref color, origin + (Vector3D)direction * (length * 0.5));
    }

    /// <summary>Grid-local line billboards, only while inside a block's DrawReflectorCone.</summary>
    public static void TintLocalLine(ref Vector4 color, Vector3D origin, Vector3 direction, float length)
    {
        if (!inBlock || failed)
            return;
        Vector3D o = Vector3D.Transform(origin, blockParent);
        Vector3D d = Vector3D.TransformNormal((Vector3D)direction, blockParent);
        Tint(ref color, o + d * (length * 0.5));
    }

    private static void Tint(ref Vector4 color, Vector3D middle)
    {
        var planets = handled;
        if (planets.Length == 0)
            return;
        try
        {
            var camera = Sandbox.Game.World.MySector.MainCamera;
            if (camera == null)
                return;
            WaterSnapshot water = planets[0];
            double best = double.MaxValue;
            foreach (var w in planets)
            {
                double h = Math.Abs((middle - w.Center).Length() - w.Radius);
                if (h < best)
                {
                    best = h;
                    water = w;
                }
            }

            var config = Config.Current;
            Vector3 sea = WaterOptics.SeaColorLinear(water, config);
            Vector3 extinction = WaterOptics.Extinction(sea, config);
            double radius = WaterOptics.SurfaceRadius(water, middle);
            // M8: a beam inside a watertight room is in air, and the dry part of the way to it is no water.
            double path = WaterOptics.UnderwaterLength(water.Center, radius, camera.Position, middle);
            bool dry = false;
            if (config.DryRooms)
            {
                var rooms = DryRooms.Current;
                for (int i = 0; i < rooms.Length; i++)
                {
                    path -= rooms[i].Between(ref rooms[i].World, camera.Position, middle);
                    dry |= rooms[i].Volume.IsDry((Vector3)Vector3D.TransformNormal(middle - rooms[i].World.Translation, MatrixD.Transpose(rooms[i].World)));
                }
            }
            Vector3 factor = WaterOptics.Transmit(extinction, Math.Max(path, 0));
            if (!dry && (middle - water.Center).LengthSquared() < radius * radius)
            {
                // The beam is light scattered by the water: the glow's colour.
                Vector3 hue = WaterOptics.InsideColor(sea, config) * extinction;
                float m = Math.Max(hue.X, Math.Max(hue.Y, hue.Z));
                if (m > 0)
                    factor *= hue / m;
            }
            // The game dims a beam by scaling the whole colour, alpha included; do the same with the strongest channel.
            float s = Math.Max(factor.X, Math.Max(factor.Y, factor.Z));
            color = new Vector4(color.X * factor.X, color.Y * factor.Y, color.Z * factor.Z, color.W * s);
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "Light beam tint under water failed; beams are drawn as the game draws them for this session");
        }
    }
}
