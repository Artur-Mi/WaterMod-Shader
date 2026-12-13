using System;
using System.Collections.Generic;
using System.Diagnostics;
using ClientPlugin.Render;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Weapons;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>One piece of an object where it crosses the sea surface (M8): what pushes the dynamic waves.</summary>
public struct WaterContact
{
    /// <summary>World position of the piece's centre.</summary>
    public Vector3D Position;
    /// <summary>World velocity of the piece (m/s).</summary>
    public Vector3 Velocity;
    /// <summary>Radius of the piece (m).</summary>
    public float Radius;
    /// <summary>0..1: 1 when the piece's centre is at the surface, 0 when it is 1.5 radii above or below it.</summary>
    public float Submerged;
    /// <summary>Vertical velocity relative to the moving swell surface (m/s, + up): 0 for a hull riding the swell.</summary>
    public float VerticalRel;
    /// <summary>Foam the piece churns up, per second at its centre, before the InteractionFoam setting.</summary>
    public float Foam;
    /// <summary>
    /// M8 fix: the water a piece of a grid's hull displaces near the surface (m^3), pressed into the sea as a pressure
    /// head (DynamicWaves), times the fast-hull boost; 0 for bodies.
    /// </summary>
    public float Displaced;
    /// <summary>M8 fix: a piece of a grid's hull. It pushes by the water it displaces; bodies push as a dipole.</summary>
    public bool Hull;
    /// <summary>
    /// M8 step F0: the velocity a hull piece throws its foam out at (world, m/s, horizontal), its foam centred
    /// FoamOffset m along it from the piece's centre and FoamRadius m wide. FoamRadius 0: the foam at the centre, as wide
    /// as the piece, not thrown (bodies, explosions, pieces with no side to the water).
    /// </summary>
    public Vector3 Throw;
    public float FoamOffset;
    public float FoamRadius;
}

/// <summary>The contacts of one simulation tick, published by reference swap. Never changed after it is published.</summary>
public sealed class ContactFrame
{
    public static readonly ContactFrame Empty = new ContactFrame(0, new WaterContact[0], 0, 0);

    public readonly long PlanetId;
    public readonly WaterContact[] Contacts;
    public readonly int Count;
    /// <summary>Stopwatch.GetTimestamp() when the contacts were gathered.</summary>
    public readonly long Timestamp;

    public ContactFrame(long planetId, WaterContact[] contacts, int count, long timestamp)
    {
        PlanetId = planetId;
        Contacts = contacts;
        Count = count;
        Timestamp = timestamp;
    }
}

/// <summary>
/// M8, game thread: every tick, finds the grids, characters, floating objects, bags, meteors and missiles that cross the
/// surface of the sea nearest the camera, within <see cref="QueryRadius"/> of the camera's foot point, and publishes them
/// as <see cref="WaterContact"/>s for <see cref="DynamicWaves"/> on the render side. A grid is cut into coarse cells
/// (at most <see cref="MaxCellsPerAxis"/> along its longest axis), cached per grid and rebuilt when its block count
/// changes; only cells near the waterline cost anything. Each cell reports the water it displaces (M8 fix: a moving hull
/// presses that water aside, which makes its bow wave and wake). Explosions at the surface become short downward pushes.
/// The surface is the mod's (swell and tide, through WaveNoiseMirror), never the dynamic waves.
/// Fails alone: the first error stops the contacts for the session (the waves then just stay calm).
/// Written during planning and compile-checked against the game's assemblies.
/// </summary>
public static class WaterContacts
{
    public const int MaxContacts = 512;
    private const double QueryRadius = 620;       // m: the coarse cascade's window (512 m) and a margin
    private const int MaxCellsPerAxis = 16;
    private const int MaxCellsPerGrid = 1500;
    private const float CharacterRadius = 1.0f; // M8 fix: was 0.5; the body's footprint and its +-1.5 m crossing band
    private const double ExplosionSeconds = 0.15;
    // M8 fix (hull push), tuned offline with tools/dynwaves (scenes.py: DEPTH_SPREAD, HEAD_DRAFT):
    // a cell's radius grows by twice the depth of the water it displaces (deep water only moves the long waves), and the
    // draft that makes waves is at most HeadDraft x v^2 / 2g, v the grid's speed fading over AgitationSeconds (a slow
    // boxy hull otherwise makes steep short waves no real hull makes; a dropped grid keeps its push while it settles).
    private const double DepthSpread = 2.0;
    private const double HeadDraft = 1.2;
    private const double AgitationSeconds = 4.0;
    // M8 fix (fast hulls): above its own wave speed sqrt(g L), L the grid's longest side, a hull outruns the water it
    // presses down and the waves it makes fade as 1 / v; its push grows by v / sqrt(g L) there so small fast craft keep a
    // wake (tools/dynwaves/fast.py: a 4 m craft 0.15 / -0.33 m from 13 to 100 m/s, a 10 m raft 0.4 / -0.7 m).
    private const double Gravity = 9.81;
    // M8 step F0 (FD15, tools/dynwaves/scenes.py FOAM_MODEL 'flow'): a hull piece with an open side to the water across
    // its motion throws that water out at v tan(a), a the wake's half-angle WakeAngle / Froude (at most Kelvin's 19.47
    // degrees), and foams: SideFoam per unit of side at the bow, falling to SideEnd of it at the stern, plus BowFoam at a
    // bow corner and SternFoam at a stern corner (the user, 2026-12-12: most at the bow). The foam is centred half a
    // cell out, FoamWidth cells wide, and moves (DynWavesCS.hlsl). Keep scenes.py in step when changing these.
    // F0 fix (user, screenshot: a moving frigate's arms far too thick): a third of the offline amounts, and the corner
    // terms only on the front and back quarters (a tapered bow is a staircase of forward faces along its length).
    private const double SideFoam = 0.7, SideEnd = 0.2, BowFoam = 2.0, SternFoam = 0.7;
    private const double WakeAngle = 0.4, ThrowScale = 1.0, FoamWidth = 0.4;
    private const double MaxWakeAngle = 19.47 * Math.PI / 180;
    // M8 step F0 fix: a hull piece's vertical foam counts its own vertical speed against the swell's rise, over
    // HullSplash m/s, not its speed along the swell's slope: a ship running over the swell crossed slopes at v x slope
    // (2.4 m/s at 12 m/s on a 0.2 slope) on every waterline piece and drew a white sheet round the whole hull in game.
    private const double HullSplash = 1.0;

    private static volatile ContactFrame current = ContactFrame.Empty;
    public static ContactFrame Current => current;

    private sealed class GridHull
    {
        public int Blocks;
        public float CellSize;
        public float Length;     // the grid's longest side (m)
        public Vector3[] Cells;  // grid-local centres of the occupied cells (m)
        public byte[] Faces;     // per cell, its open faces: bit i set when no cell is next to it along FaceDirs[i] (M8 step F0)
        public Vector3 BoxMin, BoxMax; // grid-local bounds of the cells (m)
        public int BuiltTick;
        public int SeenTick;
        public double Agitation;   // m/s: the grid's speed, fading over AgitationSeconds (M8 fix)
        public long AgitationStamp;
    }

    private struct Explosion
    {
        public Vector3D Center;
        public double Radius;
        public long Stamp;
    }

    private static readonly List<MyEntity> found = new List<MyEntity>();
    // M8 fix: the nearest entities get the contact budget first; in the query's order a big grid farther away could
    // take all MaxContacts and leave the boat next to the camera with none.
    private static Vector3D sortFrom;
    private static readonly Comparison<MyEntity> NearestFirst = (a, b) =>
        Vector3D.DistanceSquared(a.PositionComp.WorldAABB.Center, sortFrom).CompareTo(Vector3D.DistanceSquared(b.PositionComp.WorldAABB.Center, sortFrom));
    private static readonly Dictionary<long, GridHull> hulls = new Dictionary<long, GridHull>();
    private static readonly List<long> staleHulls = new List<long>();
    private static readonly HashSet<Vector3I> cellSet = new HashSet<Vector3I>();
    private static readonly List<Explosion> explosions = new List<Explosion>();
    private static WaterContact[] buffer = new WaterContact[64];

    // The six grid-local face directions (bit order of GridHull.Faces), and for the grid being added this tick their
    // world directions less their part along the sea's up (M8 step F0).
    private static readonly Vector3I[] FaceDirs =
    {
        new Vector3I(1, 0, 0), new Vector3I(-1, 0, 0), new Vector3I(0, 1, 0),
        new Vector3I(0, -1, 0), new Vector3I(0, 0, 1), new Vector3I(0, 0, -1),
    };
    private static readonly Vector3D[] faceH = new Vector3D[6];
    private static readonly double[] faceHLength = new double[6];
    // The grid being added: whether it moves, its direction of motion, its extent along it (front and back from boxCentre)
    // and tan of its wake's angle.
    private static bool gridMoves;
    private static Vector3D gridDir, boxCentre;
    private static double gridFront, gridBack, gridTanA, gridCell;
    private static int count;
    private static int tick;
    private static long tickStamp;
    private static bool rebuiltThisTick;
    private static bool failed;
    private static bool subscribed;
    private static bool loggedFull;

    // CPU cost, logged every 10 s while GpuTiming is on.
    private static long cpuTicks, lastCpuLog;
    private static int cpuSamples, cpuPieces;

    // The sea of this tick.
    private static WaterSnapshot water;
    private static bool waves;
    private static double amplitude, timer, noisePerMetre, timerRate;

    public static void Init()
    {
        MyExplosions.OnExplosion += OnExplosion;
        subscribed = true;
    }

    public static void Dispose()
    {
        if (subscribed)
            MyExplosions.OnExplosion -= OnExplosion;
        subscribed = false;
        Clear();
    }

    /// <summary>Session start or end: forget everything (grid ids are per session).</summary>
    public static void Clear()
    {
        current = ContactFrame.Empty;
        hulls.Clear();
        explosions.Clear();
        failed = false;
        loggedFull = false;
    }

    // Game thread (MyExplosions.UpdateBeforeSimulation). Only reads the explosion; the Water Mod changes it in its own handler.
    private static void OnExplosion(ref MyExplosionInfo info)
    {
        try
        {
            if (explosions.Count < 16)
                explosions.Add(new Explosion { Center = info.ExplosionSphere.Center, Radius = info.ExplosionSphere.Radius, Stamp = Stopwatch.GetTimestamp() });
        }
        catch
        {
            // never throw into the game's explosion code
        }
    }

    /// <summary>Game thread, every tick, after WaterTakeover. handled: the planets the plugin draws.</summary>
    public static void Update(WaterSnapshot[] handled, bool enabled)
    {
        if (failed)
            return;
        try
        {
            long start = Stopwatch.GetTimestamp();
            UpdateInternal(handled, enabled);
            LogCost(start);
        }
        catch (Exception e)
        {
            failed = true;
            current = ContactFrame.Empty;
            Log.Error(e, "Water contacts failed; the dynamic waves get no objects for this session");
        }
    }

    private static void UpdateInternal(WaterSnapshot[] handled, bool enabled)
    {
        tick++;
        count = 0;
        rebuiltThisTick = false;
        long now = Stopwatch.GetTimestamp();
        tickStamp = now;
        var camera = MyAPIGateway.Session?.Camera;
        water = null;
        if (enabled && handled != null && camera != null)
        {
            Vector3D cam = camera.Position;
            double best = double.MaxValue;
            foreach (var w in handled)
            {
                double h = Math.Abs((cam - w.Center).Length() - w.Radius);
                if (h < best)
                {
                    best = h;
                    water = w;
                }
            }
            if (best > DynamicWaves.MaxCameraHeight)
                water = null;
        }
        if (water == null)
        {
            explosions.Clear();
            current = ContactFrame.Empty;
            return;
        }

        waves = water.HasWaveTimer && water.WaveHeight != 0;
        amplitude = waves ? water.WaveHeight * water.WaveHeightMultiplier : 0.0;
        timer = waves ? water.WaveTimerAt(now) : 0.0;
        noisePerMetre = water.WaveScale * WaveNoiseMirror.Frequency;
        timerRate = water.WaveSpeed * water.TicksPerSecond; // WaveTimer units per second

        Vector3D foot = water.Center + Vector3D.Normalize(camera.Position - water.Center) * water.Radius;
        var sphere = new BoundingSphereD(foot, QueryRadius);
        found.Clear();
        MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, found, MyEntityQueryType.Dynamic);
        found.RemoveAll(e => e == null || e.MarkedForClose || e.Closed || e.PositionComp == null);
        sortFrom = camera.Position;
        found.Sort(NearestFirst);
        foreach (var e in found)
        {
            if (count >= MaxContacts)
                break;
            if (e == null || e.MarkedForClose || e.Closed)
                continue;
            switch (e)
            {
                case MyCubeGrid grid:
                    AddGrid(grid);
                    break;
                case MyCharacter character:
                    if (character.Physics != null)
                        AddBody(character.PositionComp.WorldAABB.Center, CharacterRadius, character.Physics.LinearVelocity);
                    break;
                case MyFloatingObject _:
                case MyInventoryBagEntity _:
                case MyMeteor _:
                case MyMissile _:
                    if (e.Physics != null)
                        AddBody(e.PositionComp.WorldAABB.Center, (float)MathHelper.Clamp(e.PositionComp.WorldVolume.Radius * 0.8, 0.25, 3.0), e.Physics.LinearVelocity);
                    break;
            }
        }
        found.Clear();
        AddExplosions(now);
        if (tick % 300 == 0)
            PruneHulls();
        if (count >= MaxContacts && !loggedFull)
        {
            loggedFull = true;
            Log.Warn($"Water contacts: more than {MaxContacts} pieces touch the sea near the camera; the farthest are left out");
        }

        var list = new WaterContact[count];
        Array.Copy(buffer, list, count);
        current = new ContactFrame(water.PlanetId, list, count, now);
    }

    /// <summary>
    /// The mod's surface at pos: the height of pos above it (m), how fast the surface rises there (m/s), its slope
    /// (tangential gradient, m per m) and the up direction. The swell noise point is (dir R + timer) x WaveScale x 0.01:
    /// the timer moves it along (1, 1, 1), a metre along the surface moves it 0.01 x WaveScale.
    /// </summary>
    private static void SurfaceAt(Vector3D pos, out double heightAbove, out double riseRate, out Vector3D slope, out Vector3D up)
    {
        Vector3D rel = pos - water.Center;
        double r = rel.Length();
        up = r > 0 ? rel / r : Vector3D.Up;
        double tide = Vector3D.Dot(up, water.TideDirection) * water.TideHeight;
        double swell = 0;
        riseRate = 0;
        slope = Vector3D.Zero;
        if (waves)
        {
            WaveNoiseMirror.Split(up, water.Radius, timer, water.WaveScale, out Vector3I cell, out Vector3 offset);
            Vector4 g = WaveNoiseMirror.NoiseGrad(cell, offset);
            swell = g.W * amplitude;
            Vector3D grad = new Vector3D(g.X, g.Y, g.Z) * (amplitude * noisePerMetre);
            riseRate = (grad.X + grad.Y + grad.Z) * timerRate;
            slope = grad - up * Vector3D.Dot(grad, up);
        }
        heightAbove = r - (water.Radius + tide + swell);
    }

    private static void Add(ref WaterContact contact)
    {
        if (count >= MaxContacts)
            return;
        if (count == buffer.Length)
            Array.Resize(ref buffer, Math.Min(buffer.Length * 2, MaxContacts));
        buffer[count++] = contact;
    }

    /// <summary>
    /// A round piece of radius r at its centre: kept when it crosses the surface, with its push and foam. cell: for a
    /// cell of a grid's hull, its size (m), and draftCap the most draft that makes waves (m): the cell then also reports
    /// the water it displaces, from the surface down to the depth where the cells stop counting (continuous there), and
    /// its radius grows with the depth of that water; boost multiplies that water for a fast grid (see Gravity).
    /// faces: a hull cell's open faces (M8 step F0, HullFoam); -1 for bodies.
    /// </summary>
    private static void AddBody(Vector3D centre, float r, Vector3 velocity, double cell = 0, double draftCap = 0, double boost = 1, int faces = -1)
    {
        SurfaceAt(centre, out double y, out double rise, out Vector3D slope, out Vector3D up);
        float s = (float)MathHelper.Clamp(1 - Math.Abs(y) / (1.5 * r), 0.0, 1.0);
        float displaced = 0;
        float radius = r;
        if (cell > 0)
        {
            double deepest = 1.5 * r + 1 - cell / 2;
            double top = Math.Min(y + cell / 2, 0);
            double bottom = Math.Max(y - cell / 2, -deepest);
            if (top > bottom)
            {
                displaced = (float)(cell * cell * Math.Min(top - bottom, draftCap) * boost);
                double depth = -(top + bottom) / 2 * DepthSpread;
                radius = (float)Math.Sqrt(r * r + depth * depth);
            }
        }
        if (s <= 0 && displaced <= 0)
            return;
        Vector3D v = velocity;
        double vUp = Vector3D.Dot(v, up);
        Vector3D vH = v - up * vUp;
        // Relative to the surface it floats on: riding the swell (rising with it, sliding along its slope) pushes nothing.
        double wRel = vUp - (rise + Vector3D.Dot(vH, slope));
        double speedH = vH.Length();
        var contact = new WaterContact
        {
            Position = centre,
            Velocity = velocity,
            Radius = radius,
            Submerged = s,
            VerticalRel = (float)wRel,
            Foam = (float)(0.08 * Math.Max(speedH - 1, 0) + 0.3 * Math.Max(Math.Abs(wRel) - 0.5, 0)),
            Displaced = displaced,
            Hull = cell > 0,
        };
        if (faces >= 0)
            HullFoam(ref contact, faces, vH, speedH, vUp - rise);
        Add(ref contact);
    }

    /// <summary>
    /// M8 step F0 (FD15): a hull piece's foam from its open faces. The speed term counts only the sides across the motion
    /// (most at the bow, then the bow and stern corners); the vertical term every open face by its horizontal part (a
    /// plunging hull squirts water out at its edges), wRise the piece's vertical speed less the swell's rise (no slope
    /// term: see HullSplash). A piece with no open face (inside the hull) makes none.
    /// </summary>
    private static void HullFoam(ref WaterContact contact, int faces, Vector3D vH, double speedH, double wRise)
    {
        double around = 0, ahead = 0;
        for (int i = 0; i < 6; i++)
        {
            if ((faces & (1 << i)) != 0)
                around += faceHLength[i];
        }
        if (gridMoves && speedH > 0.1)
        {
            Vector3D e = vH / speedH;
            double fwd = 0, back = 0, across = 0;
            Vector3D outward = Vector3D.Zero;
            for (int i = 0; i < 6; i++)
            {
                if ((faces & (1 << i)) == 0 || faceHLength[i] < 0.5)
                    continue; // decks and bottoms
                Vector3D n = faceH[i];
                double dot = Vector3D.Dot(n, e);
                Vector3D side = n - e * dot;
                fwd += Math.Max(dot, 0);
                back += Math.Max(-dot, 0);
                across += side.Length();
                outward += side;
            }
            if (across > 1e-3)
            {
                double xi = Vector3D.Dot(contact.Position - boxCentre, gridDir);
                double t = MathHelper.Clamp((gridFront - xi) / Math.Max(gridFront - gridBack, 1e-3), 0, 1); // 0 bow, 1 stern
                ahead = across * SideFoam * (1 - (1 - SideEnd) * t);
                double bowEnd = MathHelper.Clamp((0.3 - t) / 0.15, 0, 1);   // front quarter of the hull
                double sternEnd = MathHelper.Clamp((t - 0.7) / 0.15, 0, 1); // back quarter
                ahead += BowFoam * across * Smooth(fwd) * bowEnd;      // a face turned forward: a bow corner
                ahead += SternFoam * across * Smooth(back) * sternEnd; // a face turned back: a stern corner
                // Thrown out from its open side; a piece open on both sides (a hull one cell wide) foams at its centre.
                double outLength = outward.Length();
                if (outLength > 0.1 * across)
                {
                    contact.Throw = (Vector3)(outward / outLength * (ThrowScale * speedH * gridTanA));
                    contact.FoamOffset = (float)(gridCell / 2);
                    contact.FoamRadius = (float)(FoamWidth * gridCell);
                }
            }
        }
        contact.Foam = (float)(0.08 * Math.Max(speedH - 1, 0) * ahead + 0.3 * Math.Max(Math.Abs(wRise) - HullSplash, 0) * around);
    }

    /// <summary>0 for a face along the motion (below 0.2 of its normal forward or back), 1 from 0.5 up.</summary>
    private static double Smooth(double v)
    {
        double x = MathHelper.Clamp((v - 0.2) / 0.3, 0, 1);
        return x * x * (3 - 2 * x);
    }

    private static void AddGrid(MyCubeGrid grid)
    {
        if (grid.IsStatic || grid.Physics == null || !grid.Physics.Enabled || grid.BlocksCount == 0)
            return;
        BoundingSphereD volume = grid.PositionComp.WorldVolume;
        SurfaceAt(volume.Center, out double yc, out _, out _, out _);
        if (Math.Abs(yc) > volume.Radius + 2)
            return; // wholly above or below the sea

        // A grid seen for the first time gets its cells at once; a changed grid at most once a second, and only one
        // rebuild per tick across all grids (a big grid takes a few ms).
        hulls.TryGetValue(grid.EntityId, out GridHull hull);
        bool changed = hull != null && hull.Blocks != grid.BlocksCount && tick - hull.BuiltTick > 60;
        if (hull == null || (changed && !rebuiltThisTick))
        {
            GridHull old = hull;
            hull = BuildHull(grid);
            if (old != null)
            {
                hull.Agitation = old.Agitation;
                hull.AgitationStamp = old.AgitationStamp;
            }
            hulls[grid.EntityId] = hull;
            rebuiltThisTick = true;
        }
        hull.SeenTick = tick;

        // The grid's speed, fading over AgitationSeconds once it slows down: it caps the draft that makes waves.
        double since = hull.AgitationStamp == 0 ? 0 : (tickStamp - hull.AgitationStamp) / (double)Stopwatch.Frequency;
        hull.Agitation = Math.Max(grid.Physics.LinearVelocity.Length(), hull.Agitation * Math.Exp(-Math.Max(since, 0) / AgitationSeconds));
        hull.AgitationStamp = tickStamp;
        double draftCap = HeadDraft * hull.Agitation * hull.Agitation / (2 * Gravity);

        // Above the hull's own wave speed its push grows with its horizontal speed (see Gravity).
        Vector3D up = Vector3D.Normalize(volume.Center - water.Center);
        Vector3D velocity = grid.Physics.LinearVelocity;
        double speedH = (velocity - up * Vector3D.Dot(velocity, up)).Length();
        double boost = Math.Max(1.0, speedH / Math.Sqrt(Gravity * Math.Max(hull.Length, 1f)));

        MatrixD world = grid.WorldMatrix;
        PrepareHullFoam(hull, ref world, up, velocity, speedH);
        float r = hull.CellSize * 0.75f;
        double surfaceR = (volume.Center - water.Center).Length() - yc; // the surface's distance from the centre at the grid
        double band = 1.5 * r + 2 * Math.Abs(amplitude) + 1;
        Vector3[] cells = hull.Cells;
        for (int i = 0; i < cells.Length; i++)
        {
            if (count >= MaxContacts)
                return;
            Vector3D p = Vector3D.Transform((Vector3D)cells[i], ref world);
            if (Math.Abs((p - water.Center).Length() - surfaceR) > band)
                continue;
            AddBody(p, r, grid.Physics.GetVelocityAtPoint(p), hull.CellSize, draftCap, boost, hull.Faces[i]);
        }
    }

    /// <summary>
    /// M8 step F0: what HullFoam needs of the grid this tick: its faces' horizontal directions, its direction of motion,
    /// its extent along it (the corners of its cells' box) and the wake's angle (Froude number on its longest side).
    /// </summary>
    private static void PrepareHullFoam(GridHull hull, ref MatrixD world, Vector3D up, Vector3D velocity, double speedH)
    {
        for (int i = 0; i < 6; i++)
        {
            Vector3D n = Vector3D.TransformNormal((Vector3D)(Vector3)FaceDirs[i], ref world);
            n -= up * Vector3D.Dot(n, up);
            faceH[i] = n;
            faceHLength[i] = n.Length();
        }
        gridCell = hull.CellSize;
        Vector3D vH = velocity - up * Vector3D.Dot(velocity, up);
        gridMoves = speedH > 0.1;
        if (!gridMoves)
            return;
        gridDir = vH / speedH;
        boxCentre = Vector3D.Transform((Vector3D)((hull.BoxMin + hull.BoxMax) * 0.5f), ref world);
        gridFront = double.MinValue;
        gridBack = double.MaxValue;
        for (int c = 0; c < 8; c++)
        {
            var corner = new Vector3D((c & 1) != 0 ? hull.BoxMax.X : hull.BoxMin.X, (c & 2) != 0 ? hull.BoxMax.Y : hull.BoxMin.Y,
                (c & 4) != 0 ? hull.BoxMax.Z : hull.BoxMin.Z);
            double along = Vector3D.Dot(Vector3D.Transform(corner, ref world) - boxCentre, gridDir);
            gridFront = Math.Max(gridFront, along);
            gridBack = Math.Min(gridBack, along);
        }
        double froude = speedH / Math.Sqrt(Gravity * Math.Max(hull.Length, 1f));
        gridTanA = Math.Tan(Math.Min(WakeAngle / Math.Max(froude, 1e-3), MaxWakeAngle));
    }

    /// <summary>
    /// The grid's blocks in coarse cells of k x k x k block positions, k chosen so its longest side has at most
    /// MaxCellsPerAxis cells (raised until it has at most MaxCellsPerGrid). A block position p is at p x GridSize in grid
    /// space, so a cell starting at position Min + c k has its centre at (Min + c k + (k - 1) / 2) x GridSize.
    /// </summary>
    private static GridHull BuildHull(MyCubeGrid grid)
    {
        Vector3I min = grid.Min;
        Vector3I size = grid.Max - min + Vector3I.One;
        int extent = Math.Max(size.X, Math.Max(size.Y, size.Z));
        int k = Math.Max(1, (extent + MaxCellsPerAxis - 1) / MaxCellsPerAxis);
        for (;;)
        {
            cellSet.Clear();
            foreach (var block in grid.GetBlocks())
            {
                for (int x = block.Min.X; x <= block.Max.X; x++)
                for (int y = block.Min.Y; y <= block.Max.Y; y++)
                for (int z = block.Min.Z; z <= block.Max.Z; z++)
                    cellSet.Add(new Vector3I((x - min.X) / k, (y - min.Y) / k, (z - min.Z) / k));
            }
            if (cellSet.Count <= MaxCellsPerGrid || k >= 64)
                break;
            k++;
        }
        float gs = grid.GridSize;
        var cells = new Vector3[cellSet.Count];
        var faces = new byte[cellSet.Count];
        var boxMin = new Vector3(float.MaxValue);
        var boxMax = new Vector3(float.MinValue);
        float half = gs * k * 0.5f;
        int i = 0;
        foreach (var c in cellSet)
        {
            var centre = new Vector3((min.X + c.X * k + (k - 1) * 0.5f) * gs, (min.Y + c.Y * k + (k - 1) * 0.5f) * gs, (min.Z + c.Z * k + (k - 1) * 0.5f) * gs);
            byte open = 0;
            for (int f = 0; f < 6; f++)
            {
                if (!cellSet.Contains(c + FaceDirs[f]))
                    open |= (byte)(1 << f);
            }
            cells[i] = centre;
            faces[i] = open;
            boxMin = Vector3.Min(boxMin, centre - half);
            boxMax = Vector3.Max(boxMax, centre + half);
            i++;
        }
        cellSet.Clear();
        return new GridHull
        {
            Blocks = grid.BlocksCount, CellSize = gs * k, Length = extent * gs, Cells = cells, Faces = faces, BoxMin = boxMin,
            BoxMax = boxMax, BuiltTick = tick, SeenTick = tick,
        };
    }

    /// <summary>An explosion touching the surface pushes the water down hard for ExplosionSeconds, with a lot of foam.</summary>
    private static void AddExplosions(long now)
    {
        for (int i = explosions.Count - 1; i >= 0; i--)
        {
            Explosion x = explosions[i];
            if ((now - x.Stamp) / (double)Stopwatch.Frequency > ExplosionSeconds)
            {
                explosions.RemoveAt(i);
                continue;
            }
            SurfaceAt(x.Center, out double y, out _, out _, out _);
            double r = MathHelper.Clamp(x.Radius, 1.0, 30.0);
            if (Math.Abs(y) > r)
                continue;
            var contact = new WaterContact
            {
                Position = x.Center,
                Velocity = Vector3.Zero,
                Radius = (float)r,
                Submerged = 1f,
                VerticalRel = -(float)Math.Min(25.0, 6.0 + 2.0 * r),
                Foam = 3f,
            };
            Add(ref contact);
        }
    }

    private static void LogCost(long start)
    {
        if (!Config.Current.GpuTiming)
            return;
        long now = Stopwatch.GetTimestamp();
        cpuTicks += now - start;
        cpuSamples++;
        cpuPieces += current.Count;
        if (lastCpuLog == 0)
            lastCpuLog = now;
        if (now - lastCpuLog < Stopwatch.Frequency * 10)
            return;
        Log.Info($"Water contacts: avg {cpuTicks * 1000.0 / Stopwatch.Frequency / cpuSamples:F3} ms per tick on the game thread, " +
                 $"{(double)cpuPieces / cpuSamples:F0} pieces, {hulls.Count} grids cached, over {cpuSamples} ticks");
        cpuTicks = 0;
        cpuSamples = 0;
        cpuPieces = 0;
        lastCpuLog = now;
    }

    private static void PruneHulls()
    {
        staleHulls.Clear();
        foreach (var pair in hulls)
        {
            if (tick - pair.Value.SeenTick > 600)
                staleHulls.Add(pair.Key);
        }
        foreach (long id in staleHulls)
            hulls.Remove(id);
        staleHulls.Clear();
    }
}
