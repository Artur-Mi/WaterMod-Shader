using System;
using ClientPlugin.Bridge;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>How the square lies that <see cref="FloodSurfaces"/> draws for a room's water. Knows only numbers, so that tools/fluidbox checks it.</summary>
public static class FloodLay
{
    /// <summary>Rooms with water of their own that are drawn at once (FLOOD_MOST in FloodVS.hlsl), and rows of four numbers for them.</summary>
    public const int Most = 16, Rows = 4 * Most;

    /// <summary>Two sides that cover the room, u x v along up (grid frame, m).</summary>
    public static void Lay(in FloodSurface s, Vector3 up, out Vector3 u, out Vector3 v)
    {
        Vector3 a = Vector3.Abs(up), least = a.X <= a.Y && a.X <= a.Z ? Vector3.Right : a.Y <= a.Z ? Vector3.Up : Vector3.Backward;
        u = Vector3.Normalize(least - up * Vector3.Dot(least, up));
        v = Vector3.Cross(up, u);
        u *= Vector3.Dot(Vector3.Abs(u), s.Reach);
        v *= Vector3.Dot(Vector3.Abs(v), s.Reach);
    }
}
