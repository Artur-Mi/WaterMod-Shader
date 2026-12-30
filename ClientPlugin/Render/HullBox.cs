using System;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>The constants of HullField.hlsli.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct HullConstants
{
    public Vector4 FieldX, FieldY, FieldZ, FieldSize, HullAt0, HullSpin, BoxMove, BoxSize, SwellX, SwellZ, SwellFrac;
    public Vector4I SwellCell;
    public Vector4 BoxAxisX, BoxAxisY, BoxAxisZ, PatchParams;
    public Vector4 FoamBoxU, FoamBoxV, FoamAxisU, FoamAxisV, FoamParams;
    public Vector4 RoomLow, RoomHigh, RoomPlane;
}

/// <summary>
/// M8: where the simulation's box lies around a ship, and what the kernels need to know about it. The box goes with the
/// ship but stays level: x along the ship, y up from the calm sea, z to starboard. Its sea is flat; the real one has the
/// swell on it, which the constants describe (D10).
///
/// Only arithmetic, so that tools/fluidbox checks it without the game (command "field"). <see cref="HullFluid"/> uses it
/// on the render side: no allocation.
/// </summary>
public sealed class HullBox
{
    private const float Ahead = 10, Behind = 16, Beside = 12, Above = 4, LeastDepth = 6, MostDepth = 12;    // m
    private const float UsefulLength = 55;      // m: a box this long shows a bow and some wake; shorter ones get bigger cells
    private const int MaxCells = 140000, MaxFineCells = 330000;        // D8; the second for Ultra
    private const double TicksPerSecond = 60;   // of game time: the simulation's steps are counted in game time
    private const float FineCell = 0.375f;      // m, tried before the others for HullWaterDetail.Fine
    private static readonly float[] CellSizes = { FineCell, 0.5f, 0.75f, 1 };

    public HullConstants H;
    public int Nx, Ny, Nz;
    /// <summary>Cell size and the calm sea's height over the floor (m).</summary>
    public float Dx, Rest;
    /// <summary>The bow wave nears this height over the sea (m) and never passes it: a twelfth of the ship's width, one cell or 0.5 m at most.</summary>
    public float Highest;
    public static float HighestFor(float beam, float dx) => MathHelper.Clamp(beam / 12, 0.2f, Math.Max(dx, 0.5f));
    /// <summary>From the hull's middle to the box's, along the ship (m), while the ship does not brake.</summary>
    public float Shift;
    /// <summary>How far the box has run on ahead of there.</summary>
    public RunOn Lead;
    private float furthest;

    /// <summary>The box's low corner in the world and its axes.</summary>
    public Vector3D Corner, X, Y, Z;
    private Vector3D lastCorner, lastX, lastY, lastZ;
    private bool haveLast;

    /// <summary>The whole hull at 0.5 m if it fits, else the bow part of it; bigger cells when that would be too short. fine: smaller ones first.</summary>
    public bool LayOut(float length, float beam, float draft, bool fine = false)
    {
        haveLast = InRoom = Sinks = false;
        H.RoomLow = H.RoomHigh = H.RoomPlane = Vector4.Zero;
        foreach (float dx in CellSizes)
        {
            if (dx < 0.5f && !fine) continue;
            int rest = Cells(MathHelper.Clamp(draft + 3, LeastDepth, MostDepth), dx);
            Dx = dx;
            Highest = HighestFor(beam, dx);
            Rest = rest * dx;
            Ny = rest + Cells(Above, dx);
            Nz = Cells(beam + 2 * Beside, dx);
            float whole = length + Ahead + Behind;
            Nx = Math.Min(Cells(whole, dx), (fine ? MaxFineCells : MaxCells) / (Ny * Nz));
            Shift = length / 2 + Ahead - Nx * dx / 2;
            furthest = Math.Max(Nx * dx - Ahead - MathHelper.Clamp(length / 2, 4, 10), 0);       // some of the ship stays in it
            Lead = default;
            H.BoxSize = new Vector4(Nx, Dx, Nz, Rest);
            if (Nx * dx >= Math.Min(whole, UsefulLength))
                return true;
        }
        return false;
    }

    private const int LightMost = 128;          // cells each way: half of FLEET_PATCH (Fleet.hlsli)
    /// <summary>For the water without the simulation: it lies in one layer of the ships' pictures. Those are cheap, so all of the ship if it goes in; else its bow part.</summary>
    public bool LayOutLight(HullState ship, WaterSnapshot water, in MatrixD world, out float length, out float beam, out float draft)
    {
        LayOut(ship, water, world, false, out length, out beam, out draft);
        foreach (float dx in CellSizes)
        {
            if (dx < 0.5f) continue;
            int rest = Cells(MathHelper.Clamp(draft + 3, LeastDepth, MostDepth), dx);
            Dx = dx;
            Highest = HighestFor(beam, dx);
            Rest = rest * dx;
            Ny = rest + Cells(Above, dx);
            Nz = Cells(beam + 2 * Beside, dx);
            Nx = Cells(length + Ahead + Behind, dx);
            if (Nx <= LightMost && Nz <= LightMost)
                break;
        }
        if (Nz > LightMost)
            return false;
        Nx = Math.Min(Nx, LightMost);
        Shift = length / 2 + Ahead - Nx * Dx / 2;
        furthest = Math.Max(Nx * Dx - Ahead - MathHelper.Clamp(length / 2, 4, 10), 0);
        H.BoxSize = new Vector4(Nx, Dx, Nz, Rest);
        return true;
    }

    // ---- the box around a room that floods (D22)

    private const float Tilt = 0.75f, Bob = 1;          // m: how far the ship may lean and rise before the room's walls leave the box
    private const float RoomHighest = 1.5f;             // m: as Highest, for the sea before its hole; it may sink twice as far where it runs in
    private const float LeastAir = 1.5f, MostAir = 3;   // m of box over the sea
    private const float Deepest = 3;                    // m of sea over a room's ceiling; under more, it is let in as if there were no more
    private const float Lean = 0.6f, MostUnder = 13;    // rad: how far a ship that floats may lean over as the room pulls it down; m of box under the sea at most, for that
    private const float Floor = 0.5f;                   // m of box under the room's lowest corner

    /// <summary>The box lies around a room and not around a ship: its water rises and falls with the sea as one piece.</summary>
    public bool InRoom;
    private float sunk, sunkAtFirst, sunkLast;
    /// <summary>1: its sea is the real one. 0: it has gone down with its room.</summary>
    public float RealSea { get { float u = MathHelper.Clamp(1 - sunk / 0.75f, 0, 1); return u * u * (3 - 2 * u); } }

    /// <summary>
    /// Around a room with some sea before its hole. False: too large a room. floats: the ship may go down with it, so there is box under it to go down into.
    /// </summary>
    public bool LayOut(HullState ship, BurstRoom room, WaterSnapshot water, in MatrixD world, bool fine, bool floats = false)
    {
        haveLast = Sinks = false;
        InRoom = true;
        Lead = default;
        Shift = 0;
        sunk = sunkAtFirst = 0;
        if (!Turn(ship, room, water, world, out Vector3D middle, out double level))
            return false;
        Vector3 half = 0.5f * (room.High - room.Low);
        MatrixD m = world;
        float Reach(Vector3D axis) => (float)(Math.Abs(Vector3D.Dot(m.Right, axis)) * half.X + Math.Abs(Vector3D.Dot(m.Up, axis)) * half.Y + Math.Abs(Vector3D.Dot(m.Backward, axis)) * half.Z);
        float height = (float)(Vector3D.Distance(middle, water.Center) - level), top = height + Reach(Y), bottom = height - Reach(Y);
        sunk = sunkAtFirst = Math.Max(-top - Deepest, 0);
        // Until its ceiling is under too the box's sea has to be the real one. From then on the box goes down with the ship (Place)
        Vector3 its = room.RoomHigh - room.RoomLow;
        Vector3 upright = Vector3.Abs(new Vector3(ship.Up));
        float tall = Vector3.Dot(its, upright), wide = (its * (Vector3.One - upright)).Max();
        float under = floats ? Math.Min(tall * (float)Math.Cos(Lean) + wide * (float)Math.Sin(Lean) + Floor, MostUnder) : 0;
        foreach (float dx in CellSizes)
        {
            if (dx < 0.5f && !fine) continue;
            Dx = dx;
            Highest = RoomHighest;
            int rest = Cells(Math.Max(-bottom - sunk + Bob, 2), dx);
            Rest = rest * dx;
            // The strip where the sea is kept calm and filled up must end before the room's walls: BurstRoom leaves 3 m for it
            float strip = Math.Max(Strip(dx) * dx - 3, 0);
            Nx = Cells(2 * (Reach(X) + Tilt + strip), dx);
            Nz = Cells(2 * (Reach(Z) + Tilt + strip), dx);
            int air = Cells(MathHelper.Clamp(top + sunk + Bob, LeastAir, MostAir), dx), most = dx < 0.5f ? MaxFineCells : MaxCells;
            // As much of it as there are cells for
            rest = Math.Max(rest, Math.Min(Cells(under, dx), most / (Nx * Nz) - air));
            Rest = rest * dx;
            Ny = rest + air;
            H.BoxSize = new Vector4(Nx, Dx, Nz, Rest);
            if ((long)Nx * Ny * Nz <= most)
                return true;
        }
        return false;
    }

    // ---- the box where a ship goes under (D26)

    private const float Around = 9, SinkDepth = 8, SinkAir = 3;     // m of sea around the hull, of box under and over the sea
    private const float FallHighest = 1.3f;                         // m: as Highest, where a ship falls into the sea
    private static float AroundFall(float length) => MathHelper.Clamp(length / 2, Around, 14);      // there the waves run out further
    private const float SinkHighest = 0.8f;                         // m: as Highest, for the sea that closes over a deck
    /// <summary>The box lies still where a ship goes under, and lets it go down through its floor.</summary>
    public bool Sinks;
    /// <summary>That ship falls into the sea: FELL in the shaders.</summary>
    public bool Falls;
    /// <summary>Its water is not simulated (<see cref="LightShip"/>).</summary>
    public bool Light;
    private Vector3D sinkMiddle, sinkAlong;
    private float sinkSeconds, boils, throws, lumps;

    /// <summary>What is kept of the wave as it leaves the box (HullRing.hlsli): so many columns and rows under the height patch.</summary>
    public const int RingColumns = 256, RingRows = 256;
    private const float RingIn = 6, RingFar = 70, RingRate = 20;    // m inside the box's sides; m that it runs on beyond that line; rows a second
    private float ringRound, ringSlow, ringClock;
    /// <summary>How far beyond the box's sides the wave of a ship that fell can be seen (m).</summary>
    public float RingReach => Sinks && Falls ? Math.Min(RingFar, (RingRows - 8) / ringSlow) - RingIn : 0;
    /// <summary>How deep a box that takes water over has particles (m): deeper than the hole in the sea is drawn.</summary>
    public const float TakenDeep = 4;

    /// <summary>Where a box lay at its last step, and how large it is: for the one that takes its water over.</summary>
    public struct Lay
    {
        public Vector3D Corner, X, Z;
        public int Nx, Nz;
        public float Dx, Rest;
        /// <summary>Its middle on the sea, and from there to a corner (m).</summary>
        public Vector3D Middle => Corner + X * (Nx * Dx / 2) + Z * (Nz * Dx / 2) + Vector3D.Cross(Z, X) * Rest;
        public double Reach => Math.Sqrt((double)Nx * Nx + (double)Nz * Nz) * Dx / 2;
    }
    public Lay Last => new Lay { Corner = lastCorner, X = lastX, Z = lastZ, Nx = Nx, Nz = Nz, Dx = Dx, Rest = Rest };

    /// <summary>For the kernels that bring its water: how it lies in this box (HullFluidCS.hlsl, Carried). Sea level comes to sea level, whatever depth the box had gone to.</summary>
    public void TakeOver(in Lay old)
    {
        double c = Vector3D.Dot(old.X, X), s = Vector3D.Dot(old.X, Z), n = Math.Sqrt(c * c + s * s);
        Vector3D moved = old.Corner - Corner;
        H.RoomLow = new Vector4((float)(c / n), (float)(s / n), (float)(Vector3D.Dot(moved, X) / Dx), (float)(Vector3D.Dot(moved, Z) / Dx));
        H.RoomHigh = new Vector4(old.Nx, old.Nz, old.Dx / Dx, (Rest - old.Rest) / Dx);
        H.RoomPlane.Z = -2;
    }
    /// <summary>After that, before the first step.</summary>
    public void TakenOver() => H.RoomLow = H.RoomHigh = Vector4.Zero;

    /// <summary>Whether there are cells enough for a hull of that size (m), with its long side along the sea.</summary>
    public static bool MaySink(Vector3 size)
    {
        float length = size.Max(), beam = size.X + size.Y + size.Z - length - size.Min(), coarsest = CellSizes[CellSizes.Length - 1];
        return (length + 2 * Around) * (beam + 2 * Around) * (SinkDepth + SinkAir) < 0.95f * MaxCells * coarsest * coarsest * coarsest;
    }

    /// <summary>All of the hull as it lies now and as it would lie level, with sea around it. False: too large.</summary>
    /// <param name="old">a box whose water it takes over (<see cref="TakeOver"/>): it covers that one too, if there are cells enough</param>
    /// <param name="falls">it falls into the sea (step 7e): the box comes before it</param>
    public bool LayOutSinking(HullState ship, WaterSnapshot water, in MatrixD world, bool fine, in Lay? old = null, bool falls = false)
    {
        Falls = falls;
        haveLast = InRoom = false;
        Sinks = true;
        sinkSeconds = 0;
        Lead = default;
        Shift = 0;
        sinkMiddle = Vector3D.Transform((ship.Field.Min + ship.Field.Max) / 2, world);
        boils = Plunge.Boils(ship.Field.Max - ship.Field.Min);
        Y = Vector3D.Normalize(sinkMiddle - water.Center);
        // Along the ship; standing on end, along whichever way its deck looks
        X = Vector3D.TransformNormal(new Vector3(ship.Ahead), world);
        X -= Y * Vector3D.Dot(X, Y);
        if (X.LengthSquared() < 0.1)
        {
            X = Vector3D.TransformNormal(new Vector3(ship.Up), world);
            X -= Y * Vector3D.Dot(X, Y);
        }
        X.Normalize();
        sinkAlong = X;
        Z = Vector3D.Cross(X, Y);
        Vector3 half = (ship.Field.Max - ship.Field.Min) / 2;
        MatrixD m = world;
        float Reach(Vector3D axis) => (float)(Math.Abs(Vector3D.Dot(m.Right, axis)) * half.X + Math.Abs(Vector3D.Dot(m.Up, axis)) * half.Y + Math.Abs(Vector3D.Dot(m.Backward, axis)) * half.Z);
        float length = Vector3.Dot(half, Vector3.Abs(new Vector3(ship.Ahead))), beam = half.X + half.Y + half.Z - length - Vector3.Dot(half, Vector3.Abs(new Vector3(ship.Up)));
        float around = falls ? AroundFall(2 * length) : Around;
        float halfLength = length, halfBeam = beam;
        length = 2 * (Math.Max(length, Reach(X)) + Around);
        beam = 2 * (Math.Max(beam, Reach(Z)) + Around);
        // Water is thrown no faster than what lies beside a hull so wide can give way (as Splash.Of for small things)
        throws = falls ? (float)Math.Sqrt(9.81 * 2 * halfBeam) : 0;
        // The drops drawn at once are so many at most (SPRAY_MOST): along a waterline of more than 90 m fewer and larger ones
        lumps = falls ? (float)Math.Pow(Math.Max(4 * (halfLength + halfBeam) / 90, 1), 0.42) : 0;
        // Its wave is about twice as long as it is wide, and runs as fast as such waves do on deep water
        ringSlow = RingRate / MathHelper.Clamp((float)Math.Sqrt(9.81 * 2 * halfBeam / Math.PI), 3, 8);
        ringClock = -1;     // so that row 0 is written, too: another fall may have left something in it
        ringRound = Around - RingIn;
        H.RoomLow = H.RoomHigh = Vector4.Zero;
        Highest = falls ? FallHighest : SinkHighest;
        if (old != null)
        {
            Vector2 low = new Vector2(-length / 2, -beam / 2), high = -low;
            var o = old.Value;
            for (int i = 0; i < 4; i++)
            {
                Vector3D at = o.Corner + o.X * ((i & 1) * o.Nx * o.Dx) + o.Z * ((i >> 1) * o.Nz * o.Dx) - sinkMiddle;
                var p = new Vector2((float)Vector3D.Dot(at, X), (float)Vector3D.Dot(at, Z));
                low = Vector2.Min(low, p);
                high = Vector2.Max(high, p);
            }
            if (FitsSinking(high.X - low.X, high.Y - low.Y, fine))
            {
                sinkMiddle += X * ((low.X + high.X) / 2) + Z * ((low.Y + high.Y) / 2);
                return true;
            }
        }
        ringRound = around - RingIn;
        if (falls && FitsSinking(length + 2 * (around - Around), beam + 2 * (around - Around), fine))
            return true;
        ringRound = Around - RingIn;
        return FitsSinking(length, beam, fine);
    }

    private bool FitsSinking(float length, float beam, bool fine)
    {
        foreach (float dx in CellSizes)
        {
            if (dx < 0.5f && !fine) continue;
            Dx = dx;
            int rest = Cells(SinkDepth, dx);
            Rest = rest * dx;
            Nx = Cells(length, dx);
            Ny = rest + Cells(SinkAir, dx);
            Nz = Cells(beam, dx);
            H.BoxSize = new Vector4(Nx, Dx, Nz, Rest);
            H.RoomPlane = new Vector4(boils, 0, Falls ? -1.25f : -1, Ny * dx);
            if ((long)Nx * Ny * Nz <= (fine ? MaxFineCells : MaxCells))
                return true;
        }
        return false;
    }

    /// <summary>It goes along with a ship that still drifts, as long as some of that is over the sea, but does not turn with it.</summary>
    /// <param name="seconds">of game time since the last time</param>
    public void PlaceSinking(HullState ship, WaterSnapshot water, in MatrixD world, float seconds)
    {
        Y = Vector3D.Normalize(sinkMiddle - water.Center);
        // The speed of its middle. That of the grid's origin, at one end of a long ship, swings round as that end stands up: the box ran 25 m away from under her
        Vector3D at = Vector3D.Transform((ship.Field.Min + ship.Field.Max) / 2, world) - water.Center;
        Vector3D v = (Vector3D)ship.Velocity + Vector3D.Cross(ship.Spin, at + water.Center - world.Translation);
        Vector3 half = (ship.Field.Max - ship.Field.Min) / 2;
        double highest = at.Length() - water.Radius - Vector3D.Dot(Y, water.TideDirection) * water.TideHeight
            + Math.Abs(Vector3D.Dot(world.Right, Y)) * half.X + Math.Abs(Vector3D.Dot(world.Up, Y)) * half.Y + Math.Abs(Vector3D.Dot(world.Backward, Y)) * half.Z;
        sinkSeconds += seconds;
        H.RoomPlane.Y = sinkSeconds;
        sinkMiddle += (v - Y * Vector3D.Dot(v, Y)) * (seconds * MathHelper.Clamp(highest / 2, 0, 1.0));
        Y = Vector3D.Normalize(sinkMiddle - water.Center);
        X = Vector3D.Normalize(sinkAlong - Y * Vector3D.Dot(sinkAlong, Y));
        Z = Vector3D.Cross(X, Y);
        double level = water.Radius + Vector3D.Dot(Y, water.TideDirection) * water.TideHeight;
        Corner = water.Center + Y * (level - Rest) - (X * Nx + Z * Nz) * (0.5 * Dx);
    }

    private bool Turn(HullState ship, BurstRoom room, WaterSnapshot water, in MatrixD world, out Vector3D middle, out double level)
    {
        middle = Vector3D.Transform((Vector3D)(0.5f * (room.Low + room.High)), world);
        Y = Vector3D.Normalize(middle - water.Center);
        level = water.Radius + Vector3D.Dot(Y, water.TideDirection) * water.TideHeight;
        X = Vector3D.TransformNormal((Vector3D)new Vector3(ship.Ahead), world);
        X -= Y * Vector3D.Dot(X, Y);
        if (X.Normalize() < 0.3)
            return false;
        Z = Vector3D.Cross(X, Y);
        return true;
    }

    /// <summary>Puts it there as the ship lies now. False when that stands on end.</summary>
    /// <param name="gone">the room is none any more: what is left goes down through the box's floor, and the box stays with the sea</param>
    public bool Place(HullState ship, BurstRoom room, WaterSnapshot water, in MatrixD world, bool gone = false)
    {
        if (!Turn(ship, room, water, world, out _, out double level))
            return false;
        // The room never leaves it through its floor
        float lowest = float.MaxValue;
        for (int i = 0; i < 8; i++)
            lowest = Math.Min(lowest, (float)(Vector3D.Dot(Vector3D.Transform((Vector3D)room.Corner(i), world) - water.Center, Y) - level));
        if (!gone) sunk = Math.Max(sunkAtFirst, Floor - lowest - Rest);
        // Level with the room's middle: that is where the box has to be, however it leans
        Corner = water.Center + Y * (level - sunk - Rest) - (X * Nx + Z * Nz) * (0.5 * Dx);
        return true;
    }

    /// <summary>
    /// For drawing its water: where the room is in the box, how high the sea stands there now, and the level the water calms down to.
    /// </summary>
    public void SetRoom(BurstState burst, WaterSnapshot water, in MatrixD world, double waveTimer)
    {
        Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            Vector3 p = InBox(Vector3D.Transform((Vector3D)burst.Room.Corner(i), world) - Corner);
            lo = Vector3.Min(lo, p);
            hi = Vector3.Max(hi, p);
        }
        float lift = 0;
        if (water.HasWaveTimer && water.WaveHeight != 0)
        {
            WaveNoiseMirror.Split(Y, water.Radius, waveTimer, water.WaveScale, out var cell, out var frac);
            lift = (float)(WaveNoiseMirror.NoiseGrad(cell, frac).W * water.WaveHeight * water.WaveHeightMultiplier);
        }
        // The box's own metres have no swell in them
        lo.Y -= lift;
        hi.Y -= lift;
        lo = Vector3.Max(lo - Dx, Vector3.Zero);
        hi = Vector3.Min(hi + Dx, new Vector3(Nx, Ny, Nz) * Dx);
        float level = InBox(Vector3D.Transform((Vector3D)burst.Level, world) - Corner).Y - lift;
        H.RoomLow = new Vector4(lo, lift);
        H.RoomHigh = new Vector4(hi, burst.Calm);
        // A box that has gone down with its room holds a sea of its own, so far under the real one: that shows none of it
        H.RoomPlane = new Vector4(level, burst.Number, Math.Max(RealSea, 0.001f), Ny * Dx);
    }

    /// <summary>How wide the strip along the open sides is where the water is calmed and filled up (cells).</summary>
    public static int Strip(float dx) => Math.Max(4, (int)Math.Round(3 / dx));

    private static int Cells(float metres, float dx) => (int)Math.Ceiling(metres / dx - 1e-3f);

    /// <summary>For a ship at world (its grid's matrix, as drawn). False when it stands on end.</summary>
    public bool LayOut(HullState ship, WaterSnapshot water, in MatrixD world, bool fine, out float length, out float beam, out float draft)
    {
        Vector3 size = ship.Field.Max - ship.Field.Min;
        length = Vector3.Dot(size, Vector3.Abs(new Vector3(ship.Ahead)));
        float height = Vector3.Dot(size, Vector3.Abs(new Vector3(ship.Up)));
        beam = size.X + size.Y + size.Z - length - height;
        Vector3D middle = Vector3D.Transform((ship.Field.Min + ship.Field.Max) / 2, world) - water.Center;
        double r = middle.Normalize();
        draft = (float)(water.Radius + Vector3D.Dot(middle, water.TideDirection) * water.TideHeight - r + height / 2);
        return LayOut(length, beam, draft, fine);
    }

    /// <summary>Puts the box around the ship as it lies now. False when the ship stands on end.</summary>
    public bool Place(HullState ship, WaterSnapshot water, in MatrixD world)
    {
        Vector3D middle = Vector3D.Transform((ship.Field.Min + ship.Field.Max) / 2, world);
        Vector3D up = Vector3D.Normalize(middle - water.Center), ahead = Vector3D.TransformNormal(new Vector3(ship.Ahead), world);
        ahead -= up * Vector3D.Dot(ahead, up);
        if (ahead.Normalize() < 0.3)
            return false;
        Y = Vector3D.Normalize(middle + ahead * (Shift + Lead.Metres) - water.Center);
        X = Vector3D.Normalize(ahead - Y * Vector3D.Dot(ahead, Y));
        Z = Vector3D.Cross(X, Y);
        double level = water.Radius + Vector3D.Dot(Y, water.TideDirection) * water.TideHeight;
        Corner = water.Center + Y * (level - Rest) - (X * Nx + Z * Nz) * (0.5 * Dx);
        return true;
    }

    /// <summary>
    /// The constants for a step with the box where <see cref="Place"/> put it, and its move since the last step.
    /// waveTimer: the swell's phase now (<see cref="WaterSnapshot.WaveTimerAt"/>). seconds: the step's.
    /// </summary>
    public void Step(HullState ship, WaterSnapshot water, in MatrixD world, double waveTimer, float seconds = 1 / 30f)
    {
        MatrixD back = MatrixD.Transpose(world);
        Vector3D arm = Corner - world.Translation;
        PlaceField(ship.Field, (Vector3)Vector3D.TransformNormal(X, back), (Vector3)Vector3D.TransformNormal(Y, back),
            (Vector3)Vector3D.TransformNormal(Z, back), (Vector3)Vector3D.TransformNormal(arm, back));
        Vector3D v0 = (Vector3D)ship.Velocity + Vector3D.Cross(ship.Spin, arm);
        // Where the box goes down with a room, the room's walls stand still in it and so does the water in there
        if (InRoom && haveLast) v0 += Y * MathHelper.Clamp((sunk - sunkLast) / seconds, -10, 10);
        sunkLast = sunk;
        SetMotion(InBox(v0), InBox(ship.Spin));

        // The swell, as WaterRenderer hands it to the sea's shaders
        bool waves = water.HasWaveTimer && water.WaveHeight != 0;
        double perMetre = water.WaveScale * WaveNoiseMirror.Frequency;
        var cell = Vector3I.Zero;
        var frac = Vector3.Zero;
        if (waves)
            WaveNoiseMirror.Split(Y, water.Radius, waveTimer, water.WaveScale, out cell, out frac);
        // Around a room the swell is the same all over, as it is in the box's middle: the water in a ship is no slope
        double apart = InRoom ? 0 : perMetre;
        frac -= (Vector3)((X * Nx + Z * Nz) * (0.5 * Dx * apart));
        H.SwellX = new Vector4((Vector3)(X * apart), waves ? water.WaveHeight * water.WaveHeightMultiplier : 0);
        H.SwellZ = new Vector4((Vector3)(Z * apart), (float)(water.WaveSpeed * TicksPerSecond * perMetre));
        H.SwellFrac = new Vector4(frac, (float)(0.5 / water.Radius));
        H.SwellCell = new Vector4I(cell.X, cell.Y, cell.Z, FoamSizes);

        if (!haveLast)
        {
            lastCorner = Corner;
            lastX = X;
        }
        // A point at p in the old box is at R p + t in the new one
        double c = Vector3D.Dot(lastX, X), s = Vector3D.Dot(lastX, Z), n = Math.Sqrt(c * c + s * s);
        Vector3D moved = lastCorner - Corner;
        H.BoxMove = new Vector4((float)(c / n), (float)(s / n), (float)(Vector3D.Dot(moved, X) / Dx), (float)(Vector3D.Dot(moved, Z) / Dx));
        lastCorner = Corner;
        lastX = X;
        lastY = Y;
        lastZ = Z;
        haveLast = true;
        if (Sinks)
        {
            H.RoomLow.Z = lumps;        // FELL_LUMPS, FELL_THROWS; 0 where none fell
            H.RoomLow.W = throws;
            H.RoomLow.X = ringClock;    // RING_BEFORE, RING_NOW, RING_SLOW, RING_ROUND, RINGS
            ringClock += seconds * RingRate;
            H.RoomHigh = Falls ? new Vector4(ringClock, ringSlow, ringRound, 1) : Vector4.Zero;
        }
    }

    /// <summary>For the water without the simulation (<see cref="LightLay"/>): how the ship lies in the box where <see cref="Place"/> put it, over the swell as it is there now.</summary>
    public Afloat Float(HullState ship, WaterSnapshot water, in MatrixD world, double waveTimer)
    {
        Vector3 size = ship.Field.Max - ship.Field.Min;
        float length = Vector3.Dot(size, Vector3.Abs(new Vector3(ship.Ahead))), height = Vector3.Dot(size, Vector3.Abs(new Vector3(ship.Up)));
        Vector3D middle = Vector3D.Transform((ship.Field.Min + ship.Field.Max) / 2, world), up = middle - water.Center;
        double r = up.Normalize(), level = water.Radius + Vector3D.Dot(up, water.TideDirection) * water.TideHeight;
        if (water.HasWaveTimer && water.WaveHeight != 0)
        {
            WaveNoiseMirror.Split(up, water.Radius, waveTimer, water.WaveScale, out var cell, out var frac);
            level += WaveNoiseMirror.NoiseGrad(cell, frac).W * water.WaveHeight * water.WaveHeightMultiplier;
        }
        Vector3 at = InBox(middle - Corner), v = InBox((Vector3D)ship.Velocity + Vector3D.Cross(ship.Spin, middle - world.Translation));
        float draft = (float)(level - r) + height / 2;
        return new Afloat
        {
            Middle = new Vector2(at.X, at.Z), Velocity = new Vector2(v.X, v.Z), Length = length, Beam = size.X + size.Y + size.Z - length - height,
            Draft = draft, Shows = draft <= 0 ? 0 : MathHelper.Clamp(1 - (draft - height) / 1.5f, 0, 1),
        };
    }

    /// <summary>Once a frame, before <see cref="Place"/>; seconds of game time since the last.</summary>
    public void Run(HullState ship, float seconds) => Lead.Next((float)Vector3D.Dot(ship.Velocity, X), seconds, furthest);

    /// <summary>
    /// A ship that brakes hard leaves its bow wave and foam running on ahead: at the end of a box that stopped with it they stood as before
    /// a wall. So the box runs on, slowing down as such water does, and waits there for the ship to sail on.
    /// </summary>
    public struct RunOn
    {
        private const float Slowing = 4;        // m/s2, of the water ahead; a ship that brakes no harder keeps its box where it is
        /// <summary>How far ahead of its place it is (m), and how fast it goes from there (m/s, against the ship).</summary>
        public float Metres, Speed;
        private float overWater;
        /// <summary>The box still follows the water, with the ship behind.</summary>
        public bool Running => Speed > 0.5f;
        /// <summary>The box's own speed through the water (m/s).</summary>
        public float OverWater => overWater;

        /// <param name="ship">its speed ahead (m/s)</param>
        public void Next(float ship, float seconds, float furthest)
        {
            overWater = Math.Max(ship, overWater - Slowing * seconds);
            float past = overWater - ship;
            if (past > 0.5f)
                Speed = Math.Min(past, (float)Math.Sqrt(2 * Slowing * Math.Max(furthest - Metres, 0)));     // softly to its end
            else
                // It lies still until the ship has caught up with it: going back, it would wipe the foam away that lies behind it
                Speed = Math.Max(-Math.Min(Math.Max(Math.Abs(ship), 0.5f), 1.5f * Metres), Speed - 5 * seconds);
            Metres = MathHelper.Clamp(Metres + Speed * seconds, 0, furthest);
        }
    }

    /// <summary>
    /// How much time a step of the simulation stands for (D3). The ship may go 0.8 of a cell in it: further, and water flies loose where it
    /// should not. So a slow ship needs fewer steps, and they are what costs. Fewer still run when the game is slow, and the ship goes its
    /// whole way all the same: steps of a fixed 1/30 s then push the water slower than the hull comes at it, and the bow
    /// wave shrinks to a thin band. Averaged over some 20 steps: frames see the ship move by whole ticks.
    /// </summary>
    public struct StepTime
    {
        public const double Shortest = 1.0 / 30, Longest = 1.0 / 20;    // s, of a usual step; looked at offline from 1/30 to 1/20
        private const double ShortestInFall = 1.0 / 60;                 // for a second or two only
        private const double Most = 1.0 / 16, CellsInAStep = 0.8;
        private double since, late, shortest, most;                     // the smaller cells of HullWaterDetail.Fine need shorter steps
        /// <summary>What a step should take at the ship's speed (s): how often they are due. Set by <see cref="SetSpeed"/>.</summary>
        public double Usual;
        /// <summary>Of a step now (s).</summary>
        public double Now;
        public void Reset() { since = 0; late = 1; Now = Usual; }
        /// <summary>speed: of the hull through the water, where it is fastest (m/s); dx: a cell (m). Before anything else.</summary>
        public void SetSpeed(double speed, double dx, bool falls = false)
        {
            shortest = (falls ? ShortestInFall : Shortest) * Math.Min(dx / 0.5, 1);
            Usual = MathHelper.Clamp(CellsInAStep * dx / Math.Max(speed, 0.01), shortest, Longest);
            most = Most;
        }
        /// <summary>In its place for the water without the simulation, whose waves are exact for any step: so many seconds each (<see cref="LightShip"/>).</summary>
        public void SetEvery(double seconds)
        {
            shortest = Shortest;
            Usual = seconds;
            most = 2 * Longest;
        }
        /// <summary>Game time that went by. A long gap is no measure of the pace.</summary>
        public void Add(double seconds) => since = seconds > 0.5 ? Now : since + seconds;
        /// <summary>A step starts.</summary>
        public void Next()
        {
            late += (Math.Min(since, 0.15) / Usual - late) * 0.05;
            Now = MathHelper.Clamp(Usual * late, shortest / 1.2, most);
            since = 0;
        }
    }

    /// <summary>The next step takes no move: the box was out of view, or is new (D12).</summary>
    public void DropMove() => haveLast = false;

    // ---- the foam map (step 6)

    public const int FoamN = 512;               // FOAM_N (HullField.hlsli)
    private const float FineTexel = 0.25f;
    /// <summary>The map's texel (m): larger where a ship goes under that is longer than the map would be (<see cref="PlaceFoam"/>).</summary>
    public float FoamTexel { get; private set; } = FineTexel;
    private float foamTexelLast = FineTexel;
    // For the shaders, in the unused w of SwellCell: that and the last map's (FOAM_TEXEL, FOAM_BEFORE), in quarters of a metre
    private int FoamSizes => (int)(FoamTexel / FineTexel) | (int)(foamTexelLast / FineTexel) << 8;
    private const double FoamAhead = 3;         // m of map before the box: the rest lies behind, for the trail
    private const int FoamFar = 1 << 16;        // of the finest texels (16 km): then the patterns start over, or floats would blur them
    private Vector3D foamCorner, foamU, foamV;
    private int foamAtU, foamAtV;
    private bool haveFoam;

    // Where the box has lain while its foam can still be seen. K_FOAM lays foam down inside the box only, so the rest of the map is empty
    private const int TrailMost = 40;
    private const double TrailFor = 35;                     // s: then less than 1 % of it is left
    private const double TrailAlong = 8, TrailAcross = 3, TrailEdge = 1;    // m that a place is larger than the box: the next one is due when the box leaves it
    private struct Past
    {
        public Vector3D Middle;
        public Vector3 X, Z;        // half its edges
        public double At;           // foamClock
    }
    private readonly Past[] trail = new Past[TrailMost];
    private int trailCount;
    private double foamClock, wholeUntil;       // s; until then there may be foam all over the map

    /// <summary>The next map starts empty, wherever the ship is.</summary>
    public void DropFoam() => haveFoam = false;

    /// <summary>After <see cref="PlaceFoam"/>: remembers where the box lies.</summary>
    private void Leave(double seconds, bool empty)
    {
        foamClock += seconds;
        if (empty)
        {
            trailCount = 0;
            wholeUntil = 0;
        }
        // What a ship throws up as she falls in or goes under comes down beyond the box, too
        if (Sinks || Falls)
            wholeUntil = foamClock + TrailFor;
        double halfMap = 0.5 * FoamN * FoamTexel, halfX = 0.5 * Nx * Dx, halfZ = 0.5 * Nz * Dx;
        Vector3D map = foamCorner + (foamU + foamV) * halfMap, middle = lastCorner + lastX * halfX + lastZ * halfZ + lastY * Rest;
        int kept = 0;
        for (int i = 0; i < trailCount; i++)
        {
            Past p = trail[i];
            double reach = halfMap * 1.4143 + p.X.Length() + p.Z.Length();
            if (foamClock - p.At < TrailFor && Vector3D.DistanceSquared(p.Middle, map) < reach * reach)
                trail[kept++] = p;
        }
        trailCount = kept;
        double ahead = 0;
        if (kept > 0)
        {
            Past last = trail[kept - 1];
            bool inside = true;
            for (int i = 0; i < 4 && inside; i++)
            {
                Vector3D at = middle + lastX * ((i & 1) != 0 ? halfX + TrailEdge : -halfX - TrailEdge) + lastZ * ((i & 2) != 0 ? halfZ + TrailEdge : -halfZ - TrailEdge) - last.Middle;
                inside = Math.Abs(Vector3D.Dot(at, last.X)) <= last.X.LengthSquared() && Math.Abs(Vector3D.Dot(at, last.Z)) <= last.Z.LengthSquared();
            }
            if (inside)
            {
                trail[kept - 1].At = foamClock;
                return;
            }
            ahead = MathHelper.Clamp(Vector3D.Dot(middle - last.Middle, lastX), -1, 1) * (TrailAlong - 1);       // on the way it goes: it holds for longer
        }
        if (trailCount == TrailMost)
        {
            wholeUntil = foamClock + TrailFor;
            Array.Copy(trail, 1, trail, 0, --trailCount);
        }
        trail[trailCount++] = new Past
        {
            Middle = middle + lastX * ahead, X = (Vector3)(lastX * (halfX + TrailEdge + TrailAlong)), Z = (Vector3)(lastZ * (halfZ + TrailEdge + TrailAcross)), At = foamClock,
        };
    }

    /// <summary>The ship had another box until now: its map is this one's from here on. The caller copies the picture.</summary>
    public void TakeFoam(HullBox from)
    {
        haveFoam = from.haveFoam;
        foamCorner = from.foamCorner;
        foamU = from.foamU;
        foamV = from.foamV;
        foamAtU = from.foamAtU;
        foamAtV = from.foamAtV;
        FoamTexel = from.FoamTexel;
        foamTexelLast = from.foamTexelLast;
        H.FoamParams = from.H.FoamParams;
        Array.Copy(from.trail, trail, TrailMost);
        trailCount = from.trailCount;
        foamClock = from.foamClock;
        wholeUntil = from.wholeUntil;
    }

    /// <summary>
    /// The map lies still in the world and follows the ship by whole texels, so that foam stays where it was left. Its axes
    /// turn only as much as "up" does on the way round the planet. For the box as <see cref="Step"/> left it, which is
    /// what the foam particles are placed in. seconds: since the last map.
    /// </summary>
    public void PlaceFoam(float seconds)
    {
        // Over all of a ship that goes under: her stern stood up a hundred metres from her middle, where there was no map and so no foam
        foamTexelLast = FoamTexel;
        FoamTexel = FineTexel;
        while (Sinks && FoamN * FoamTexel < Math.Max(Nx, Nz) * Dx && FoamTexel < 4 * FineTexel) FoamTexel *= 2;
        // The sea shows the waves of a ship with light water only where its map lies (Fleet.hlsli): that is over all of the box, however it is turned
        if (Light && FoamN * FineTexel < Math.Sqrt((double)Nx * Nx + (double)Nz * Nz) * Dx) FoamTexel = 2 * FineTexel;
        H.SwellCell.W = FoamSizes;
        double half = 0.5 * FoamN * FoamTexel, ahead = 0.5 * Nx * Dx;
        Vector3D middle = lastCorner + lastX * (ahead - Math.Max(0, half - ahead - FoamAhead)) + lastZ * (0.5 * Nz * Dx) + lastY * Rest;
        double du = 0, dv = 0;
        if (haveFoam)
        {
            foamU = Vector3D.Normalize(foamU - lastY * Vector3D.Dot(foamU, lastY));
            foamV = Vector3D.Cross(foamU, lastY);
            Vector3D way = middle - (foamU + foamV) * half - foamCorner;
            // In the last map's texels
            du = Math.Floor(Vector3D.Dot(way, foamU) / foamTexelLast);
            dv = Math.Floor(Vector3D.Dot(way, foamV) / foamTexelLast);
            foamCorner += (foamU * du + foamV * dv) * foamTexelLast + lastY * Vector3D.Dot(way, lastY);
            // Else nothing of the old map is on the new one
            double least = -FoamN * (FoamTexel / foamTexelLast);
            haveFoam = du > least && dv > least && du < FoamN && dv < FoamN;
        }
        bool empty = !haveFoam;
        if (empty)
        {
            foamU = lastX;
            foamV = lastZ;
            foamCorner = middle - (foamU + foamV) * half;
            foamAtU = foamAtV = 0;
            du = dv = 2 * FoamN;
            haveFoam = true;
        }
        else
        {
            foamAtU = (foamAtU + (int)du * (int)(foamTexelLast / FineTexel)) % FoamFar;
            foamAtV = (foamAtV + (int)dv * (int)(foamTexelLast / FineTexel)) % FoamFar;
        }
        Vector3D from = lastCorner - foamCorner;
        H.FoamBoxU = new Vector4((Vector3)(new Vector3D(Vector3D.Dot(lastX, foamU), Vector3D.Dot(lastZ, foamU), Vector3D.Dot(from, foamU)) / FoamTexel), (float)du);
        H.FoamBoxV = new Vector4((Vector3)(new Vector3D(Vector3D.Dot(lastX, foamV), Vector3D.Dot(lastZ, foamV), Vector3D.Dot(from, foamV)) / FoamTexel), (float)dv);
        H.FoamParams = new Vector4(1, foamAtU * FineTexel, foamAtV * FineTexel, seconds);
        Leave(seconds, empty);
    }

    /// <summary>Where the hull lies: the box's axes and low corner in the grid's frame.</summary>
    public void PlaceField(HullField f, Vector3 x, Vector3 y, Vector3 z, Vector3 corner)
    {
        float s = 1 / f.Cell;
        Vector3 o = (corner - f.Origin) * s;
        H.FieldX = new Vector4(x.X * s, y.X * s, z.X * s, o.X);
        H.FieldY = new Vector4(x.Y * s, y.Y * s, z.Y * s, o.Y);
        H.FieldZ = new Vector4(x.Z * s, y.Z * s, z.Z * s, o.Z);
        H.FieldSize = new Vector4(f.Size.X, f.Size.Y, f.Size.Z, f.Cell);
        H.HullAt0.W = HullField.Range * f.Cell;
    }

    /// <summary>Box axes: the velocity of the hull at the box's low corner (m/s), its turning (rad/s).</summary>
    public void SetMotion(Vector3 at0, Vector3 spin)
    {
        H.HullAt0 = new Vector4(at0, H.HullAt0.W);
        H.HullSpin = new Vector4(spin, Highest);
    }

    /// <summary>
    /// Whether a point is over or under the box where <see cref="Place"/> last put it, with the sea around it that the wave of a
    /// ship that fell runs over. Its height is left to the caller.
    /// </summary>
    public bool Holds(Vector3D point)
    {
        Vector3D from = point - Corner;
        double x = Vector3D.Dot(from, X), z = Vector3D.Dot(from, Z);
        float more = RingReach;
        return x > -more && z > -more && x < Nx * Dx + more && z < Nz * Dx + more;
    }

    /// <summary>The constants as the sea's shaders get them. room: the water in a room is drawn, too.</summary>
    public HullConstants ForSea(bool room)
    {
        var h = H;
        if (room)
            return h;
        // The box and its foam outlive a burst. Without its water the room would read as air to an eye in it (FindBurst in DryRooms.hlsli)
        h.RoomPlane = Vector4.Zero;
        if (Sinks && Falls)
        {
            h.RoomPlane.Z = H.RoomPlane.Z;
            h.RoomHigh.X = MathHelper.Lerp(H.RoomLow.X, H.RoomHigh.X, H.PatchParams.X);
        }
        return h;
    }

    /// <summary>For the sea's shaders: from metres off the camera to the box's metres.</summary>
    /// <param name="late">how much older than this frame the waves are that it shows (s): a box that runs on was not so far then</param>
    public void SetView(Vector3D camera, float late = 0)
    {
        Vector3D from = camera - (Corner - X * (Lead.Speed * late));
        H.BoxAxisX = new Vector4((Vector3)X, (float)Vector3D.Dot(from, X));
        H.BoxAxisY = new Vector4((Vector3)Y, (float)Vector3D.Dot(from, Y));
        H.BoxAxisZ = new Vector4((Vector3)Z, (float)Vector3D.Dot(from, Z));
        from = camera - foamCorner;
        H.FoamAxisU = new Vector4((Vector3)(foamU / FoamTexel), (float)(Vector3D.Dot(from, foamU) / FoamTexel));
        H.FoamAxisV = new Vector4((Vector3)(foamV / FoamTexel), (float)(Vector3D.Dot(from, foamV) / FoamTexel));
    }

    /// <summary>
    /// Marks the pixels where the sea may show the ship's waves (patch), its foam or the water in its room: the box as <see cref="SetView"/> knows it and where it
    /// has lain (<see cref="Leave"/>), as high and as deep as swell and bow wave reach.
    /// </summary>
    /// <returns>some of it is on the screen</returns>
    public bool Mark(SeaParts parts, bool patch, bool foam, bool room, Vector3D camera, ref Matrix viewProj, Vector2 screen)
    {
        Vector4 rect = SeaParts.None;
        if (room)
        {
            var low = new Vector3(H.RoomLow.X, H.RoomLow.Y, H.RoomLow.Z);
            Vector3 half = 0.5f * (new Vector3(H.RoomHigh.X, H.RoomHigh.Y, H.RoomHigh.Z) - low), at = low + half;
            SeaParts.Cover(ref rect, (Vector3)(Corner + X * at.X + Y * (at.Y + H.RoomLow.W) + Z * at.Z - camera), (Vector3)X * half.X, (Vector3)Y * half.Y, (Vector3)Z * half.Z, ref viewProj, screen);
        }
        Vector3 up = (Vector3)Y * (Math.Abs(H.SwellX.W) + Above + 1);
        if (patch)
        {
            Vector3 x = (Vector3)X * (0.5f * Nx * Dx), z = (Vector3)Z * (0.5f * Nz * Dx), middle = (Vector3)(Corner + Y * Rest - camera) + x + z;
            SeaParts.Cover(ref rect, middle, x + (Vector3)X * RingReach, up, z + (Vector3)Z * RingReach, ref viewProj, screen);
        }
        bool seen = parts.Mark(rect);
        if (!foam)
            return seen;
        Vector4 map = SeaParts.None;
        Vector3 u = (Vector3)foamU * (0.5f * FoamN * FoamTexel), v = (Vector3)foamV * (0.5f * FoamN * FoamTexel);
        SeaParts.Cover(ref map, (Vector3)(foamCorner - camera) + u + v, u, up, v, ref viewProj, screen);
        if (foamClock < wholeUntil)
        {
            return seen | parts.Mark(map);
        }
        for (int i = 0; i < trailCount; i++)
        {
            rect = SeaParts.None;
            SeaParts.Cover(ref rect, (Vector3)(trail[i].Middle - camera), trail[i].X, up, trail[i].Z, ref viewProj, screen);
            // No foam is shown beyond the map
            seen |= parts.Mark(new Vector4(Math.Max(rect.X, map.X), Math.Max(rect.Y, map.Y), Math.Min(rect.Z, map.Z), Math.Min(rect.W, map.W)));
        }
        return seen;
    }

    private Vector3 InBox(Vector3D v) => new Vector3((float)Vector3D.Dot(v, X), (float)Vector3D.Dot(v, Y), (float)Vector3D.Dot(v, Z));
}
