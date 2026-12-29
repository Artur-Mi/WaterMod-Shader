using System;
using System.Collections.Generic;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 7b: the largest room of a grid that fills, for the simulation (D22): the water bursts in through the hole, spreads over the floor and
/// foams, where the level of <see cref="Flood"/> only rises. Holds the grid's walls around that room twice as a volume of distances: with the
/// room shut, from which the sea starts, and as it is now, open to the sea.
///
/// Made where the grid is read (any thread), and the same object as long as the walls stay the same. Never changed after that. Knows only
/// numbers, so that tools/fluidbox checks it without the game.
/// </summary>
public sealed class BurstRoom
{
    private const float Wall = 2, Sea = 6.5f;       // m around the room: a wall's part; at a side with a hole all of the wall, and some sea
    private const float LeastHole = 0.5f;           // m2
    private const float Widest = 15;                // m: how far apart the walls of a hole may stand
    private const float LeastBlock = 1;             // m: rooms of small ships are too small for the simulation's cells
    private const float MostCell = 1.3f;            // m: in a very large grid the cells are whole blocks

    /// <summary>The room's cells, and what the box has to hold (grid frame, m).</summary>
    public Vector3 RoomLow, RoomHigh, Low, High;
    /// <summary>One of the eight corners of the room's cells.</summary>
    public Vector3 Corner(int i) => new Vector3((i & 1) == 0 ? RoomLow.X : RoomHigh.X, (i & 2) == 0 ? RoomLow.Y : RoomHigh.Y, (i & 4) == 0 ? RoomLow.Z : RoomHigh.Z);
    /// <summary>The walls with the room solid, and with it open.</summary>
    public HullField Shut, Open;
    private byte[] solid;
    private Vector3I from, size;
    private float cell;
    private int[] sides;                            // m2 of hole by side: low x, high x, low y, ...

    /// <param name="g">the grid's cells</param>
    /// <param name="wall">is this cell one</param>
    /// <param name="sea">does the sea reach it</param>
    /// <param name="numbers">per cell the room's number, as <see cref="Flood.Find"/> gives it</param>
    /// <param name="number">of the room</param>
    /// <param name="before">of the reading before, null: none</param>
    /// <returns>null: too small a hole, or not a room for the simulation</returns>
    public static BurstRoom Make(in DryLattice g, Func<int, bool> wall, Func<int, bool> sea, byte[] numbers, Flood flood, int number, BurstRoom before)
    {
        if (g.Shape.Block < LeastBlock || g.Cell > MostCell) return null;
        int deep = (int)Math.Round(g.Shape.Block / g.Cell), wide = (int)Math.Ceiling(Widest / g.Cell);
        Vector3I m = g.Size, lo = Vector3I.MaxValue, hi = Vector3I.MinValue;
        int[] step = { 1, m.X, m.X * m.Y };
        var holes = new int[6];
        // Out to the sea, and not across a hole to its other side
        bool Leads(Vector3I c, int along, int sign)
        {
            for (int far = 0; far < 2 * deep; far++)
            {
                c[along] += sign;
                if (c[along] < 0 || c[along] >= m[along]) return true;
                if (wall(c.X + step[1] * c.Y + step[2] * c.Z)) return false;
            }
            return true;
        }
        for (int z = 0, i = 0; z < m.Z; z++)
        for (int y = 0; y < m.Y; y++)
        for (int x = 0; x < m.X; x++, i++)
        {
            if (numbers[i] != number) continue;
            var c = new Vector3I(x, y, z);
            lo = Vector3I.Min(lo, c);
            hi = Vector3I.Max(hi, c);
            for (int side = 0; side < 6; side++)
            {
                int a = side / 2, sign = side % 2 * 2 - 1;
                if (g.Passes(x, y, z, a, sign) && sea(i + sign * step[a]) && Leads(c, a, sign)) holes[side]++;
            }
        }
        if (hi.X < lo.X) return null;
        int all = 0;
        foreach (int h in holes) all += h;
        if (all * g.Cell * g.Cell < LeastHole) return null;

        // A hole is as deep as its plate was thick, and the numbers end a little way into it. All of it belongs in the box, and the sea before it
        bool Closed(Vector3I c, int along)
        {
            int walls = 0;
            for (int side = 0; side < 6; side++)
            {
                if (side / 2 == along) continue;
                int sign = side % 2 * 2 - 1;
                Vector3I at = c;
                for (int far = 0; far < wide; far++)
                {
                    at[side / 2] += sign;
                    if (at.X < 0 || at.Y < 0 || at.Z < 0 || at.X >= m.X || at.Y >= m.Y || at.Z >= m.Z) break;
                    if (!wall(at.X + step[1] * at.Y + step[2] * at.Z)) continue;
                    walls++;
                    break;
                }
            }
            return walls >= 3;
        }
        Vector3I first = lo, last = hi;
        for (int z = first.Z; z <= last.Z; z++)
        for (int y = first.Y; y <= last.Y; y++)
        for (int x = first.X; x <= last.X; x++)
        {
            int i = x + step[1] * y + step[2] * z;
            if (numbers[i] != number) continue;
            for (int side = 0; side < 6; side++)
            {
                int a = side / 2, sign = side % 2 * 2 - 1;
                if (!g.Passes(x, y, z, a, sign) || !sea(i + sign * step[a])) continue;
                var c = new Vector3I(x, y, z);
                for (int far = 0; far < deep; far++)
                {
                    c[a] += sign;
                    if (c[a] < 0 || c[a] >= m[a]) break;
                    int j = c.X + step[1] * c.Y + step[2] * c.Z;
                    if (!sea(j) || !Closed(c, a)) break;
                    lo = Vector3I.Min(lo, c);
                    hi = Vector3I.Max(hi, c);
                }
            }
        }

        Vector3I low = lo, high = hi;
        for (int side = 0; side < 6; side++)
        {
            bool open = holes[side] * g.Cell * g.Cell >= LeastHole || before != null && before.sides[side] != 0;
            holes[side] = open ? 1 : 0;
            int more = (int)Math.Ceiling((open ? Sea : Wall) / g.Cell);
            if (side % 2 == 0) low[side / 2] -= more;
            else high[side / 2] += more;
        }
        var room = new BurstRoom
        {
            from = low, size = high - low + 1, cell = g.Cell, sides = holes,
            RoomLow = g.Origin + new Vector3(lo) * g.Cell, RoomHigh = g.Origin + new Vector3(hi + 1) * g.Cell,
            Low = g.Origin + new Vector3(low) * g.Cell, High = g.Origin + new Vector3(high + 1) * g.Cell,
        };
        Vector3I n = room.size;
        // 0 sea, up to where the drawn sea ends a little way into the hole; 1 a flooding room, 2 solid: walls, dry rooms, and what is hollow in a machine
        var kinds = room.solid = new byte[n.X * n.Y * n.Z];
        for (int z = 0, i = 0; z < n.Z; z++)
        for (int y = 0; y < n.Y; y++)
        for (int x = 0; x < n.X; x++, i++)
        {
            Vector3I c = low + new Vector3I(x, y, z);
            if (c.X < 0 || c.Y < 0 || c.Z < 0 || c.X >= m.X || c.Y >= m.Y || c.Z >= m.Z) continue;
            int j = c.X + step[1] * c.Y + step[2] * c.Z;
            // A room next door that goes on beyond the box ends there at a wall: outside the box all is sea
            bool rim = x == 0 || y == 0 || z == 0 || x == n.X - 1 || y == n.Y - 1 || z == n.Z - 1;
            int its = numbers[j];
            kinds[i] = (byte)(wall(j) ? 2 : sea(j) ? 0 : its >= Flood.FirstNumber && !rim && !flood.Rooms[its - Flood.FirstNumber].Shut ? 1 : 2);
        }
        if (before != null && before.Same(room))
            return before;
        // The same box with another hole in it: the water runs on, and what was the room's stays so
        bool on = before != null && before.from == low && before.size == n && before.cell == g.Cell && before.RoomLow == room.RoomLow && before.RoomHigh == room.RoomHigh;
        var shut = new bool[kinds.Length];
        var now = new bool[kinds.Length];
        for (int i = 0; i < kinds.Length; i++)
        {
            shut[i] = kinds[i] != 0;
            now[i] = kinds[i] == 2;
        }
        Vector3 origin = g.Origin + new Vector3(low) * g.Cell;
        room.Shut = on ? before.Shut : new HullField(n, g.Cell, origin, shut);
        room.Open = new HullField(n, g.Cell, origin, now);
        return room;
    }

    private bool Same(BurstRoom other)
    {
        if (other.from != from || other.size != size || other.cell != cell) return false;
        for (int i = 0; i < solid.Length; i++)
            if (solid[i] != other.solid[i]) return false;
        return true;
    }

    /// <summary>
    /// The room is gone: an explosion took so much around it that the sea has it. The same box with the walls that are left, for the water to run in over them.
    /// </summary>
    /// <param name="shape">the grid as it is now</param>
    /// <param name="rooms">its rooms now, null: none. What is still dry stays shut</param>
    public static BurstRoom Wreck(DryShape shape, DryVolume rooms, BurstRoom before)
    {
        int fine = Math.Max(1, (int)Math.Round(shape.Block / before.cell));
        var g = new DryLattice(shape, fine);
        Vector3I n = before.size, m = g.Size, away = Vector3I.Round((before.Low - g.Origin) / g.Cell);
        var room = (BurstRoom)before.MemberwiseClone();
        room.solid = new byte[before.solid.Length];
        var now = new bool[before.solid.Length];
        for (int z = 0, i = 0; z < n.Z; z++)
        for (int y = 0; y < n.Y; y++)
        for (int x = 0; x < n.X; x++, i++)
        {
            Vector3I c = away + new Vector3I(x, y, z);
            if (c.X < 0 || c.Y < 0 || c.Z < 0 || c.X >= m.X || c.Y >= m.Y || c.Z >= m.Z) continue;
            int b = c.X / fine + shape.Size.X * (c.Y / fine + shape.Size.Y * (c.Z / fine));
            bool wall = (shape.Sides[b] & DryShape.ClosedBit) != 0 || shape.Walls[b] != 0 && DryVolume.Solid(shape.Walls[b], c.X % fine, c.Y % fine, c.Z % fine, fine);
            if (!wall && rooms != null)
            {
                Vector3I r = Vector3I.Floor((g.Origin + (new Vector3(c) + 0.5f) * g.Cell - rooms.Origin) / rooms.Cell);
                wall = rooms.NumberAt(r.X, r.Y, r.Z) != 0;
            }
            now[i] = wall;
            room.solid[i] = (byte)(wall ? 2 : 0);
        }
        room.Open = new HullField(n, before.cell, before.Low, now);
        return room;
    }

    /// <summary>The same box around the same room: water that is in it stays.</summary>
    public bool GoesOnFrom(BurstRoom other) => other != null && other.Shut == Shut;
}

/// <summary>
/// The room the simulation floods, as the game thread saw it this tick. Never changed after it is published; holds nothing of the game's.
/// </summary>
public sealed class BurstState
{
    /// <summary>The ship, with the room's open walls as its volume.</summary>
    public HullState Ship;
    public BurstRoom Room;
    /// <summary>What <see cref="DryVolume.Data"/> has in its cells. 0: the room is gone (<see cref="BurstRoom.Wreck"/>), all of it is the sea's.</summary>
    public int Number;
    /// <summary>No station: the water may pull it down.</summary>
    public bool Floats;
    /// <summary>The level of the same room by <see cref="Flood"/>: its middle there (grid frame, m).</summary>
    public Vector3 Level;
    /// <summary>0: the simulation's water is drawn, 1: that level.</summary>
    public float Calm;
}

/// <summary>When a burst starts and when it has become the level (game thread, one at a time). Only arithmetic.</summary>
public struct BurstTime
{
    private const float LeastHead = 0.5f, CalmHead = 0.2f;      // m between the sea and the room's level: enough to burst in; so little that it only rises
    private const float Fresh = 0.12f;                          // of the room: with more in it a burst would start from water that is not there
    private const float MostSpeed = 6, Away = 60, FarAway = 90; // m/s; m from the room
    private const float Longest = 120, Fading = 2.5f;           // s
    private const float Rushing = 4;                            // s: so long the sea runs in over a wreck (measured: tools/fluid.py surface --wreck)

    public bool Running;
    private float calm, time, gone;
    private bool again;
    public float Calm => calm * calm * (3 - 2 * calm);

    public static bool Starts(FloodRoom room, float sea, float speed, float distance) =>
        !room.Shut && !room.Done && room.Water < Fresh * room.Total && sea - room.Level > LeastHead && speed < MostSpeed && distance < Away;

    public void Start() => this = new BurstTime { Running = true };

    /// <param name="on">its walls are still those the simulation knows</param>
    /// <param name="hurry">the simulation is wanted elsewhere: it calms down twice as fast</param>
    public void Next(FloodRoom room, float sea, float speed, float distance, float seconds, bool on = true, bool hurry = false)
    {
        time += seconds;
        bool full = room.Water > 0.97f * room.Total, over = !on || hurry || room.Shut || full || sea - room.Level < CalmHead || time > Longest || speed > 1.5f * MostSpeed || distance > FarAway;
        Fade(over, hurry ? 2 * seconds : seconds);
    }

    /// <summary>Instead of <see cref="Next"/>, once the room is gone.</summary>
    public void Wreck(float speed, float distance, float seconds)
    {
        // A hole that wide lets the level up within a second, and until the grid is read again the water has begun to calm: it had not run in yet
        if (gone == 0) again = calm < 0.5f;
        gone += seconds;
        bool over = !again || gone > Rushing || speed > 1.5f * MostSpeed || distance > FarAway;
        if (!over) calm = Math.Max(calm - 2 * seconds / Fading, 0);
        else Fade(true, seconds);
    }

    private void Fade(bool over, float seconds)
    {
        calm = over || calm > 0 ? calm + seconds / Fading : 0;
        if (calm >= 1) Running = false;
    }
}
