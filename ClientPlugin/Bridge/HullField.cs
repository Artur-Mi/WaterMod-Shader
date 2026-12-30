using System;
using System.Collections.Generic;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 D9: a ship's hull as a volume of distances in the grid's own frame: how far each cell's centre is from the hull's
/// surface, negative inside. The simulation reads it with one filtered texture lookup, whatever the ship's size.
///
/// A distance and not a bit per cell: a sloped bow stays a slope between the cells (each cell knows how much of it is
/// filled), and the simulation needs the direction out of the hull too.
///
/// Knows only numbers, so that tools/fluidbox checks it without the game. <see cref="HullShape"/> feeds it from a grid.
/// Never changed after it is built: any thread may read it.
/// </summary>
public sealed class HullField
{
    /// <summary>Distances are stored up to this many cells.</summary>
    public const float Range = 4;
    private const int Pad = 2;                  // empty cells around the hull
    private const int MaxCells = 1500000;       // 3 MB; bigger ships get cells of twice the size
    private const int MaxLines = 6000;
    private const int Full = 16;                // a filled cell in a coverage table

    /// <summary>One block. Coverage: how full each of its sub x sub x sub cells is, 0 to 16. Null: a box, Lo to Hi (m, grid frame).</summary>
    public struct Block
    {
        public Vector3I Min, Max;
        public byte[] Coverage;
        public Vector3 Lo, Hi;
    }

    public readonly Vector3I Size;
    /// <summary>Cell size (m).</summary>
    public readonly float Cell;
    /// <summary>The low corner of the first cell, grid frame (m).</summary>
    public readonly Vector3 Origin;
    /// <summary>Distance / (Range x Cell), times 32767. x runs fastest, then y.</summary>
    public readonly short[] Distance;
    /// <summary>The solid part's bounds, grid frame (m).</summary>
    public readonly Vector3 Min, Max;
    /// <summary>The hull's outline layer by layer, for the debug view: pairs of points, grid frame (m).</summary>
    public readonly Vector3[] Lines;
    /// <summary>Points spread over the hull as it is seen along the up axis, from its positive end and from the other (m, grid frame): one of the two is the deck.</summary>
    public readonly Vector3[] Upper = new Vector3[0], Lower = new Vector3[0];

    /// <summary>How full the cells of one block are, from the corner points of its convex shape (block units, -1 to 1).</summary>
    public static byte[] CoverageOf(IReadOnlyList<Vector3> corners, int sub)
    {
        var planes = new List<Vector4>();       // xyz: into the shape
        for (int a = 0; a < corners.Count; a++)
        for (int b = a + 1; b < corners.Count; b++)
        for (int c = b + 1; c < corners.Count; c++)
        {
            Vector3 n = Vector3.Cross(corners[b] - corners[a], corners[c] - corners[a]);
            if (n.LengthSquared() < 1e-6f) continue;
            n.Normalize();
            float lo = 0, hi = 0;
            for (int d = 0; d < corners.Count; d++)
            {
                float s = Vector3.Dot(n, corners[d] - corners[a]);
                lo = Math.Min(lo, s);
                hi = Math.Max(hi, s);
            }
            if (lo < -1e-3f && hi > 1e-3f) continue;        // corners on both sides: not a face
            if (hi <= 1e-3f) n = -n;
            var plane = new Vector4(n, -Vector3.Dot(n, corners[a]));
            if (!planes.Exists(p => Vector4.DistanceSquared(p, plane) < 1e-5f)) planes.Add(plane);
        }
        var table = new byte[sub * sub * sub];
        if (planes.Count < 4)
            return table;                       // no volume
        int m = sub * 2;
        for (int i = 0; i < m * m * m; i++)
        {
            int x = i % m, y = i / m % m, z = i / (m * m);
            var q = (new Vector3(x, y, z) + 0.5f) * (2f / m) - 1;
            int inside = 2;
            foreach (var p in planes)
            {
                float s = p.X * q.X + p.Y * q.Y + p.Z * q.Z + p.W;
                // Sample points lie exactly on 45 degree faces: those count half.
                if (s < -1e-3f) { inside = 0; break; }
                if (s < 1e-3f) inside = 1;
            }
            table[x / 2 + sub * (y / 2 + sub * (z / 2))] += (byte)inside;
        }
        return table;
    }

    /// <param name="blockSize">m</param>
    /// <param name="sub">cells per block edge in the coverage tables</param>
    /// <param name="upAxis">0 x, 1 y, 2 z: the grid axis nearest to the sea's up. Layers across it are closed off</param>
    public HullField(List<Block> blocks, float blockSize, int sub, int upAxis)
    {
        if (blocks.Count == 0) throw new ArgumentException("no blocks");
        Vector3I lo = Vector3I.MaxValue, hi = Vector3I.MinValue;
        foreach (var b in blocks)
        {
            lo = Vector3I.Min(lo, b.Min);
            hi = Vector3I.Max(hi, b.Max);
        }
        Vector3I fine = (hi - lo + 1) * sub;
        int f = 1;
        while (true)
        {
            Size = (fine + f - 1) / f + 2 * Pad;
            if ((long)Size.X * Size.Y * Size.Z <= MaxCells) break;
            f *= 2;
        }
        Cell = blockSize / sub * f;
        Origin = new Vector3(lo) * blockSize - blockSize / 2 - Pad * Cell;

        var amount = Fill(blocks, lo, sub, f);
        int full = Full * f * f * f;
        CloseLayers(amount, full, upAxis);
        var d = Distances(amount, full, out Min, out Max);
        Distance = new short[d.Length];
        for (int i = 0; i < d.Length; i++)
            Distance[i] = (short)(MathHelper.Clamp(d[i] / Range, -1f, 1f) * short.MaxValue);
        Lines = Outline(d, upAxis);
        Upper = Side(d, upAxis, true);
        Lower = Side(d, upAxis, false);
    }

    /// <summary>From cells that are solid or not, as they are (<see cref="BurstRoom"/>). x runs fastest, then y; origin: the low corner of the first.</summary>
    public HullField(Vector3I size, float cell, Vector3 origin, bool[] solid)
    {
        Size = size;
        Cell = cell;
        Origin = origin;
        var amount = new int[solid.Length];
        for (int i = 0; i < amount.Length; i++)
            amount[i] = solid[i] ? Full : 0;
        var d = Distances(amount, Full, out Min, out Max);
        Distance = new short[d.Length];
        for (int i = 0; i < d.Length; i++)
            Distance[i] = (short)(MathHelper.Clamp(d[i] / Range, -1f, 1f) * short.MaxValue);
        Lines = new Vector3[0];
    }

    private Vector3[] Side(float[] d, int up, bool upper)
    {
        const int most = 12;                    // points along each of the other two axes
        int[] size = { Size.X, Size.Y, Size.Z }, step = { 1, Size.X, Size.X * Size.Y };
        int a = (up + 1) % 3, b = (up + 2) % 3, na = size[a] - 2 * Pad, nb = size[b] - 2 * Pad, pa = Math.Min(na, most), pb = Math.Min(nb, most);
        var points = new List<Vector3>();
        for (int j = 0; j < pb; j++)
        for (int i = 0; i < pa; i++)
        {
            int ca = Pad + (2 * i + 1) * na / (2 * pa), cb = Pad + (2 * j + 1) * nb / (2 * pb), c = upper ? size[up] - 1 : 0, on = upper ? -1 : 1;
            while (c >= 0 && c < size[up] && d[ca * step[a] + cb * step[b] + c * step[up]] >= 0) c += on;
            if (c < 0 || c >= size[up]) continue;
            var v = Vector3.Zero;
            v.SetDim(a, ca + 0.5f);
            v.SetDim(b, cb + 0.5f);
            v.SetDim(up, upper ? c + 1 : c);
            points.Add(Origin + v * Cell);
        }
        return points.ToArray();
    }

    private int[] Fill(List<Block> blocks, Vector3I lo, int sub, int f)
    {
        var amount = new int[Size.X * Size.Y * Size.Z];
        int full = Full * f * f * f;
        foreach (var b in blocks)
        {
            if (b.Coverage != null)
            {
                Vector3I at = (b.Min - lo) * sub;
                for (int z = 0, i = 0; z < sub; z++)
                for (int y = 0; y < sub; y++)
                for (int x = 0; x < sub; x++, i++)
                    amount[Index((at.X + x) / f + Pad, (at.Y + y) / f + Pad, (at.Z + z) / f + Pad)] += b.Coverage[i];
                continue;
            }
            Vector3 p = Vector3.Max((b.Lo - Origin) / Cell, Vector3.Zero), q = Vector3.Min((b.Hi - Origin) / Cell, new Vector3(Size));
            for (int z = (int)p.Z; z < q.Z; z++)
            for (int y = (int)p.Y; y < q.Y; y++)
            for (int x = (int)p.X; x < q.X; x++)
            {
                float part = Overlap(p.X, q.X, x) * Overlap(p.Y, q.Y, y) * Overlap(p.Z, q.Z, z);
                amount[Index(x, y, z)] += (int)Math.Round(part * full);
            }
        }
        for (int i = 0; i < amount.Length; i++)
            amount[i] = Math.Min(amount[i], full);
        return amount;
    }

    private static float Overlap(float lo, float hi, int cell) => Math.Max(Math.Min(hi, cell + 1) - Math.Max(lo, cell), 0);

    private int Index(int x, int y, int z) => x + Size.X * (y + Size.Y * z);

    /// <summary>What cannot be reached from the sides within its own layer is solid: an open boat stays dry inside.</summary>
    private void CloseLayers(int[] amount, int full, int up)
    {
        int[] size = { Size.X, Size.Y, Size.Z }, step = { 1, Size.X, Size.X * Size.Y };
        int a = (up + 1) % 3, b = (up + 2) % 3, na = size[a], nb = size[b], sa = step[a], sb = step[b];
        var reached = new bool[na * nb];
        var stack = new Stack<int>();
        for (int layer = 0; layer < size[up]; layer++)
        {
            int from = layer * step[up];
            Array.Clear(reached, 0, reached.Length);
            reached[0] = true;                  // the padding: always empty, and all round
            stack.Push(0);
            while (stack.Count > 0)
            {
                int c = stack.Pop(), i = c % na, j = c / na;
                if (i > 0) Visit(c - 1);
                if (i < na - 1) Visit(c + 1);
                if (j > 0) Visit(c - na);
                if (j < nb - 1) Visit(c + na);
            }
            for (int j = 1; j < nb - 1; j++)
            for (int i = 1; i < na - 1; i++)
            {
                int c = i + na * j;
                // Walls count too when no open cell touches them
                if (!reached[c] && !reached[c - 1] && !reached[c + 1] && !reached[c - na] && !reached[c + na] &&
                    !reached[c - na - 1] && !reached[c - na + 1] && !reached[c + na - 1] && !reached[c + na + 1])
                    amount[from + i * sa + j * sb] = full;
                else if (!reached[c] && 2 * amount[from + i * sa + j * sb] < full)
                    amount[from + i * sa + j * sb] = full;
            }

            void Visit(int c)
            {
                if (reached[c] || 2 * amount[from + c % na * sa + c / na * sb] >= full) return;
                reached[c] = true;
                stack.Push(c);
            }
        }
    }

    /// <summary>Distances in cells: exact on flat faces and 45 degree slopes, a few per cent off elsewhere.</summary>
    private float[] Distances(int[] amount, int full, out Vector3 min, out Vector3 max)
    {
        const float far = 1e6f;
        int nx = Size.X, ny = Size.Y, nz = Size.Z;
        var d = new float[amount.Length];
        Vector3I lo = Vector3I.MaxValue, hi = Vector3I.MinValue;
        var offsets = new List<(int X, int Y, int Z, int Step, float Length)>();
        for (int z = -1; z <= 0; z++)
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
            if (z < 0 || y < 0 || y == 0 && x < 0)
                offsets.Add((x, y, z, x + nx * (y + ny * z), (float)Math.Sqrt(x * x + y * y + z * z)));
        var near = offsets.ToArray();       // the 13 neighbours that come first; the other 13 are their mirror image
        for (int i = 0; i < d.Length; i++)
        {
            int c = amount[i], x = i % nx, y = i / nx % ny, z = i / (nx * ny);
            if (2 * c >= full)
            {
                lo = Vector3I.Min(lo, new Vector3I(x, y, z));
                hi = Vector3I.Max(hi, new Vector3I(x, y, z));
            }
            if (c > 0 && c < full) { d[i] = 0.5f - (float)c / full; continue; }
            // A full cell beside an empty one: the surface lies half way
            float v = far;
            foreach (var o in near)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    int ox = x + sign * o.X, oy = y + sign * o.Y, oz = z + sign * o.Z;
                    if (ox >= 0 && ox < nx && oy >= 0 && oy < ny && oz >= 0 && oz < nz && amount[i + sign * o.Step] == full - c)
                        v = Math.Min(v, 0.5f * o.Length);
                }
            d[i] = c == 0 ? v : -v;
        }
        // Outwards from there, twice through the volume. Only from cells of the same side or on the surface: those on the
        // other side may not be finished.
        for (int pass = 0; pass < 2; pass++)
        {
            int sign = pass == 0 ? 1 : -1;
            for (int n = 0; n < d.Length; n++)
            {
                int i = pass == 0 ? n : d.Length - 1 - n;
                int c = amount[i];
                if (c > 0 && c < full) continue;
                int x = i % nx, y = i / nx % ny, z = i / (nx * ny);
                float v = d[i];
                foreach (var o in near)
                {
                    int ox = x + sign * o.X, oy = y + sign * o.Y, oz = z + sign * o.Z;
                    if (ox < 0 || ox >= nx || oy < 0 || oy >= ny || oz < 0 || oz >= nz) continue;
                    int at = i + sign * o.Step;
                    if (amount[at] == full - c) continue;
                    v = c == 0 ? Math.Min(v, d[at] + o.Length) : Math.Max(v, d[at] - o.Length);
                }
                d[i] = v;
            }
        }
        if (hi.X < lo.X) lo = hi = Vector3I.Zero;       // nothing solid
        min = Origin + new Vector3(lo) * Cell;
        max = Origin + new Vector3(hi + 1) * Cell;
        return d;
    }

    /// <summary>Where the distance is 0, in layers through the cells' centres (marching squares).</summary>
    private Vector3[] Outline(float[] d, int up)
    {
        int[] size = { Size.X, Size.Y, Size.Z }, step = { 1, Size.X, Size.X * Size.Y };
        int a = (up + 1) % 3, b = (up + 2) % 3;
        var lines = new List<Vector3>();
        for (int every = 1; ; every *= 2)
        {
            lines.Clear();
            for (int layer = Pad; layer < size[up] - Pad; layer += every)
            for (int j = 0; j < size[b] - 1; j++)
            for (int i = 0; i < size[a] - 1; i++)
            {
                int c = layer * step[up] + i * step[a] + j * step[b];
                float d0 = d[c], d1 = d[c + step[a]], d2 = d[c + step[a] + step[b]], d3 = d[c + step[b]];
                int at = lines.Count;
                Edge(d0, d1, 0, 0, 1, 0);
                Edge(d1, d2, 1, 0, 0, 1);
                Edge(d2, d3, 1, 1, -1, 0);
                Edge(d3, d0, 0, 1, 0, -1);
                if ((lines.Count - at) % 2 != 0) lines.RemoveRange(at, lines.Count - at);

                void Edge(float p, float q, float x, float y, float dx, float dy)
                {
                    if (p < 0 == q < 0) return;
                    float t = p / (p - q);
                    var v = Vector3.Zero;
                    v.SetDim(up, layer + 0.5f);
                    v.SetDim(a, i + 0.5f + x + t * dx);
                    v.SetDim(b, j + 0.5f + y + t * dy);
                    lines.Add(Origin + v * Cell);
                }
            }
            if (lines.Count <= 2 * MaxLines) return lines.ToArray();
        }
    }

    /// <summary>The distance at a point of the grid frame (m), as the GPU reads it.</summary>
    public float At(Vector3 p)
    {
        Vector3 q = (p - Origin) / Cell - 0.5f, last = new Vector3(Size) - 1;
        Vector3 c = Vector3.Clamp(q, Vector3.Zero, last);
        Vector3I i = Vector3I.Min(Vector3I.Floor(c), Size - 2);
        Vector3 t = c - new Vector3(i);
        float sum = 0;
        for (int n = 0; n < 8; n++)
        {
            int x = n & 1, y = (n >> 1) & 1, z = n >> 2;
            sum += (x == 1 ? t.X : 1 - t.X) * (y == 1 ? t.Y : 1 - t.Y) * (z == 1 ? t.Z : 1 - t.Z) * Distance[Index(i.X + x, i.Y + y, i.Z + z)];
        }
        return (sum / short.MaxValue * Range + (q - c).Length()) * Cell;
    }
}

/// <summary>
/// The ship whose water is simulated, as the game thread saw it this tick (M8). Never changed after it is published;
/// holds nothing of the game's: the render side reads it like <see cref="WaterSnapshot"/>.
/// </summary>
public sealed class HullState
{
    public readonly long GridId, PlanetId;
    public readonly HullField Field;
    /// <summary>The renderer's own id of the grid's root object: it knows where the ship is drawn in this very frame.</summary>
    public readonly uint RenderId;
    public readonly MatrixD World;
    /// <summary>World axes: velocity of the grid's origin (m/s), turning (rad/s).</summary>
    public readonly Vector3 Velocity, Spin;
    /// <summary>Unit axes of the grid's frame: the hull's bow and its upper side.</summary>
    public readonly Vector3I Ahead, Up;

    /// <summary>The sea closes over it (<see cref="Plunge"/>): how much of the water around all of it shows, 0 to 1, and which time that is.</summary>
    public readonly float Sinks;
    public readonly int SinkNumber;
    /// <summary>That began as it fell into the sea (<see cref="Fall"/>).</summary>
    public readonly bool Fell;
    /// <summary>It is still in the air: there is no water around it yet.</summary>
    public readonly bool Above;

    public HullState(long gridId, long planetId, HullField field, uint renderId, MatrixD world, Vector3 velocity, Vector3 spin, Vector3I ahead, Vector3I up, float sinks = 0, int sinkNumber = 0,
        bool fell = false, bool above = false)
    {
        Sinks = sinks; SinkNumber = sinkNumber; Fell = fell; Above = above;
        GridId = gridId; PlanetId = planetId; Field = field; RenderId = renderId; World = world;
        Velocity = velocity; Spin = spin; Ahead = ahead; Up = up;
    }

    /// <summary>It goes under where that is, or right beside it: the ship itself, or the other half of one that broke.</summary>
    /// <param name="reach">m around the place</param>
    public bool SinksBy(Vector3D place, double reach) => Sinks > 0 &&
        Vector3D.Distance(Vector3D.Transform((Field.Min + Field.Max) / 2, World), place) < (Field.Max - Field.Min).Length() / 2 + reach;
}
