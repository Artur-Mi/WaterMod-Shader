using System;
using System.Collections.Generic;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>The cells of a grid while it is being read, and what stands between them.</summary>
public readonly struct DryLattice
{
    public readonly DryShape Shape;
    public readonly Vector3I Size;
    public readonly int Fine;               // cells per block edge
    public readonly float Cell;
    public readonly Vector3 Origin;         // the low corner of the first cell, grid frame (m)

    public DryLattice(DryShape shape, int fine)
    {
        Shape = shape;
        Fine = fine;
        Size = shape.Size * fine;
        Cell = shape.Block / fine;
        Origin = (new Vector3(shape.Min) - 0.5f) * shape.Block;
    }

    /// <summary>From this cell to the next along an axis: no closed side between them, nor the end of the lattice.</summary>
    public bool Passes(int x, int y, int z, int axis, int sign)
    {
        int at = axis == 0 ? x : axis == 1 ? y : z;
        if (sign > 0 ? at == Size[axis] - 1 : at == 0) return false;
        if (sign > 0 ? at % Fine != Fine - 1 : at % Fine != 0) return true;
        Vector3I n = Shape.Size;
        int b = x / Fine + n.X * (y / Fine + n.Y * (z / Fine));
        return (Shape.Sides[sign > 0 ? b : b - (axis == 0 ? 1 : axis == 1 ? n.X : n.X * n.Y)] & (1 << axis)) == 0;
    }
}

/// <summary>A way for water out of a room.</summary>
public struct FloodOpening
{
    /// <summary>The number of the room behind it, 0: the sea.</summary>
    public int To;
    public float Area;
    /// <summary>Its middle, grid frame (m), and how high that is along <see cref="Flood.Up"/>.</summary>
    public Vector3 At;
    public float Height;
    /// <summary>It is the open top of a hold, or a hole in a ceiling: water comes over its rim, no more than fits over that.</summary>
    public bool Top;
}

/// <summary>
/// A piece of a hole in a wall, at most <see cref="Flood.MouthWidth"/> wide, as the drawing needs it: here the room's water starts, as high as what is behind it.
/// </summary>
public struct FloodMouth
{
    /// <summary>The number of the room behind it, 0: the sea.</summary>
    public int To;
    /// <summary>Its middle, where the wall ends at the room, into the room (length 1), and from its middle to its side: grid frame (m).</summary>
    public Vector3 At, In, Along;
    /// <summary>Its sill and its top, along <see cref="Flood.Up"/>.</summary>
    public float Low, High;
}

/// <summary>One room with water in it that is not the sea's: it fills through its openings, or drains once it is shut again.</summary>
public sealed class FloodRoom
{
    /// <summary>What <see cref="DryVolume.Data"/> has in its cells, from <see cref="Flood.FirstNumber"/>.</summary>
    public int Number;
    /// <summary>The sea cannot get in any more: by its walls, or as its rail is over the sea again.</summary>
    public bool Shut;
    /// <summary>All its cells, grid frame (m).</summary>
    public Vector3 Low, High;
    public FloodOpening[] Openings;
    /// <summary>Where its water was at the reading before: the number there, and how much of that room's it took.</summary>
    public KeyValuePair<int, float>[] From;

    // m3 below the height bottom + i * step
    public float Bottom, Step;
    public float[] Below;

    /// <summary>Its holes in walls, the largest first.</summary>
    public FloodMouth[] Mouths;
    /// <summary>The middle of its ways out to the sea, or of the room when it has none: the sea's height is asked there (grid frame, m).</summary>
    public Vector3 Door;

    // Of the game thread
    public double Water;
    /// <summary>Where the sea stands at <see cref="Door"/>, waves and all, along <see cref="Flood.Up"/> (m).</summary>
    public float Sea;
    /// <summary>Of its surface, along <see cref="Flood.Up"/> (m).</summary>
    public float Level;
    /// <summary>0 to 1: how much the water coming in stirs it up.</summary>
    public float Churn;
    /// <summary>Where most of it comes in, grid frame (m).</summary>
    public Vector3 Inlet;
    /// <summary>
    /// Up to its ceiling under the sea: it is the sea from now on. Or empty: air again. A room with a surface keeps it, at the sea's height: as the
    /// sea it would have the swell in it, and mirror the sky under a roof. So does a full one near the eye with small holes only: as the sea it would
    /// have the sea's daylight in it, all at once.
    /// </summary>
    public bool Done;
    /// <summary>Up to its ceiling under the sea, so it has no surface.</summary>
    public bool Full;
    /// <summary>Its holes to the sea are too small for the daylight out there.</summary>
    public bool Dim;
    /// <summary>0 to 1: how much of the sky its water has over it, through an open top or holes; 0: under a closed ceiling.</summary>
    public float Sky;
    /// <summary>The simulation is still at it (<see cref="BurstTime"/>): not done before that is.</summary>
    public bool Hold;

    public FloodRoom Copy()
    {
        var r = (FloodRoom)MemberwiseClone();
        r.Hold = false;
        return r;
    }

    public float Total => Below[Below.Length - 1];
    public float Top => Bottom + Step * (Below.Length - 1);

    public float LevelOf(double water)
    {
        if (water <= 0) return Bottom;
        if (water >= Total) return Top;
        int lo = 0, hi = Below.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (Below[mid] <= water) lo = mid; else hi = mid;
        }
        return Bottom + Step * (lo + (float)((water - Below[lo]) / Math.Max(Below[hi] - Below[lo], 1e-6)));
    }

    /// <summary>For the drawing: the levels stand along the up of the reading, the sea's own has turned a little since.</summary>
    public FloodSurface Surface(Vector3 readUp, float cell)
    {
        Vector3 middle = 0.5f * (Low + High);
        return new FloodSurface { Number = Number, Middle = middle + readUp * (Level - Vector3.Dot(readUp, middle)), Reach = 0.5f * (High - Low) + cell, Inlet = Inlet, Churn = Churn,
            Mouths = Mouths, Level = Level, Sea = Sea };
    }

    /// <summary>The surface at this height (m2), never less than a cell's.</summary>
    public float SurfaceAt(float height, float cell)
    {
        int i = MathHelper.Clamp((int)((height - Bottom) / Step), 0, Below.Length - 2);
        return Math.Max((Below[i + 1] - Below[i]) / Step, cell * cell);
    }
}

/// <summary>
/// M8 step 7b: rooms of a grid that fill with water after their hull was broken or a door was opened, instead of being the sea at once
/// (D18). Each has one flat level; through an opening of A m2 with the water h m higher on one side runs 0.6 A sqrt(2 g h).
///
/// <see cref="Find"/> runs where the grid is read (any thread) and compares it with the reading before: cells that were dry
/// and are not any more are filling, and rooms that were wet and are dry now drain. <see cref="Run"/> is the game thread's, every tick.
/// Knows only numbers, so that tools/fluidbox checks it without the game.
/// </summary>
public sealed class Flood
{
    public const int FirstNumber = 2, MostRooms = 8;    // 0 is the sea, 1 a dry room; DryLevel in DryRooms.hlsli, DryLevels
    private const float Gravity = 9.81f, Narrowed = 0.6f;
    private const float DrainSeconds = 30;
    private const float Reached = 0.05f;                // m from the sea: the same height for the eye
    private const float LeastWater = 0.5f;              // m3 of room under the sea; less is the sea at once, as ever

    public Vector3 Up;
    public float Cell;
    public FloodRoom[] Rooms;
    /// <summary>The largest one that is open to the sea, for the simulation, and its number. null: none is fit for that.</summary>
    public BurstRoom Burst;
    public int BurstNumber;

    /// <summary>For a part that broke off the grid: the same rooms, whose water goes its own way from now on.</summary>
    public Flood Copy()
    {
        var f = (Flood)MemberwiseClone();
        f.Rooms = Array.ConvertAll(Rooms, r => r.Copy());
        return f;
    }

    /// <summary>Nothing comes in or goes out any more: another reading of the same grid would say the same.</summary>
    public bool Still
    {
        get
        {
            foreach (var r in Rooms)
                if (r.Done || r.Hold || r.Shut || r.Churn > 0.02f) return false;
            return true;
        }
    }

    /// <summary>The eye is near enough to see into its rooms.</summary>
    public bool Near;

    /// <summary>Some room is done: the grid must be read again.</summary>
    public bool Changed
    {
        get
        {
            foreach (var r in Rooms)
                if (r.Done) return true;
            return false;
        }
    }

    // ---- filling and draining

    /// <param name="sea">where the sea stands now, along <see cref="Up"/> in the grid's frame (m), the same for all rooms</param>
    public void Run(float seconds, float sea)
    {
        foreach (var r in Rooms) r.Sea = sea;
        Run(seconds);
    }

    /// <summary>With the sea at each room as <see cref="FloodRoom.Sea"/> says.</summary>
    public void Run(float seconds)
    {
        // In steps short enough for the water behind a large hole
        int steps = Math.Max(1, (int)Math.Ceiling(seconds / 0.02f));
        float dt = seconds / steps;
        for (int s = 0; s < steps; s++)
        {
            foreach (var r in Rooms)
            {
                if (r.Done) continue;
                float sea = r.Sea;
                double power = 0;
                Vector3 inlet = Vector3.Zero;
                float weight = 0;
                foreach (var o in r.Openings)
                {
                    FloodRoom other = null;
                    float there = sea;
                    if (o.To != 0)
                    {
                        other = Rooms[o.To - FirstNumber];
                        // Each way between two rooms once, but for what the inflow stirs up
                        there = other.Done ? other.Shut ? other.Bottom : other.Sea : other.Level;
                    }
                    float mine = Math.Max(r.Level, o.Height), head = Math.Max(there, o.Height) - mine;
                    if (Math.Abs(head) < 1e-4f) continue;
                    float speed = (float)Math.Sqrt(2 * Gravity * Math.Abs(head));
                    float area = o.Top ? Math.Min(o.Area, 2 / 3f * 4 * (float)Math.Sqrt(o.Area) * Math.Abs(head)) : o.Area;
                    double flow = Narrowed * area * speed * dt;
                    // Never past the balance
                    float least = r.SurfaceAt(r.Level, Cell);
                    if (other != null) least = Math.Min(least, other.SurfaceAt(other.Level, Cell));
                    flow = Math.Min(flow, 0.4 * Math.Abs(head) * least);
                    if (head > 0)
                    {
                        power += flow / dt * speed;
                        inlet += o.At * (float)flow;
                        weight += (float)flow;
                    }
                    if (other != null && !other.Done && o.To < r.Number) continue;
                    if (head > 0)
                    {
                        if (other != null && !other.Done) flow = Math.Min(flow, other.Water);
                        r.Water += flow;
                        if (other != null && !other.Done) other.Water -= flow;
                    }
                    else
                    {
                        flow = Math.Min(flow, r.Water);
                        r.Water -= flow;
                        if (other != null && !other.Done) other.Water += flow;
                    }
                }
                if (r.Shut || r.Level > sea + Reached) r.Water -= r.Total / DrainSeconds * dt;     // so does a wreck that was lifted out
                float stirred = (float)MathHelper.Clamp(power / (2 * r.SurfaceAt(r.Level, Cell)), 0, 1);
                r.Churn += (stirred - r.Churn) * (1 - (float)Math.Exp(-dt / (stirred > r.Churn ? 0.4f : 2.5f)));
                if (weight > 0) r.Inlet = inlet / weight;
            }
            foreach (var r in Rooms)
            {
                if (r.Done) continue;
                float sea = r.Sea;
                r.Water = MathHelper.Clamp(r.Water, 0, r.Total);
                r.Level = r.LevelOf(r.Water);
                bool empty = r.Water <= 1e-3 * r.Total;
                r.Full = !r.Shut && r.Water >= 0.999 * r.Total && sea > r.Top - Reached;
                r.Done = !r.Hold && (r.Shut ? empty : empty ? sea < r.Bottom : r.Full && !(Near && r.Dim));
            }
        }
    }

    /// <summary>The levels as they are now, for a reading that starts: they go on rising while it runs.</summary>
    public double[] Waters()
    {
        var w = new double[Rooms.Length];
        for (int i = 0; i < w.Length; i++) w[i] = Rooms[i].Water;
        return w;
    }

    /// <summary>The reading is done: what came into the old rooms meanwhile, and how stirred up they are.</summary>
    public void Take(Flood old, double[] since)
    {
        if (old == null) return;
        foreach (var r in Rooms)
        {
            foreach (var from in r.From)
            {
                int i = from.Key - FirstNumber;
                if (i < 0 || i >= old.Rooms.Length) continue;
                r.Water = MathHelper.Clamp(r.Water + (old.Rooms[i].Water - since[i]) * from.Value, 0, r.Total);
                r.Hold |= old.Rooms[i].Hold;
                if (old.Rooms[i].Churn < r.Churn) continue;
                r.Churn = old.Rooms[i].Churn;
                r.Inlet = old.Rooms[i].Inlet;
            }
            r.Level = r.LevelOf(r.Water);
        }
    }

    public string Describe()
    {
        var parts = new string[Rooms.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            float holes = 0;
            foreach (var o in Rooms[i].Openings)
                if (o.To == 0) holes += o.Area;
            parts[i] = $"{Rooms[i].Water:F0} of {Rooms[i].Total:F0} m3, " + (Rooms[i].Shut ? "draining" : $"{holes:F1} m2 open to the sea");
        }
        return string.Join("; ", parts);
    }

    /// <summary>What there is to draw, with the sea's up as it is now in the grid's frame.</summary>
    public FloodSurface[] Show(Vector3 up, out DryLevels levels)
    {
        levels = new DryLevels { Up = up };
        int n = 0;
        foreach (var r in Rooms)
        {
            // Done, until the next reading: the sea's, or dry
            if (r.Done || r.Full) levels.Set(r.Number, r.Shut ? -DryLevels.All : DryLevels.All);
            else n++;
        }
        var list = n == 0 ? null : new FloodSurface[n];
        n = 0;
        foreach (var r in Rooms)
            if (!r.Done && !r.Full)
            {
                list[n] = r.Surface(Up, Cell);
                levels.Set(r.Number, Vector3.Dot(up, list[n++].Middle));
            }
        return list;
    }

    // ---- the holes in walls, for the drawing

    /// <summary>m: the sea's waves are nearly straight over this.</summary>
    public const float MouthWidth = 6;
    private const int MostMouths = 24;

    /// <summary>The cells of holes in one plane, as rectangles: columns side by side that begin and end about as high. Each: first and last across, lowest and highest.</summary>
    private static List<Vector4I> Mouths(List<(int H, int V)> cells, float cell)
    {
        var done = new List<Vector4I>();
        var open = new List<Vector4I>();        // those that reach to the column before
        cells.Sort();
        int near = Math.Max(1, (int)(0.8f / cell)), wide = Math.Max(1, (int)(MouthWidth / cell));
        for (int i = 0, column = int.MinValue; i < cells.Count;)
        {
            int h = cells[i].H, low = cells[i].V, high = low;
            for (i++; i < cells.Count && cells[i].H == h && cells[i].V <= high + 1; i++) high = cells[i].V;
            if (h != column)
            {
                for (int k = open.Count - 1; k >= 0; k--)
                    if (open[k].Y < h - 1) { done.Add(open[k]); open.RemoveAt(k); }
                column = h;
            }
            int on = open.FindIndex(m => m.Y == h - 1 && h - m.X < wide && Math.Abs(m.Z - low) <= near && Math.Abs(m.W - high) <= near);
            if (on < 0) open.Add(new Vector4I(h, h, low, high));
            else open[on] = new Vector4I(open[on].X, h, Math.Min(open[on].Z, low), Math.Max(open[on].W, high));
        }
        done.AddRange(open);
        return done;
    }

    // ---- which rooms

    private const byte Air = 0, Wall = 1, Dry = 3;      // DryVolume.Pour

    // Room to work in, under DryVolume's lock
    private static byte[] held = new byte[0];
    private static int[] label = new int[0];
    private static readonly List<int> queue = new List<int>();

    private sealed class Region
    {
        public bool IsDry;                      // by its walls or its rail
        public byte Was;                        // the number at the reading before
        public int First, Count;                // of its cells, in the queue
        public double Water;
        public double UnderSea;                 // m3
        public bool Active, ToSea;
        public int Number;
        public readonly HashSet<int> Beside = new HashSet<int>();
    }

    /// <summary>
    /// The rooms that hold water of their own, or null: none. numbers: per cell of the lattice 0 the sea or a wall, 1 dry, else a room's.
    /// </summary>
    /// <param name="kind">per cell air, wall or dry, as they are now</param>
    /// <param name="before">the reading before, null: nothing was dry</param>
    /// <param name="waters">of its rooms, m3</param>
    /// <param name="sea">where the sea stands, along up in the grid's frame (m)</param>
    public static Flood Find(in DryLattice g, byte[] kind, DryVolume before, double[] waters, Vector3 up, float sea, out byte[] numbers)
    {
        numbers = null;
        Vector3I m = g.Size;
        int total = m.X * m.Y * m.Z;
        float cell = g.Cell, reach = 0.5f * cell * (Math.Abs(up.X) + Math.Abs(up.Y) + Math.Abs(up.Z));
        float start = Vector3.Dot(up, g.Origin + 0.5f * cell);
        Vector3 rise = up * cell;
        float Under(float height, float level) => MathHelper.Clamp((level - height + reach) / (2 * reach), 0, 1);

        var old = before?.Flood;
        Vector3I shift = Vector3I.Zero;
        if (before != null)
        {
            Vector3 apart = (g.Origin - before.Origin) / cell;
            shift = Vector3I.Round(apart);
            if (Math.Abs(before.Cell - cell) > 1e-4f || (apart - new Vector3(shift)).AbsMax() > 0.01f)
                return null;
        }
        if (held.Length < total)
        {
            held = new byte[total];
            label = new int[total];
        }

        // Is there anything to do? Nearly always not
        long filling = 0, closed = 0;
        for (int z = 0, i = 0; z < m.Z; z++)
        for (int y = 0; y < m.Y; y++)
        for (int x = 0; x < m.X; x++, i++)
        {
            byte was = before?.NumberAt(x + shift.X, y + shift.Y, z + shift.Z) ?? 0;
            // Beside what is left of the grid there is no room any more, only sea
            if (x < g.Fine || y < g.Fine || z < g.Fine || x >= m.X - g.Fine || y >= m.Y - g.Fine || z >= m.Z - g.Fine) was = 0;
            // What is done is the sea, or dry
            if (was >= FirstNumber && old.Rooms[was - FirstNumber].Done) was = (byte)(old.Rooms[was - FirstNumber].Shut ? 1 : 0);
            held[i] = was;
            label[i] = 0;
            if (kind[i] == Wall || start + rise.X * x + rise.Y * y + rise.Z * z > sea) continue;
            if (kind[i] == Air && was != 0) filling++;
            if (kind[i] == Dry && was != 1) closed++;
        }
        long least = (long)(LeastWater / (cell * cell * cell));
        if (filling <= least && closed <= least && old == null)
            return null;

        int[] step = { 1, m.X, m.X * m.Y };
        Vector3I Cell(int i) => new Vector3I(i % m.X, i / m.X % m.Y, i / step[2]);
        float Height(Vector3I c) => start + rise.X * c.X + rise.Y * c.Y + rise.Z * c.Z;

        // The sea: from the border through all that was not dry. A room behind a door that was shut is not reached, whose door way is new, too
        const int seaLabel = -1;
        queue.Clear();
        for (int z = 0, i = 0; z < m.Z; z++)
        for (int y = 0; y < m.Y; y++)
        for (int x = 0; x < m.X; x++, i++)
            if ((x == 0 || y == 0 || z == 0 || x == m.X - 1 || y == m.Y - 1 || z == m.Z - 1) && kind[i] == Air && held[i] == 0)
            {
                label[i] = seaLabel;
                queue.Add(i);
            }
        for (int k = 0; k < queue.Count; k++)
        {
            Vector3I c = Cell(queue[k]);
            for (int a = 0; a < 3; a++)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                if (!g.Passes(c.X, c.Y, c.Z, a, sign)) continue;
                int j = queue[k] + sign * step[a];
                if (label[j] != 0 || kind[j] != Air || held[j] != 0) continue;
                label[j] = seaLabel;
                queue.Add(j);
            }
        }

        // Rooms whose water has come to the same height are one from now on
        var same = new byte[FirstNumber + MostRooms];
        for (byte i = 0; i < same.Length; i++) same[i] = i;
        if (old != null)
            foreach (var r in old.Rooms)
                foreach (var o in r.Openings)
                    if (o.To > r.Number && !r.Done && !old.Rooms[o.To - FirstNumber].Done && r.Shut == old.Rooms[o.To - FirstNumber].Shut
                        && Math.Abs(r.Level - old.Rooms[o.To - FirstNumber].Level) < 0.03f && r.Level > o.Height)
                        for (byte i = 0; i < same.Length; i++)
                            if (same[i] == same[o.To]) same[i] = same[r.Number];

        // The rest in regions: connected cells that are alike and were
        queue.Clear();
        var regions = new List<Region>();
        for (int s = 0; s < total; s++)
        {
            if (label[s] != 0 || kind[s] == Wall || kind[s] == Air && held[s] == 0) continue;
            var region = new Region { IsDry = kind[s] == Dry, Was = same[held[s]], First = queue.Count };
            regions.Add(region);
            label[s] = regions.Count;
            queue.Add(s);
            for (int k = region.First; k < queue.Count; k++)
            {
                int i = queue[k];
                Vector3I c = Cell(i);
                double share = Under(Height(c), sea) * cell * cell * cell;
                region.UnderSea += share;
                if (held[i] >= FirstNumber)
                {
                    var r = old.Rooms[held[i] - FirstNumber];
                    float was = Vector3.Dot(old.Up, g.Origin + (new Vector3(c) + 0.5f) * cell), wide = 0.5f * cell * (Math.Abs(old.Up.X) + Math.Abs(old.Up.Y) + Math.Abs(old.Up.Z));
                    region.Water += MathHelper.Clamp((r.LevelOf(waters[held[i] - FirstNumber]) - was + wide) / (2 * wide), 0, 1) * cell * cell * cell;
                }
                else if (region.IsDry && held[i] == 0) region.Water += share;
                for (int a = 0; a < 3; a++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    if (!g.Passes(c.X, c.Y, c.Z, a, sign)) continue;
                    int j = i + sign * step[a];
                    if (kind[j] == Wall || label[j] == regions.Count) continue;
                    if (label[j] == seaLabel) { region.ToSea = true; continue; }
                    // A cell that was wall and has the sea nowhere around it belongs to whoever comes first
                    bool alike = kind[j] == Dry == region.IsDry && (same[held[j]] == region.Was || kind[j] == Air && held[j] == 0);
                    if (label[j] == 0 && alike)
                    {
                        label[j] = regions.Count;
                        queue.Add(j);
                    }
                    else if (label[j] > 0)
                    {
                        region.Beside.Add(label[j] - 1);
                        regions[label[j] - 1].Beside.Add(regions.Count - 1);
                    }
                }
            }
            region.Count = queue.Count - region.First;
        }

        // Those with water in them or coming, and what lies behind an open door of theirs
        var active = new List<int>();
        void Take(int i)
        {
            if (regions[i].Active) return;
            regions[i].Active = true;
            active.Add(i);
        }
        for (int i = 0; i < regions.Count; i++)
        {
            var r = regions[i];
            if (r.IsDry ? r.Water > LeastWater / 5 : r.UnderSea > LeastWater || r.Water > LeastWater) Take(i);
        }
        for (int k = 0; k < active.Count; k++)
            foreach (int beside in regions[active[k]].Beside)
                if (regions[beside].UnderSea > LeastWater) Take(beside);
        // Not one of them open to the sea, and not dry by its walls: no room by the rules any more, and the sea as ever
        for (int k = 0; k < active.Count; k++)
            foreach (int beside in regions[active[k]].Beside)
                if (regions[beside].ToSea && !regions[active[k]].ToSea && regions[beside].Active) { regions[active[k]].ToSea = true; k = -1; break; }
        active.RemoveAll(i => !regions[i].IsDry && !regions[i].ToSea);
        active.Sort((a, b) => regions[b].Count.CompareTo(regions[a].Count));
        if (active.Count > MostRooms) active.RemoveRange(MostRooms, active.Count - MostRooms);
        if (active.Count == 0)
            return null;
        for (int k = 0; k < active.Count; k++) regions[active[k]].Number = FirstNumber + k;

        numbers = new byte[total];
        for (int i = 0; i < total; i++)
            if (label[i] > 0 && kind[i] != Wall)
            {
                var r = regions[label[i] - 1];
                numbers[i] = (byte)(r.Number != 0 ? r.Number : r.IsDry ? 1 : 0);
            }

        var flood = new Flood { Up = up, Cell = cell, Rooms = new FloodRoom[active.Count] };
        var openings = new Dictionary<(int, int, bool), FloodOpening>();
        // In walls: by what is behind, axis, side and place, the cells of the plane, across and upwards
        var faces = new Dictionary<(int To, int Axis, int Sign, int At), List<(int H, int V)>>();
        Vector3 steep = Vector3.Abs(up);
        (int H, int V) Plane(int axis)
        {
            int h = (axis + 1) % 3, v = (axis + 2) % 3;
            return steep.GetDim(h) > steep.GetDim(v) ? (v, h) : (h, v);
        }
        for (int k = 0; k < active.Count; k++)
        {
            var region = regions[active[k]];
            Vector3I lo = Vector3I.MaxValue, hi = Vector3I.MinValue;
            float bottom = float.MaxValue, top = float.MinValue;
            var took = new Dictionary<int, double>();
            for (int q = region.First; q < region.First + region.Count; q++)
            {
                Vector3I c = Cell(queue[q]);
                lo = Vector3I.Min(lo, c);
                hi = Vector3I.Max(hi, c);
                float h = Height(c);
                bottom = Math.Min(bottom, h - reach);
                top = Math.Max(top, h + reach);
                if (held[queue[q]] >= FirstNumber) took[held[queue[q]]] = took.TryGetValue(held[queue[q]], out double t) ? t + 1 : 1;
            }
            var room = new FloodRoom
            {
                Number = region.Number, Shut = region.IsDry, Water = region.Water, Bottom = bottom,
                Low = g.Origin + new Vector3(lo) * cell, High = g.Origin + new Vector3(hi + 1) * cell,
            };
            // How much is below each height: every cell evenly from its lowest to its highest corner
            int count = MathHelper.Clamp((int)((top - bottom) / Math.Max(cell * 0.25f, 0.05f)) + 1, 2, 400);
            room.Step = (top - bottom) / count;
            var inside = new double[count + 2];
            openings.Clear();
            faces.Clear();
            Vector3 door = Vector3.Zero;
            float doors = 0;
            for (int q = region.First; q < region.First + region.Count; q++)
            {
                int i = queue[q];
                Vector3I c = Cell(i);
                float h = Height(c);
                // As the slope of what is below: it goes up where the cell begins and down where it ends
                float from = (h - reach - bottom) / room.Step, to = (h + reach - bottom) / room.Step;
                for (int b = Math.Max((int)from, 0); b < count && b < to; b++)
                    inside[b] += (Math.Min(b + 1, to) - Math.Max(b, from)) / (to - from);
                for (int a = 0; a < 3; a++)
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    if (!g.Passes(c.X, c.Y, c.Z, a, sign)) continue;
                    int j = i + sign * step[a];
                    if (kind[j] == Wall || label[j] == label[i]) continue;
                    int behind = label[j] == seaLabel ? 0 : label[j] > 0 ? regions[label[j] - 1].Number : -1;
                    if (behind < 0 || behind == 0 && label[j] != seaLabel && regions[label[j] - 1].IsDry) continue;
                    Vector3 at = g.Origin + (new Vector3(c) + 0.5f) * cell;
                    at.SetDim(a, at.GetDim(a) + 0.5f * sign * cell);
                    float high = Vector3.Dot(up, at);
                    bool upward = sign * up.GetDim(a) > 0.7f;
                    var key = (behind, (int)Math.Floor(high / 0.25f), upward);      // in layers of a quarter of a metre
                    openings.TryGetValue(key, out var o);
                    float area = cell * cell;
                    o.To = behind;
                    o.Top = upward;
                    o.At = (o.At * o.Area + at * area) / (o.Area + area);
                    o.Height = (o.Height * o.Area + high * area) / (o.Area + area);
                    o.Area += area;
                    openings[key] = o;
                    if (behind == 0)
                    {
                        door += at * area;
                        doors += area;
                    }
                    if (steep.GetDim(a) > 0.7f) continue;       // in a floor or a ceiling
                    var plane = (behind, a, sign, c[a]);
                    if (!faces.TryGetValue(plane, out var cells)) faces[plane] = cells = new List<(int, int)>();
                    var (across, upwards) = Plane(a);
                    cells.Add((c[across], c[upwards]));
                }
            }
            room.Below = new float[count + 1];
            double sum = 0;
            for (int b = 0; b < count; b++)
            {
                sum += inside[b] * cell * cell * cell;
                room.Below[b + 1] = (float)sum;
            }
            room.Openings = new FloodOpening[openings.Count];
            openings.Values.CopyTo(room.Openings, 0);
            float wide = 0, over = 0;
            foreach (var o in room.Openings)
                if (o.To == 0)
                {
                    if (o.Top) over += o.Area;
                    else wide += o.Area;
                }
            room.Dim = wide + over < 0.25f * (float)Math.Pow(sum, 2 / 3.0);
            room.Sky = Math.Min(1.2f * (over + 0.5f * wide) / Math.Max((float)sum / (top - bottom), cell * cell), 1);
            room.Door = doors > 0 ? door / doors : 0.5f * (room.Low + room.High);
            room.Sea = sea;
            var mouths = new List<FloodMouth>();
            foreach (var f in faces)
            {
                var (across, upwards) = Plane(f.Key.Axis);
                foreach (var m4 in Mouths(f.Value, cell))
                {
                    var mouth = new FloodMouth { To = f.Key.To };
                    Vector3 at = g.Origin, side = Vector3.Zero, high = Vector3.Zero;
                    // The room's cells begin one into the wall. Up to its end the water stands on the hole's sill, and falls from there
                    at.SetDim(f.Key.Axis, at.GetDim(f.Key.Axis) + (f.Key.At + (f.Key.Sign > 0 ? 0 : 1)) * cell);
                    at.SetDim(across, at.GetDim(across) + 0.5f * (m4.X + m4.Y + 1) * cell);
                    at.SetDim(upwards, at.GetDim(upwards) + 0.5f * (m4.Z + m4.W + 1) * cell);
                    side.SetDim(across, 0.5f * (m4.Y - m4.X + 1) * cell);
                    high.SetDim(upwards, 0.5f * (m4.W - m4.Z + 1) * cell);
                    mouth.At = at;
                    mouth.Along = side;
                    mouth.In.SetDim(f.Key.Axis, -f.Key.Sign);
                    float middle = Vector3.Dot(up, at), half = Math.Abs(Vector3.Dot(up, high));
                    mouth.Low = middle - half;
                    mouth.High = middle + half;
                    mouths.Add(mouth);
                }
            }
            mouths.Sort((a, b) => (b.Along.Length() * (b.High - b.Low)).CompareTo(a.Along.Length() * (a.High - a.Low)));
            if (mouths.Count > MostMouths) mouths.RemoveRange(MostMouths, mouths.Count - MostMouths);
            room.Mouths = mouths.ToArray();
            room.From = new KeyValuePair<int, float>[took.Count];
            int n = 0;
            foreach (var t in took)
            {
                double all = 0;
                for (int i = 0; i < total; i++)
                    if (held[i] == t.Key && kind[i] != Wall) all++;
                room.From[n++] = new KeyValuePair<int, float>(t.Key, (float)(t.Value / Math.Max(all, 1)));
            }
            room.Water = MathHelper.Clamp(room.Water, 0, room.Total);
            room.Level = room.LevelOf(room.Water);
            flood.Rooms[k] = room;
        }
        // The largest first
        for (int k = 0; k < active.Count && flood.Burst == null; k++)
        {
            if (flood.Rooms[k].Shut) continue;
            flood.BurstNumber = FirstNumber + k;
            flood.Burst = BurstRoom.Make(g, i => kind[i] == Wall, i => label[i] == seaLabel, numbers, flood, FirstNumber + k, old?.Burst);
        }
        return flood;
    }
}
