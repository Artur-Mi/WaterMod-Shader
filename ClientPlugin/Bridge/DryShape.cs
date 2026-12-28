using System;
using System.Collections.Generic;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// What holds water back in a grid, as numbers: per block position its closed sides (the game's airtight rules) and, in a
/// quarter of a block, where its real shape is. The shape counts too because no rail, half panel or slope is airtight for
/// the game, and those are what the sides of an open boat are made of. <see cref="DryVolume"/> pours the sea over it.
///
/// Knows only numbers, so that tools/fluidbox checks it without the game. Never changed after it is read.
/// </summary>
public sealed class DryShape
{
    /// <summary>Cells per block edge in <see cref="Walls"/>.</summary>
    public const int Sub = 4;
    public const byte ClosedBit = 8;

    /// <summary>The first position, one outside the grid, and the number of them each way.</summary>
    public readonly Vector3I Min, Size;
    public readonly float Block;
    /// <summary>Bits 1, 2, 4: no water between this position and the next along x, y, z. <see cref="ClosedBit"/>: closed all round.</summary>
    public readonly byte[] Sides;
    /// <summary>A bit per cell, x + 4 (y + 4 z): something solid is in it.</summary>
    public readonly ulong[] Walls;
    /// <summary>A number for the block here, 0: none.</summary>
    public readonly int[] Owner;

    /// <summary>Null when the grid is too large.</summary>
    /// <param name="closed">the block at this position is closed all round (steel, a shut door): no room of its own</param>
    /// <param name="tight">no water passes between these two neighbouring positions</param>
    /// <param name="walls">the solid cells of a position; null: go by the sides only</param>
    /// <param name="owner">a number for the block at a position, 0: none; null: not known</param>
    public static DryShape Read(Vector3I min, Vector3I max, float block, Func<Vector3I, bool> closed, Func<Vector3I, Vector3I, bool> tight,
        Func<Vector3I, ulong> walls = null, Func<Vector3I, int> owner = null)
    {
        min -= 1;                               // a layer of open sea all round
        Vector3I n = max + 1 - min + 1;
        return (long)n.X * n.Y * n.Z > DryVolume.MaxBlocks ? null : new DryShape(min, n, block, closed, tight, walls, owner);
    }

    private DryShape(Vector3I min, Vector3I n, float block, Func<Vector3I, bool> closed, Func<Vector3I, Vector3I, bool> tight, Func<Vector3I, ulong> walls, Func<Vector3I, int> owner)
    {
        Min = min;
        Size = n;
        Block = block;
        int count = n.X * n.Y * n.Z;
        Sides = new byte[count];
        Walls = new ulong[count];
        Owner = new int[count];
        int[] step = { 1, n.X, n.X * n.Y };
        for (int i = 0; owner != null && i < count; i++)
            Owner[i] = owner(At(i));
        for (int i = 0; i < count; i++)
        {
            Vector3I p = At(i);
            int sides = 0;
            for (int a = 0; a < 3; a++)
            {
                if (p[a] - min[a] == n[a] - 1 || owner != null && Owner[i] == 0 && Owner[i + step[a]] == 0) continue;
                var q = p;
                q[a]++;
                if (tight(p, q)) sides |= 1 << a;
            }
            if (owner == null || Owner[i] != 0)
            {
                if (closed(p)) sides |= ClosedBit;
                if (walls != null) Walls[i] = walls(p);
            }
            Sides[i] = (byte)sides;
        }
    }

    private Vector3I At(int i) => Min + new Vector3I(i % Size.X, i / Size.X % Size.Y, i / (Size.X * Size.Y));

    public bool Same(DryShape other)
    {
        if (other == null || other.Min != Min || other.Size != Size || other.Block != Block)
            return false;
        for (int i = 0; i < Sides.Length; i++)
            if (Sides[i] != other.Sides[i] || Walls[i] != other.Walls[i] || Owner[i] != other.Owner[i]) return false;
        return true;
    }

    // ---- shapes to cells

    /// <summary>From a table of <see cref="HullField.CoverageOf"/> with <see cref="Sub"/> cells per edge.</summary>
    public static ulong CellsOf(byte[] coverage)
    {
        ulong cells = 0;
        for (int i = 0; i < coverage.Length; i++)
            if (coverage[i] > 0) cells |= 1ul << i;
        return cells;
    }

    /// <summary>
    /// Marks every cell a triangle touches, so that a surface has no holes. Corners in cells, from the low corner of the
    /// first position; stamp holds size.X x size.Y x size.Z positions.
    /// </summary>
    public static void Stamp(ulong[] stamp, Vector3I size, Vector3 a, Vector3 b, Vector3 c)
    {
        const float hair = 1e-3f;
        Vector3I last = size * Sub - 1;
        Vector3I lo = Vector3I.Max(Vector3I.Floor(Vector3.Min(a, Vector3.Min(b, c)) - hair), Vector3I.Zero);
        Vector3I hi = Vector3I.Min(Vector3I.Floor(Vector3.Max(a, Vector3.Max(b, c)) + hair), last);
        for (int z = lo.Z; z <= hi.Z; z++)
        for (int y = lo.Y; y <= hi.Y; y++)
        for (int x = lo.X; x <= hi.X; x++)
        {
            var middle = new Vector3(x + 0.5f, y + 0.5f, z + 0.5f);
            if (!Touches(a - middle, b - middle, c - middle, 0.5f + hair)) continue;
            stamp[x / Sub + size.X * (y / Sub + size.Y * (z / Sub))] |= 1ul << (x % Sub + Sub * (y % Sub + Sub * (z % Sub)));
        }
    }

    /// <summary>Does a triangle touch the cube of this half edge around 0? No plane parts them.</summary>
    private static bool Touches(Vector3 a, Vector3 b, Vector3 c, float half)
    {
        Vector3 u = b - a, v = c - b, w = a - c;
        if (Parts(Vector3.Cross(u, v), a, b, c, half)) return false;
        for (int i = 0; i < 3; i++)
        {
            Vector3 e = i == 0 ? Vector3.Right : i == 1 ? Vector3.Up : Vector3.Backward;
            if (Parts(e, a, b, c, half) || Parts(Vector3.Cross(e, u), a, b, c, half) || Parts(Vector3.Cross(e, v), a, b, c, half) || Parts(Vector3.Cross(e, w), a, b, c, half))
                return false;
        }
        return true;
    }

    private static bool Parts(Vector3 n, Vector3 a, Vector3 b, Vector3 c, float half)
    {
        float p = Vector3.Dot(n, a), q = Vector3.Dot(n, b), r = Vector3.Dot(n, c), reach = half * (Math.Abs(n.X) + Math.Abs(n.Y) + Math.Abs(n.Z));
        return Math.Min(p, Math.Min(q, r)) > reach || Math.Max(p, Math.Max(q, r)) < -reach;
    }
}
