using System;
using ClientPlugin.Bridge;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>How the square lies that <see cref="FloodSurfaces"/> draws for a room's water. Knows only numbers, so that tools/fluidbox checks it.</summary>
public static class FloodLay
{
    /// <summary>Rooms with water of their own that are drawn at once (FLOOD_MOST in FloodVS.hlsl), and rows of four numbers for them.</summary>
    public const int Most = 16, MostMouths = 32, Rows = 4 * Most + MouthRows * MostMouths;

    /// <summary>Two sides that cover the room, u x v along up (grid frame, m).</summary>
    public static void Lay(in FloodSurface s, Vector3 up, out Vector3 u, out Vector3 v)
    {
        Vector3 a = Vector3.Abs(up), least = a.X <= a.Y && a.X <= a.Z ? Vector3.Right : a.Y <= a.Z ? Vector3.Up : Vector3.Backward;
        u = Vector3.Normalize(least - up * Vector3.Dot(least, up));
        v = Vector3.Cross(up, u);
        u *= Vector3.Dot(Vector3.Abs(u), s.Reach);
        v *= Vector3.Dot(Vector3.Abs(v), s.Reach);
    }

    // ---- where its water meets the sea's, or that of the next room (RoomMouth.hlsli)

    /// <summary>Holes that count for one room's water, and rows for each (ROOM_MOUTHS in RoomMouth.hlsli).</summary>
    public const int Mouths = 8, MouthRows = 3;
    /// <summary>In place of a height: as high as the sea is there.</summary>
    private const float TheSea = 1e9f;

    /// <summary>
    /// The holes of a room at which its water is not as high as what is behind them, three rows each: the hole's middle (m from the camera, world axes) and its
    /// top over the room's level; from there to its side, and its sill over that level; into the room, as long as the slope of the water reaches, and how high it stands behind over that level.
    /// </summary>
    /// <param name="all">the water of that grid's rooms</param>
    /// <param name="simulated">the number of one that the simulation draws, 0: none</param>
    /// <returns>how many</returns>
    public static int LayMouths(FloodSurface[] all, int room, int simulated, Vector3 up, in MatrixD drawn, Vector3D camera, Vector4[] rows, int at)
    {
        ref readonly FloodSurface s = ref all[room];
        int n = 0;
        if (s.Mouths == null) return 0;
        foreach (var m in s.Mouths)
        {
            if (n == Mouths || at + MouthRows * (n + 1) > rows.Length) break;
            float there = m.To == 0 ? s.Sea : float.NaN;
            for (int i = 0; i < all.Length; i++)
                if (m.To != 0 && all[i].Number == m.To && (m.To != simulated && s.Number != simulated)) there = 0.5f * (all[i].Level + s.Level);
            // Behind a door is a dry room, or one the simulation draws. Under water on both sides, or its sill over both: nothing to join. A wave more or less
            if (float.IsNaN(there) || m.High <= s.Level || Math.Max(there + (m.To == 0 ? 1.5f : 0), s.Level) <= m.Low) continue;
            Vector3 into = m.In - up * Vector3.Dot(m.In, up), along = m.Along - up * Vector3.Dot(m.Along, up);
            float reach = MathHelper.Clamp(1.8f * Math.Abs(there - s.Level), 1.2f, 4);
            rows[at + MouthRows * n] = new Vector4((Vector3)(Vector3D.Transform((Vector3D)m.At, drawn) - camera), m.High - s.Level);
            rows[at + MouthRows * n + 1] = new Vector4((Vector3)Vector3D.TransformNormal(along, drawn), m.Low - s.Level);
            rows[at + MouthRows * n + 2] = new Vector4((Vector3)Vector3D.TransformNormal(Vector3.Normalize(into) * reach, drawn), m.To == 0 ? TheSea : there - s.Level);
            n++;
        }
        return n;
    }
}
