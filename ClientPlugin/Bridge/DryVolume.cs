using System;
using System.Collections.Generic;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 4: where a grid keeps the sea out, in its own frame: its airtight rooms, and the inside of an open hull as long as
/// its rail stands over the sea. Cells are a quarter of a block (a half or a whole one in very large grids), and the border
/// lies inside the wall; where a window's cell is open to one side, it is at its glass.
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
    private const int MaxFine = 4000000;        // cells; above it they are larger
    public const int MaxSteps = 96;             // of a ray, as in the shader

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

    // Room to work in, kept between builds. One build at a time.
    private static readonly object working = new object();
    private static byte[] kind = new byte[0];
    private static ushort[] spill = new ushort[0];
    private static int[] next = new int[0];
    private static int[] first = new int[0];
    private static readonly List<int> part = new List<int>();

    private const float Quarter = 0.25f;        // cells: heights are counted in steps of this
    private const int LeastRim = 3;             // steps an edge must stand over a cell: less is the cells' own stairs
    private const float Useful = 3;             // m over the sea: no wave gets into an open hold above that

    /// <summary>The airtight rooms only.</summary>
    public static DryVolume Build(DryShape shape) => Build(shape, Vector3.Zero, 0);

    /// <summary>
    /// Null when nothing is dry. The sea is poured over the grid as it lies: water reaches a cell at the height of the
    /// lowest edge on its way there. The cell is dry when that edge stands over the sea and over the cell, or when there is
    /// no way at all (a room). So an open boat is dry inside until its rail goes under, and one with a hole is not.
    /// </summary>
    /// <param name="up">the sea's up in the grid's frame, length 1; zero: airtight rooms only</param>
    /// <param name="level">the sea is where dot(up, p) = level, p in metres of the grid's frame</param>
    public static DryVolume Build(DryShape shape, Vector3 up, float level)
    {
        if (shape == null)
            return null;
        lock (working)
            return Pour(shape, up, level);
    }

    private static DryVolume Pour(DryShape shape, Vector3 up, float level)
    {
        Vector3I n = shape.Size;
        long blocks = (long)n.X * n.Y * n.Z;
        int fine = blocks * 64 <= MaxFine ? 4 : blocks * 8 <= MaxFine ? 2 : 1;
        Vector3I m = n * fine;
        int total = m.X * m.Y * m.Z;
        float cell = shape.Block / fine;
        if (kind.Length < total)
        {
            kind = new byte[total];
            spill = new ushort[total];
            next = new int[total];
        }
        const byte air = 0, wall = 1, maybe = 2, dry = 3;
        const ushort never = ushort.MaxValue;

        // Heights in steps, from the grid's lowest corner
        Vector3 origin = (new Vector3(shape.Min) - 0.5f) * shape.Block;
        float lowest = Vector3.Dot(up, origin), range = 0;
        for (int a = 0; a < 3; a++)
        {
            float reach = up.GetDim(a) * m[a] * cell;
            lowest += Math.Min(reach, 0);
            range += Math.Abs(reach);
        }
        float unit = Math.Max(cell * Quarter, range / 60000);
        Vector3 rise = up * cell / unit;
        float start = (Vector3.Dot(up, origin) - lowest) / unit + 0.5f * (rise.X + rise.Y + rise.Z);
        int Height(int x, int y, int z) => (int)(start + rise.X * x + rise.Y * y + rise.Z * z + 0.5f);
        int levels = (int)(range / unit) + 3;
        float sea = (level - lowest) / unit, most = sea + Useful / unit;

        if (first.Length < levels) first = new int[levels];
        for (int i = 0; i < levels; i++) first[i] = -1;
        int[] step = { 1, m.X, m.X * m.Y }, blockStep = { 1, n.X, n.X * n.Y };
        for (int z = 0, i = 0; z < m.Z; z++)
        for (int y = 0; y < m.Y; y++)
        for (int x = 0; x < m.X; x++, i++)
        {
            int b = x / fine + n.X * (y / fine + n.Y * (z / fine));
            kind[i] = (shape.Sides[b] & DryShape.ClosedBit) != 0 || shape.Walls[b] != 0 && Solid(shape.Walls[b], x % fine, y % fine, z % fine, fine) ? wall : air;
            spill[i] = never;
            if (x == 0 || y == 0 || z == 0 || x == m.X - 1 || y == m.Y - 1 || z == m.Z - 1)
                Reach(i, Height(x, y, z));
        }

        bool Passes(int x, int y, int z, int a, int sign)
        {
            int at = a == 0 ? x : a == 1 ? y : z;
            if (sign > 0 ? at == m[a] - 1 : at == 0) return false;
            if (sign > 0 ? at % fine != fine - 1 : at % fine != 0) return true;
            int b = x / fine + n.X * (y / fine + n.Y * (z / fine));
            return (shape.Sides[sign > 0 ? b : b - blockStep[a]] & (1 << a)) == 0;
        }
        void Reach(int i, int h)
        {
            spill[i] = (ushort)h;
            next[i] = first[h];
            first[h] = i;
        }

        // From the lowest edge up: the first water to come is the lowest that can
        for (int h = 0; h < levels; h++)
            while (first[h] >= 0)
            {
                int i = first[h], x = i % m.X, y = i / m.X % m.Y, z = i / step[2];
                first[h] = next[i];
                for (int a = 0; a < 3; a++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    if (!Passes(x, y, z, a, sign)) continue;
                    int j = i + sign * step[a];
                    if (spill[j] != never || kind[j] == wall) continue;
                    Reach(j, Math.Max(h, Height(x + (a == 0 ? sign : 0), y + (a == 1 ? sign : 0), z + (a == 2 ? sign : 0))));
                }
            }
        for (int z = 0, i = 0; z < m.Z; z++)
        for (int y = 0; y < m.Y; y++)
        for (int x = 0; x < m.X; x++, i++)
        {
            if (kind[i] == wall) continue;
            if (spill[i] == never) { kind[i] = maybe; continue; }
            int h = Height(x, y, z);
            if (h < most && spill[i] - Math.Max(h, sea) >= LeastRim) kind[i] = maybe;
        }

        // The hollow inside a single machine is no room, nor is a nook between blocks
        Vector3I lo = Vector3I.MaxValue, hi = Vector3I.MinValue;
        for (int s = 0; s < total; s++)
        {
            if (kind[s] != maybe) continue;
            part.Clear();
            part.Add(s);
            kind[s] = air;
            int owner = -1;
            bool room = false;
            for (int k = 0; k < part.Count; k++)
            {
                int i = part[k], x = i % m.X, y = i / m.X % m.Y, z = i / step[2];
                int mine = shape.Owner[x / fine + n.X * (y / fine + n.Y * (z / fine))];
                room |= mine == 0 || owner >= 0 && owner != mine;
                owner = mine;
                for (int a = 0; a < 3; a++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    int j = i + sign * step[a];
                    if (!Passes(x, y, z, a, sign) || kind[j] != maybe) continue;
                    kind[j] = air;
                    part.Add(j);
                }
            }
            if (!room || part.Count < fine * fine * fine) continue;
            foreach (int i in part)
            {
                kind[i] = dry;
                var c = new Vector3I(i % m.X, i / m.X % m.Y, i / step[2]);
                lo = Vector3I.Min(lo, c);
                hi = Vector3I.Max(hi, c);
            }
        }
        if (hi.X < lo.X)
            return null;

        // Only as much as is dry, with the walls around it and one wet cell more. A wall's cell is dry beside a dry one: the
        // border lies in the wall and never shows on the dry side.
        lo = Vector3I.Max(lo - 2, Vector3I.Zero);
        Vector3I size = Vector3I.Min(hi + 2, m - 1) - lo + 1;
        var data = new byte[size.X * size.Y * size.Z];
        for (int z = 0, i = 0; z < size.Z; z++)
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++, i++)
        {
            int j = lo.X + x + m.X * (lo.Y + y + m.Y * (lo.Z + z));
            bool isDry = kind[j] == dry;
            if (kind[j] == wall && x > 0 && y > 0 && z > 0 && x < size.X - 1 && y < size.Y - 1 && z < size.Z - 1)
                for (int o = 0; o < 27 && !isDry; o++)
                    isDry = kind[j + o % 3 - 1 + (o / 3 % 3 - 1) * step[1] + (o / 9 - 1) * step[2]] == dry;
            data[i] = (byte)(isDry ? 128 : 0);
        }
        Distances(data, size);
        return new DryVolume(size, cell, origin + new Vector3(lo) * cell, data);
    }

    /// <summary>Is anything solid in this cell of a position, for cells of a quarter, a half (or a whole: then the sides alone count)?</summary>
    private static bool Solid(ulong walls, int x, int y, int z, int fine)
    {
        if (fine == 4)
            return (walls >> (x + 4 * (y + 4 * z)) & 1) != 0;
        return fine == 2 && (walls >> (2 * x + 4 * (2 * y + 4 * 2 * z)) & 0x330033ul) != 0;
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

/// <summary>One grid with dry rooms or a dry hold, as of one tick.</summary>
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
