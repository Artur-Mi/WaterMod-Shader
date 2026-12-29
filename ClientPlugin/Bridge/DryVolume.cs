using System;
using System.Collections.Generic;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 4: where a grid keeps the sea out, in its own frame: its airtight rooms, and the inside of an open hull as long as
/// its rail stands over the sea. Cells are a quarter of a block (a half or a whole one in very large grids), and the border
/// lies inside the wall; where a window's cell is open to one side, it is at its glass.
///
/// Since step 7b a room may hold water of its own (<see cref="Flood"/>): its cells carry its number, and a point in it is dry when it
/// is over that room's level. The levels change every tick and are no part of the volume (<see cref="DryLevels"/>).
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
    /// <summary>
    /// The high four bits: 0 wet, 1 dry, from 2 on the number of a room with water of its own; the low four: how many cells away the nearest of
    /// another number is (1 to 15). x runs fastest, then y.
    /// </summary>
    public readonly byte[] Data;
    /// <summary>The rooms with water of their own, null: none. The volume never changes, but these fill and drain (game thread).</summary>
    public readonly Flood Flood;

    private DryVolume(Vector3I size, float cell, Vector3 origin, byte[] data, Flood flood)
    {
        Flood = flood;
        Size = size;
        Cell = cell;
        Origin = origin;
        Data = data;
    }

    /// <summary>For a part that broke off the grid, whose blocks are where they were in it.</summary>
    public DryVolume Copy() => new DryVolume(Size, Cell, Origin, Data, Flood?.Copy());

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
    /// <param name="flooding">rooms that changed since the reading before fill and drain slowly (step 7b); false: at once</param>
    /// <param name="before">the reading before, null: nothing was dry</param>
    /// <param name="waters">what its flooding rooms hold (m3), as <see cref="Flood.Waters"/></param>
    public static DryVolume Build(DryShape shape, Vector3 up, float level, bool flooding = false, DryVolume before = null, double[] waters = null)
    {
        if (shape == null)
            return null;
        lock (working)
            return Pour(shape, up, level, flooding, before, waters);
    }

    private static DryVolume Pour(DryShape shape, Vector3 up, float level, bool flooding, DryVolume before, double[] waters)
    {
        Vector3I n = shape.Size;
        long blocks = (long)n.X * n.Y * n.Z;
        int fine = blocks * 64 <= MaxFine ? 4 : blocks * 8 <= MaxFine ? 2 : 1;
        Vector3I m = n * fine;
        int total = m.X * m.Y * m.Z;
        float cell = shape.Block / fine;
        var lattice = new DryLattice(shape, fine);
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
        int[] step = { 1, m.X, m.X * m.Y };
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
                    if (!lattice.Passes(x, y, z, a, sign)) continue;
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
                    if (!lattice.Passes(x, y, z, a, sign) || kind[j] != maybe) continue;
                    kind[j] = air;
                    part.Add(j);
                }
            }
            if (!room || part.Count < fine * fine * fine) continue;
            foreach (int i in part)
                kind[i] = dry;
        }
        byte[] rooms = null;
        var flood = flooding ? Flood.Find(lattice, kind, before, waters, up, level, out rooms) : null;
        int Number(int i) => rooms != null ? rooms[i] : kind[i] == dry ? 1 : 0;
        Vector3I lo = Vector3I.MaxValue, hi = Vector3I.MinValue;
        for (int i = 0; i < total; i++)
        {
            if (Number(i) == 0) continue;
            var c = new Vector3I(i % m.X, i / m.X % m.Y, i / step[2]);
            lo = Vector3I.Min(lo, c);
            hi = Vector3I.Max(hi, c);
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
            int number = Number(j);
            if (kind[j] == wall && x > 0 && y > 0 && z > 0 && x < size.X - 1 && y < size.Y - 1 && z < size.Z - 1)
                for (int o = 0; o < 27 && number != 1; o++)
                {
                    int beside = Number(j + o % 3 - 1 + (o / 3 % 3 - 1) * step[1] + (o / 9 - 1) * step[2]);
                    number = beside == 1 ? 1 : Math.Max(number, beside);
                }
            data[i] = (byte)(number << 4);
        }
        Distances(data, size);
        // The same cells stay the same array: nothing to send to the GPU again
        if (before != null && before.Size == size && before.Cell == cell && before.Origin == origin + new Vector3(lo) * cell && SameCells(before.Data, data))
            data = before.Data;
        return new DryVolume(size, cell, origin + new Vector3(lo) * cell, data, flood);
    }

    /// <summary>Is anything solid in this cell of a position, for cells of a quarter, a half (or a whole: then the sides alone count)?</summary>
    internal static bool Solid(ulong walls, int x, int y, int z, int fine)
    {
        if (fine == 4)
            return (walls >> (x + 4 * (y + 4 * z)) & 1) != 0;
        return fine == 2 && (walls >> (2 * x + 4 * (2 * y + 4 * 2 * z)) & 0x330033ul) != 0;
    }

    private const int Farthest = 15;            // cells, in a cell's low four bits

    /// <summary>Two passes over the volume are exact when diagonal steps count 1.</summary>
    private static void Distances(byte[] data, Vector3I size)
    {
        for (int i = 0; i < data.Length; i++) data[i] |= Farthest;
        for (int pass = 0; pass < 2; pass++)
        {
            int sign = pass == 0 ? -1 : 1;
            for (int k = 0; k < data.Length; k++)
            {
                int i = pass == 0 ? k : data.Length - 1 - k, x = i % size.X, y = i / size.X % size.Y, z = i / (size.X * size.Y);
                int best = data[i] & Farthest, number = data[i] >> 4;
                for (int o = 0; o < 27; o++)
                {
                    int dx = o % 3 - 1, dy = o / 3 % 3 - 1, dz = o / 9 - 1;
                    int ahead = dz != 0 ? dz : dy != 0 ? dy : dx;
                    if (ahead == 0) continue;
                    int qx = x + dx, qy = y + dy, qz = z + dz;
                    if (qx < 0 || qy < 0 || qz < 0 || qx >= size.X || qy >= size.Y || qz >= size.Z) continue;
                    int q = data[qx + size.X * (qy + size.Y * qz)];
                    if (q >> 4 != number) best = 1;             // half the neighbours have no distance yet, but all a number
                    else if (ahead == sign) best = Math.Min(best, (q & Farthest) + 1);
                }
                data[i] = (byte)(number << 4 | Math.Min(best, Farthest));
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

    /// <summary>The number in a cell counted from the first one here, 0 outside.</summary>
    public byte NumberAt(int x, int y, int z) => x < 0 || y < 0 || z < 0 || x >= Size.X || y >= Size.Y || z >= Size.Z ? (byte)0 : (byte)(Data[x + Size.X * (y + Size.Y * z)] >> 4);

    /// <summary>In a room that is dry all through. Rooms with water of their own: ask with their levels.</summary>
    public bool IsDry(Vector3 p) => At(p) >> 4 == 1;

    public bool IsDry(Vector3 p, in DryLevels levels) => Vector3.Dot(levels.Up, p) > levels.Of(At(p) >> 4);

    /// <summary>Dry, or right beside a dry cell, or a little under a room's water.</summary>
    public bool IsNear(Vector3 p, in DryLevels levels)
    {
        float height = Vector3.Dot(levels.Up, p) + 0.3f;
        for (int o = 0; o < 27; o++)
            if (height > levels.Of(At(p + new Vector3(o % 3 - 1, o / 3 % 3 - 1, o / 9 - 1) * Cell) >> 4)) return true;
        return false;
    }

    /// <summary>
    /// Metres of dry way along o + t d (grid frame, d of length 1), t from t0 to t1. lead: those before the first water.
    /// </summary>
    public float Along(Vector3 o, Vector3 d, float t0, float t1, in DryLevels levels, out float lead)
    {
        float height = Vector3.Dot(levels.Up, o), climb = Vector3.Dot(levels.Up, d);
        if (Math.Abs(climb) < 1e-6f) climb = 1e-6f;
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
            int reach = (s & Farthest) - 1;     // all cells within it have the same number
            float next = b;
            for (int i = 0; i < 3; i++)
                next = Math.Min(next, ((v.GetDim(i) > 0 ? c[i] + reach + 1 : c[i] - reach) - q.GetDim(i)) / v.GetDim(i));
            next = Math.Min(Math.Max(next, a + least), b);
            int number = s >> 4;
            float from = number == 0 ? next : a, to = next;     // the dry part of this stretch
            if (number > 1)
            {
                float border = (levels.Of(number) - height) / climb;        // where the way crosses the room's water
                if (climb > 0) from = MathHelper.Clamp(border, a, next);
                else to = MathHelper.Clamp(border, a, next);
            }
            sum += to - from;
            leading &= from <= a && to > from;
            if (leading) lead = to - t0;
            leading &= to >= next;
            a = next;
        }
        return sum;
    }

    /// <summary>Nothing new in it. Never with water in a room, which is in the volume that is older by a reading.</summary>
    public bool Same(DryVolume other) => other != null && Flood == null && other.Flood == null && other.Size == Size && other.Origin == Origin && other.Cell == Cell
        && (Data == other.Data || SameCells(Data, other.Data));

    private static bool SameCells(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }
}

/// <summary>How high the water stands in the rooms of a <see cref="DryVolume"/> that have some of their own, as of one tick.</summary>
public struct DryLevels
{
    /// <summary>The sea's up in the grid's frame.</summary>
    public Vector3 Up;
    /// <summary>dot(Up, p) of the water in rooms 2 to 5 and 6 to 9, p in metres of the grid's frame. Beyond <see cref="All"/>: full, or empty.</summary>
    public Vector4 Low, High;
    public const float All = 1e8f;

    public float Of(int number)
    {
        switch (number)
        {
            case 0: return All;
            case 1: return -All;
            case 2: return Low.X;
            case 3: return Low.Y;
            case 4: return Low.Z;
            case 5: return Low.W;
            case 6: return High.X;
            case 7: return High.Y;
            case 8: return High.Z;
            default: return High.W;
        }
    }

    public void Set(int number, float level)
    {
        switch (number)
        {
            case 2: Low.X = level; break;
            case 3: Low.Y = level; break;
            case 4: Low.Z = level; break;
            case 5: Low.W = level; break;
            case 6: High.X = level; break;
            case 7: High.Y = level; break;
            case 8: High.Z = level; break;
            case 9: High.W = level; break;
        }
    }
}

/// <summary>The water in one room, to draw its surface.</summary>
public struct FloodSurface
{
    public int Number;
    /// <summary>The middle of the room at its water's height, how far the room reaches from there along the grid's axes, and where the water comes in: grid frame (m).</summary>
    public Vector3 Middle, Reach, Inlet;
    /// <summary>Its holes in walls, how high its water stands and the sea at its holes, along the up of its reading (m).</summary>
    public FloodMouth[] Mouths;
    public float Level, Sea;
    /// <summary>0 to 1.</summary>
    public float Churn;
}

/// <summary>One grid with dry rooms or a dry hold, as of one tick.</summary>
public struct DryGrid
{
    public long GridId;
    /// <summary>The renderer's root object of the grid.</summary>
    public uint RenderId;
    public MatrixD World;
    public DryVolume Volume;
    public DryLevels Levels;
    /// <summary>The rooms with a water surface of their own, null: none.</summary>
    public FloodSurface[] Surfaces;
    /// <summary>The number of the one that <see cref="BurstState"/> is about, 0: none.</summary>
    public int Bursting;

    /// <summary>Dry metres between two points of the world.</summary>
    public float Between(ref MatrixD world, Vector3D from, Vector3D to)
    {
        Vector3D d = to - from;
        double length = d.Normalize();
        if (length < 1e-3)
            return 0;
        MatrixD turn = MatrixD.Transpose(world);
        return Volume.Along((Vector3)Vector3D.TransformNormal(from - world.Translation, turn), (Vector3)Vector3D.TransformNormal(d, turn), 0, (float)length, Levels, out _);
    }
}
