using System;
using System.Collections.Generic;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 4: where a grid is watertight, in its own frame. A cell is dry when the sea cannot flow into it from outside.
/// Cells are half a block, so that the border lies in the middle of a closed wall and never shows on either side of it;
/// where a window's cell is open to one side, the border is at its glass.
///
/// Each cell also holds how far away the nearest cell of the other kind is (in cells, diagonals count 1), so that a ray
/// crosses a room in a few steps. The shader's DryRooms.hlsli does the same walk as <see cref="Along"/>.
///
/// Knows only numbers, so that tools/fluidbox checks it without the game. Never changed after it is built.
/// </summary>
public sealed class DryVolume
{
    /// <summary>Largest grid looked at, in blocks of its bounding box.</summary>
    public const int MaxBlocks = 2000000;
    private const int MaxFine = 4000000;        // cells; above it a cell is a whole block
    public const int MaxSteps = 64;             // of a ray, as in the shader

    public readonly Vector3I Size;
    /// <summary>Cell size (m).</summary>
    public readonly float Cell;
    /// <summary>The low corner of the first cell, grid frame (m).</summary>
    public readonly Vector3 Origin;
    /// <summary>128 = dry, plus the distance to the other kind (1 to 127). x runs fastest, then y.</summary>
    public readonly byte[] Data;

    private DryVolume(Vector3I size, float cell, Vector3 origin, byte[] data)
    {
        Size = size;
        Cell = cell;
        Origin = origin;
        Data = data;
    }

    /// <summary>Null when nothing is dry.</summary>
    /// <param name="closed">the block at this position is closed all round (steel, a shut door): no room of its own</param>
    /// <param name="tight">no water passes between these two neighbouring positions</param>
    public static DryVolume Build(Vector3I min, Vector3I max, float blockSize, Func<Vector3I, bool> closed, Func<Vector3I, Vector3I, bool> tight)
    {
        min -= 1;                               // a layer of open sea all round
        Vector3I n = max + 1 - min + 1;
        if ((long)n.X * n.Y * n.Z > MaxBlocks)
            return null;
        const byte unknown = 0, sea = 1, wall = 2, room = 3;
        var kind = new byte[n.X * n.Y * n.Z];
        int[] step = { 1, n.X, n.X * n.Y };
        var stack = new Stack<int>();
        kind[0] = sea;
        stack.Push(0);
        while (stack.Count > 0)
        {
            int i = stack.Pop();
            var p = new Vector3I(i % n.X, i / n.X % n.Y, i / step[2]);
            for (int a = 0; a < 3; a++)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var q = p;
                q[a] += sign;
                if (q[a] < 0 || q[a] >= n[a]) continue;
                int j = i + sign * step[a];
                if (kind[j] != unknown || tight(min + p, min + q)) continue;
                kind[j] = sea;
                stack.Push(j);
            }
        }
        bool any = false;
        for (int i = 0; i < kind.Length; i++)
        {
            if (kind[i] != unknown) continue;
            kind[i] = closed(min + new Vector3I(i % n.X, i / n.X % n.Y, i / step[2])) ? wall : room;
            any |= kind[i] == room;
        }
        if (!any)
            return null;

        int fine = (long)n.X * n.Y * n.Z * 8 <= MaxFine ? 2 : 1;
        Vector3I m = n * fine, lo = Vector3I.MaxValue, hi = Vector3I.MinValue;
        // A wall is dry on the side of a room
        bool Dry(int x, int y, int z)
        {
            var b = new Vector3I(x / fine, y / fine, z / fine);
            int i = b.X + n.X * (b.Y + n.Y * b.Z);
            if (kind[i] != wall) return kind[i] == room;
            var c = new Vector3I(x, y, z);
            for (int a = 0; a < 3; a++)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                if (fine == 2 && c[a] % 2 == 0 == sign > 0) continue;
                if (kind[i + sign * step[a]] == room) return true;      // never outside the array: the outer layer is sea
            }
            return false;
        }
        for (int z = fine; z < m.Z - fine; z++)
        for (int y = fine; y < m.Y - fine; y++)
        for (int x = fine; x < m.X - fine; x++)
            if (Dry(x, y, z))
            {
                lo = Vector3I.Min(lo, new Vector3I(x, y, z));
                hi = Vector3I.Max(hi, new Vector3I(x, y, z));
            }
        // Only as much as is dry, with one wet cell around it
        lo -= 1;
        Vector3I size = hi + 1 - lo + 1;
        var data = new byte[size.X * size.Y * size.Z];
        for (int z = 1, i; z < size.Z - 1; z++)
        for (int y = 1; y < size.Y - 1; y++)
        for (int x = 1; x < size.X - 1; x++)
        {
            i = x + size.X * (y + size.Y * z);
            data[i] = (byte)(Dry(lo.X + x, lo.Y + y, lo.Z + z) ? 128 : 0);
        }
        Distances(data, size);
        float cell = blockSize / fine;
        return new DryVolume(size, cell, (new Vector3(min) - 0.5f) * blockSize + new Vector3(lo) * cell, data);
    }

    /// <summary>Two passes over the volume are exact when diagonal steps count 1.</summary>
    private static void Distances(byte[] data, Vector3I size)
    {
        for (int i = 0; i < data.Length; i++) data[i] |= 127;
        for (int pass = 0; pass < 2; pass++)
        {
            int sign = pass == 0 ? -1 : 1;
            for (int k = 0; k < data.Length; k++)
            {
                int i = pass == 0 ? k : data.Length - 1 - k, x = i % size.X, y = i / size.X % size.Y, z = i / (size.X * size.Y);
                int best = data[i] & 127, kind = data[i] & 128;
                for (int o = 0; o < 27; o++)
                {
                    int dx = o % 3 - 1, dy = o / 3 % 3 - 1, dz = o / 9 - 1;
                    int ahead = dz != 0 ? dz : dy != 0 ? dy : dx;
                    if (ahead == 0) continue;
                    int qx = x + dx, qy = y + dy, qz = z + dz;
                    if (qx < 0 || qy < 0 || qz < 0 || qx >= size.X || qy >= size.Y || qz >= size.Z) continue;
                    int q = data[qx + size.X * (qy + size.Y * qz)];
                    if ((q & 128) != kind) best = 1;            // half the neighbours have no distance yet, but all a kind
                    else if (ahead == sign) best = Math.Min(best, (q & 127) + 1);
                }
                data[i] = (byte)(kind | Math.Min(best, 127));
            }
        }
    }

    /// <summary>What a point of the grid frame lies in; 0 outside the volume.</summary>
    public byte At(Vector3 p)
    {
        Vector3I c = Vector3I.Floor((p - Origin) / Cell);
        if (c.X < 0 || c.Y < 0 || c.Z < 0 || c.X >= Size.X || c.Y >= Size.Y || c.Z >= Size.Z)
            return 0;
        return Data[c.X + Size.X * (c.Y + Size.Y * c.Z)];
    }

    public bool IsDry(Vector3 p) => At(p) >= 128;

    /// <summary>In a dry cell or right beside one.</summary>
    public bool IsNear(Vector3 p)
    {
        byte v = At(p);
        return v >= 128 || v == 1;
    }

    /// <summary>Metres of dry cells on the way o + t d (grid frame, d of length 1), t from t0 to t1. lead: those before the first wet one.</summary>
    public float Along(Vector3 o, Vector3 d, float t0, float t1, out float lead)
    {
        lead = 0;
        Vector3 q = (o - Origin) / Cell, v = d / Cell;
        float a = t0, b = t1;
        for (int i = 0; i < 3; i++)
        {
            float w = v.GetDim(i);
            if (Math.Abs(w) < 1e-6f) w = 1e-6f;
            v.SetDim(i, w);
            float x = -q.GetDim(i) / w, y = (Size[i] - q.GetDim(i)) / w;
            a = Math.Max(a, Math.Min(x, y));
            b = Math.Min(b, Math.Max(x, y));
        }
        float sum = 0, least = 0.002f * Cell;
        bool leading = a <= t0;
        for (int n = 0; n < MaxSteps && a < b; n++)
        {
            Vector3 p = q + v * (a + least);
            Vector3I c = Vector3I.Clamp(Vector3I.Floor(p), Vector3I.Zero, Size - 1);
            byte s = Data[c.X + Size.X * (c.Y + Size.Y * c.Z)];
            int reach = (s & 127) - 1;          // all cells within it are of the same kind
            float next = b;
            for (int i = 0; i < 3; i++)
                next = Math.Min(next, ((v.GetDim(i) > 0 ? c[i] + reach + 1 : c[i] - reach) - q.GetDim(i)) / v.GetDim(i));
            next = Math.Min(Math.Max(next, a + least), b);
            if (s >= 128)
                sum += next - a;
            else
                leading = false;
            if (leading) lead = next - t0;
            a = next;
        }
        return sum;
    }

    public bool Same(DryVolume other)
    {
        if (other == null || other.Size != Size || other.Origin != Origin || other.Cell != Cell)
            return false;
        for (int i = 0; i < Data.Length; i++)
            if (Data[i] != other.Data[i]) return false;
        return true;
    }
}

/// <summary>One grid with watertight rooms, as of one tick.</summary>
public struct DryGrid
{
    public long GridId;
    /// <summary>The renderer's root object of the grid.</summary>
    public uint RenderId;
    public MatrixD World;
    public DryVolume Volume;

    /// <summary>Dry metres between two points of the world.</summary>
    public float Between(ref MatrixD world, Vector3D from, Vector3D to)
    {
        Vector3D d = to - from;
        double length = d.Normalize();
        if (length < 1e-3)
            return 0;
        MatrixD turn = MatrixD.Transpose(world);
        return Volume.Along((Vector3)Vector3D.TransformNormal(from - world.Translation, turn), (Vector3)Vector3D.TransformNormal(d, turn), 0, (float)length, out _);
    }
}
