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
    /// <summary>Only near dry rooms, on the frames where water stands in one: how that is lit. Beside a ship this code cost as much as her waves and foam, unused.</summary>
    public const int Flood = 8;
    /// <summary>All of it and the debug views, for the whole screen.</summary>
    public const int Debug = 16, Kinds = 17;

    public struct Piece
    {
        public int X, Y, Width, Height, Parts;
    }

    // Tiles: where a ship's water is, is marked on them, so that ships far apart and a trail across the screen do not make all between them dear
    private const int Columns = 32, Rows = 20;
    private readonly uint[] marks = new uint[Rows];
    private int width, height, tileX, tileY;

    /// <summary>The pieces of the screen: they cover it all, and none lies on another.</summary>
    public readonly Piece[] Pieces = new Piece[Columns * Rows];
    public int Count;
    /// <summary>How much of the screen is drawn with a ship's code (0..1).</summary>
    public float ShipShare;

    /// <summary>A new frame: nothing is marked.</summary>
    public void Start(int screenWidth, int screenHeight)
    {
        width = screenWidth;
        height = screenHeight;
        tileX = Tile(width, Columns);
        tileY = Tile(height, Rows);
        Array.Clear(marks, 0, Rows);
    }

    // Whole squares of 2 x 2 pixels, as Low and High
    private static int Tile(int size, int most) => Math.Max(((size + most - 1) / most + 1) & ~1, 2);

    /// <summary>A ship's waves or foam can be on these pixels (xmin, ymin, xmax, ymax); empty (<see cref="None"/>) for nowhere.</summary>
    /// <returns>some of them are on the screen</returns>
    public bool Mark(Vector4 rect)
    {
        if (!Tiles(rect, out uint bits, out int first, out int last))
            return false;
        for (int y = first; y <= last; y++)
            marks[y] |= bits;
        return true;
    }

    private bool Tiles(Vector4 rect, out uint bits, out int first, out int last)
    {
        bits = 0;
        first = 0;
        last = -1;
        if (!OnScreen(rect, width, height, out Piece p))
            return false;
        int from = p.X / tileX, to = (p.X + p.Width - 1) / tileX;
        bits = (to == 31 ? uint.MaxValue : (1u << (to + 1)) - 1) & ~((1u << from) - 1);
        first = p.Y / tileY;
        last = (p.Y + p.Height - 1) / tileY;
        return true;
    }

    /// <summary>After the marks. lamps: where their light is, as for <see cref="Mark"/>.</summary>
    public void Cut(Vector4 lamps)
    {
        Tiles(lamps, out uint lampBits, out int lampFirst, out int lampLast);
        Count = 0;
        long ships = 0;
        for (int y = 0; y * tileY < height;)
        {
            uint ship = marks[y], lamp = y >= lampFirst && y <= lampLast ? lampBits : 0;
            int below = y + 1;
            while (below * tileY < height && marks[below] == ship && (below >= lampFirst && below <= lampLast ? lampBits : 0) == lamp) below++;
            int top = y * tileY, tall = Math.Min(below * tileY, height) - top;
            for (int x = 0; x * tileX < width;)
            {
                int parts = PartsAt(ship, lamp, x), next = x + 1;
                while (next * tileX < width && PartsAt(ship, lamp, next) == parts) next++;
                int left = x * tileX, wide = Math.Min(next * tileX, width) - left;
                Pieces[Count++] = new Piece { X = left, Y = top, Width = wide, Height = tall, Parts = parts };
                if ((parts & Ship) != 0) ships += (long)wide * tall;
                x = next;
            }
            y = below;
        }
        ShipShare = (float)(ships / Math.Max((double)width * height, 1));
    }

    private static int PartsAt(uint ship, uint lamp, int x) => ((ship >> x & 1) != 0 ? Ship : 0) | ((lamp >> x & 1) != 0 ? Lamps : 0);

    /// <summary>The whole pixels of such a rectangle that are on the screen. False: none.</summary>
    public static bool OnScreen(Vector4 rect, int width, int height, out Piece piece)
    {
        int x = Low(rect.X, width), y = Low(rect.Y, height);
        piece = new Piece { X = x, Y = y, Width = High(rect.Z, width) - x, Height = High(rect.W, height) - y };
        return rect.X < rect.Z && rect.Y < rect.W && piece.Width > 0 && piece.Height > 0;
    }

    public void Whole(int screenWidth, int screenHeight, int parts)
    {
        Count = 1;
        ShipShare = 1;
        Pieces[0] = new Piece { Width = screenWidth, Height = screenHeight, Parts = parts };
    }

    public static Vector4 None => new Vector4(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);

    // On even pixels: the card works on squares of 2 x 2, and those at an edge must be the same ones as without it. Outwards.
    private static int Low(float at, int size) => at <= 0 ? 0 : at >= size ? size : (int)at & ~1;
    private static int High(float at, int size) => at <= 0 ? 0 : at >= size ? size : Math.Min(((int)Math.Ceiling(at) + 1) & ~1, size);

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
