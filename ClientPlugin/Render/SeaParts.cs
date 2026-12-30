using System;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>
/// Which code the sea's shader needs where on the screen. The card runs a shader the slower the more it could do, also what it skips: with the
/// code for a ship's water and for lamps in it, the whole sea cost half as much again (GTX 1050 Ti, python tools/fluid.py surface). So the
/// screen is cut into rectangles, and each is drawn with the shader that has what is needed there (<see cref="ShaderSet.Sea"/>).
///
/// Only arithmetic, so that tools/fluidbox checks it without the game (command "field"). Runs every frame: no allocation.
/// </summary>
public sealed class SeaParts
{
    public const int Ship = 1, Lamps = 2, Both = Ship | Lamps;
    /// <summary>With <see cref="Ship"/>, on the few frames where something small or a ship falls into the sea: its rings and foam.</summary>
    public const int Falls = 4;
    /// <summary>All of it and the debug views, for the whole screen.</summary>
    public const int Debug = 8, Kinds = 9;

    public struct Piece
    {
        public int X, Y, Width, Height, Parts;
    }

    /// <summary>The pieces of the screen: they cover it all, and none lies on another.</summary>
    public readonly Piece[] Pieces = new Piece[25];
    public int Count;

    private readonly int[] xs = new int[6], ys = new int[6];

    /// <summary>ship, lamps: where they are, in pixels (xmin, ymin, xmax, ymax); empty (<see cref="None"/>) for nowhere.</summary>
    public void Cut(int width, int height, Vector4 ship, Vector4 lamps)
    {
        Edges(xs, width, ship.X, ship.Z, lamps.X, lamps.Z);
        Edges(ys, height, ship.Y, ship.W, lamps.Y, lamps.W);
        Count = 0;
        for (int y = 0; y < 5; y++)
        {
            if (ys[y + 1] <= ys[y])
                continue;
            int first = Count;
            for (int x = 0; x < 5; x++)
            {
                if (xs[x + 1] <= xs[x])
                    continue;
                float midX = (xs[x] + xs[x + 1]) * 0.5f, midY = (ys[y] + ys[y + 1]) * 0.5f;
                int parts = (Inside(ship, width, height, midX, midY) ? Ship : 0) | (Inside(lamps, width, height, midX, midY) ? Lamps : 0);
                if (Count > first && Pieces[Count - 1].Parts == parts)
                    Pieces[Count - 1].Width += xs[x + 1] - xs[x];
                else
                    Pieces[Count++] = new Piece { X = xs[x], Y = ys[y], Width = xs[x + 1] - xs[x], Height = ys[y + 1] - ys[y], Parts = parts };
            }
        }
    }

    /// <summary>The whole pixels of such a rectangle that are on the screen. False: none.</summary>
    public static bool OnScreen(Vector4 rect, int width, int height, out Piece piece)
    {
        int x = Low(rect.X, width), y = Low(rect.Y, height);
        piece = new Piece { X = x, Y = y, Width = High(rect.Z, width) - x, Height = High(rect.W, height) - y };
        return rect.X < rect.Z && rect.Y < rect.W && piece.Width > 0 && piece.Height > 0;
    }

    public void Whole(int width, int height, int parts)
    {
        Count = 1;
        Pieces[0] = new Piece { Width = width, Height = height, Parts = parts };
    }

    public static Vector4 None => new Vector4(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);

    // On even pixels: the card works on squares of 2 x 2, and those at an edge must be the same ones as without it. Outwards.
    private static int Low(float at, int size) => at <= 0 ? 0 : at >= size ? size : (int)at & ~1;
    private static int High(float at, int size) => at <= 0 ? 0 : at >= size ? size : Math.Min(((int)Math.Ceiling(at) + 1) & ~1, size);

    private static void Edges(int[] to, int size, float low0, float high0, float low1, float high1)
    {
        to[0] = 0;
        to[1] = Low(low0, size);
        to[2] = High(high0, size);
        to[3] = Low(low1, size);
        to[4] = High(high1, size);
        to[5] = size;
        for (int i = 2; i < 5; i++)
        for (int j = i; j > 1 && to[j] < to[j - 1]; j--)
            (to[j], to[j - 1]) = (to[j - 1], to[j]);
    }

    private static bool Inside(Vector4 r, int width, int height, float x, float y) =>
        r.X < r.Z && r.Y < r.W && x > Low(r.X, width) && x < High(r.Z, width) && y > Low(r.Y, height) && y < High(r.W, height);

    /// <summary>
    /// Widens rect by the pixels that a box covers: middle and half its edges, from the camera (m). What is behind the camera is cut off first,
    /// so a box around the camera covers the screen.
    /// </summary>
    public static void Cover(ref Vector4 rect, Vector3 middle, Vector3 a, Vector3 b, Vector3 c, ref Matrix viewProj, Vector2 screen)
    {
        for (int i = 0; i < 8; i++)
        {
            Vector4 from = Corner(i, middle, a, b, c, ref viewProj);
            if (from.W >= Near)
                Add(ref rect, from, screen);
            for (int axis = 1; axis < 8; axis <<= 1)
            {
                if ((i & axis) != 0)
                    continue;
                Vector4 to = Corner(i | axis, middle, a, b, c, ref viewProj);
                if (from.W >= Near != to.W >= Near)
                    Add(ref rect, from + (to - from) * ((Near - from.W) / (to.W - from.W)), screen);
            }
        }
    }

    private const float Near = 0.01f;

    private static Vector4 Corner(int i, Vector3 middle, Vector3 a, Vector3 b, Vector3 c, ref Matrix m)
    {
        Vector3 p = middle + ((i & 1) != 0 ? a : -a) + ((i & 2) != 0 ? b : -b) + ((i & 4) != 0 ? c : -c);
        return new Vector4(p.X * m.M11 + p.Y * m.M21 + p.Z * m.M31 + m.M41, p.X * m.M12 + p.Y * m.M22 + p.Z * m.M32 + m.M42, 0,
            p.X * m.M14 + p.Y * m.M24 + p.Z * m.M34 + m.M44);
    }

    private static void Add(ref Vector4 rect, Vector4 at, Vector2 screen)
    {
        float w = Math.Max(at.W, Near * 0.5f), x = (at.X / w * 0.5f + 0.5f) * screen.X, y = (0.5f - at.Y / w * 0.5f) * screen.Y;
        rect = new Vector4(Math.Min(rect.X, x - 1), Math.Min(rect.Y, y - 1), Math.Max(rect.Z, x + 1), Math.Max(rect.W, y + 1));
    }
}
