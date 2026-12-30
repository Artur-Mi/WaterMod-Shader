using System;
using System.Collections.Generic;
using System.Diagnostics;
using ClientPlugin.Render;
using HarmonyLib;
using Sandbox;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 7d (D27): finds the small things near the camera that go through the sea's surface, and makes a <see cref="Splash"/> of each. Game thread.
/// At those things the Water Mod's own puff ("WaterSplashSmall") is left out; its sounds stay. Fails alone.
/// </summary>
public static class SplashWatch
{
    private const double MaxDistance = 120;         // m from the camera
    private const float MostLength = 6;             // m: from there on it is a ship (HullShape.LeastLength)
    private const int LookEvery = 10, MostThings = 100, Quiet = 24;     // ticks; things; ticks after a splash in which the same thing makes no other
    private const float PersonSize = 0.35f, PersonHalf = 0.9f, Teleport = 300;    // m, m, m/s

    private sealed class Thing
    {
        public MyEntity Entity;
        public bool Kept;
        public float Size;                          // half its width (m)
        public Vector3 Half;                        // of a grid's box (m, its own axes); else X: from its middle down to its underside
        public Vector3D At;                         // its middle, as of the last tick
        public double Low = double.NaN;             // its underside over the sea then (m), NaN: not known
        public Vector3 Velocity;
        public WaterSnapshot Water;
        public int QuietUntil;
    }

    private sealed class Places
    {
        public int Count;
        public readonly Vector4D[] At = new Vector4D[MostThings];       // w: how far around (m), squared
    }

    private static readonly List<Thing> things = new List<Thing>();
    private static readonly List<MyEntity> found = new List<MyEntity>();
    private static readonly List<Splash> live = new List<Splash>();
    private static Splash[] list = new Splash[0];
    private static bool changed, failed;
    private static int tick, number;
    private static volatile Places hidden;          // the mod makes its puffs on worker threads: replaced, never changed

    public static void Clear()
    {
        Drop();
        failed = false;
    }

    private static void Drop()
    {
        things.Clear();
        live.Clear();
        list = new Splash[0];
        changed = false;
        hidden = null;
        Splashes.Publish(null);
    }

    /// <summary>Every tick, after the bridge.</summary>
    public static void Update(bool wanted)
    {
        if (failed || MySandboxGame.IsPaused && wanted)
            return;             // the drops hang in the air: SplashFrame.TickAt goes no further than a few ticks
        try
        {
            var camera = MyAPIGateway.Session?.Camera;
            if (!wanted || camera == null || WaterModBridge.Current.Waters.Count == 0)
            {
                if (things.Count > 0 || live.Count > 0) Drop();
                return;
            }
            tick++;
            if (tick % LookEvery == 0)
                LookAround(camera.Position);
            Places near = null;
            foreach (var x in things)
                Follow(x, ref near);
            hidden = near;
            for (int i = live.Count - 1; i >= 0; i--)
                if (tick - live[i].Born > 60 * live[i].Life) { live.RemoveAt(i); changed = true; }
            if (changed)
            {
                list = live.ToArray();
                changed = false;
            }
            Splashes.Publish(list.Length == 0 ? null : new SplashFrame(list, tick, WaterModBridge.Current.Waters[0].TicksPerSecond, Stopwatch.GetTimestamp()));
        }
        catch (Exception e)
        {
            Drop();
            failed = true;
            Log.Error(e, "Looking for things that fall into the sea failed; they make no splash for this session");
        }
    }

    private static void LookAround(Vector3D eye)
    {
        found.Clear();
        var sphere = new BoundingSphereD(eye, MaxDistance);
        MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, found);
        foreach (var x in things)
            x.Kept = false;
        foreach (var e in found)
        {
            if (e.Closed || e.MarkedForClose || !Fits(e, out float size, out Vector3 half))
                continue;
            Thing thing = null;
            foreach (var x in things)
                if (x.Entity == e) thing = x;
            if (thing == null)
            {
                if (things.Count >= MostThings)
                    continue;
                things.Add(thing = new Thing { Entity = e });
            }
            thing.Kept = true;
            thing.Size = size;
            thing.Half = half;
        }
        found.Clear();
        // One that is gone may have been taken away in this very tick: Follow looks at it first
        things.RemoveAll(x => !x.Kept && !x.Entity.Closed);
    }

    private static bool Fits(MyEntity e, out float size, out Vector3 half)
    {
        size = 0;
        half = Vector3.Zero;
        switch (e)
        {
            case MyCharacter _:
                size = PersonSize;
                half.X = PersonHalf;
                return true;
            case MyFloatingObject _:
            case MyInventoryBagEntity _:
            case MyMeteor _:
                size = half.X = 0.6f * e.PositionComp.LocalVolume.Radius;       // the ball around it is wider than itself
                return size > 0;
            case MyCubeGrid g:
                Vector3 box = g.PositionComp.LocalAABB.HalfExtents;
                if (g.IsPreview || g.Physics == null || g.IsStatic || g.BlocksCount == 0 || 2 * box.Max() >= MostLength || PartOfAShip(g))
                    return false;
                half = box;
                size = 0.9f * (box.X + box.Y + box.Z - box.Max() - box.Min());
                return true;
            default:
                return false;
        }
    }

    /// <summary>A wheel or an arm of something larger.</summary>
    private static bool PartOfAShip(MyCubeGrid g)
    {
        var group = MyCubeGridGroups.Static.Mechanical.GetGroup(g);
        if (group == null || group.Nodes.Count < 2)
            return false;
        foreach (var node in group.Nodes)
            if (node.NodeData.PositionComp.LocalAABB.Size.Max() >= MostLength) return true;
        return false;
    }

    private static void Follow(Thing x, ref Places near)
    {
        var e = x.Entity;
        if (e.Closed || e.MarkedForClose)
        {
            // The mod takes a meteor away the moment it touches the sea
            if (e is MyMeteor && !double.IsNaN(x.Low) && x.Low > 0)
            {
                float falls = Vector3.Dot(x.Velocity, (Vector3)Vector3D.Normalize(x.At - x.Water.Center));
                if (x.Low + falls * 0.1f <= 0)
                    Make(x, x.At, -falls);
            }
            x.Low = double.NaN;
            return;
        }
        Vector3D at = e.PositionComp.WorldAABB.Center, before = x.At;
        x.At = at;
        double over = OverTheSea(at, out var water);
        if (water == null || !WaterTakeover.IsCandidate(water))
        {
            x.Low = double.NaN;
            return;
        }
        Vector3 up = (Vector3)Vector3D.Normalize(at - water.Center);
        float under = x.Half.X;
        if (e is MyCubeGrid)
        {
            MatrixD m = e.WorldMatrix;
            under = (float)(Math.Abs(Vector3D.Dot(m.Right, up)) * x.Half.X + Math.Abs(Vector3D.Dot(m.Up, up)) * x.Half.Y + Math.Abs(Vector3D.Dot(m.Backward, up)) * x.Half.Z);
        }
        double low = over - under, was = x.Low;
        bool known = !double.IsNaN(was) && x.Water.PlanetId == water.PlanetId;
        x.Low = low;
        x.Water = water;
        x.Velocity = (Vector3)((at - before) * MyEngineConstants.UPDATE_STEPS_PER_SECOND);
        if (!known || x.Velocity.LengthSquared() > Teleport * Teleport)
        {
            x.Velocity = Vector3.Zero;      // met only now, or put somewhere else
            return;
        }
        // The mod looks only every few ticks: by then what falls fast is far under the place where it makes its puff
        double around = 3 + 2 * x.Size + 0.5 * x.Velocity.Length();
        if (Math.Abs(over) < around)
        {
            near = near ?? new Places();
            if (near.Count < MostThings)
            {
                near.At[near.Count++] = new Vector4D(at, around * around);
            }
        }
        if (tick < x.QuietUntil)
            return;
        float into = Splash.Through((float)was, (float)low, x.Size, Vector3.Dot(x.Velocity, up));
        if (into != 0)
            Make(x, at, into);
    }

    private static void Make(Thing x, Vector3D at, float into)
    {
        Vector3D direction = Vector3D.Normalize(at - x.Water.Center);
        if (InADryRoom(at - direction * (x.Low + (x.Entity is MyCubeGrid ? x.Size : x.Half.X) + 0.3)))
            return;
        Vector3 up = (Vector3)direction;
        x.QuietUntil = tick + Quiet;
        var made = new Splash(x.Water.PlanetId, direction, x.Size, into, x.Velocity - up * Vector3.Dot(x.Velocity, up), ++number, tick);
        if (live.Count >= Splash.Most)
        {
            // In place of the one nearest its end
            int oldest = 0;
            double least = double.MaxValue;
            for (int i = 0; i < live.Count; i++)
            {
                double left = 1 - (tick - live[i].Born) / (60 * live[i].Life);
                if (left < least) { least = left; oldest = i; }
            }
            live.RemoveAt(oldest);
        }
        live.Add(made);
        changed = true;
        if (Config.Current.DebugDraw)
            Log.Info($"Splash: {x.Entity.GetType().Name} {2 * x.Size:F1} m wide, {into:F1} m/s; thrown {made.Throw:F1} m/s, air down to {made.Depth:F1} m");
    }

    /// <summary>With its tide, and its swell where that can matter.</summary>
    private static double OverTheSea(Vector3D at, out WaterSnapshot water)
    {
        water = null;
        double least = double.MaxValue;
        foreach (var w in WaterModBridge.Current.Waters)
        {
            Vector3D up = at - w.Center;
            double height = up.Normalize() - w.Radius;
            height -= Vector3D.Dot(up, w.TideDirection) * w.TideHeight;
            if (Math.Abs(height) > MaxDistance * 2 || Math.Abs(height) >= Math.Abs(least))
                continue;
            if (w.HasWaveTimer && w.WaveHeight != 0 && Math.Abs(height) < 20 + 2 * Math.Abs(w.WaveHeight * w.WaveHeightMultiplier))
            {
                WaveNoiseMirror.Split(up, w.Radius, w.WaveTimer, w.WaveScale, out var cell, out var offset);
                height -= WaveNoiseMirror.NoiseGrad(cell, offset).W * w.WaveHeight * w.WaveHeightMultiplier;
            }
            least = height;
            water = w;
        }
        return least;
    }

    private static bool InADryRoom(Vector3D at)
    {
        foreach (var grid in DryRooms.Current)
        {
            Vector3 local = (Vector3)Vector3D.TransformNormal(at - grid.World.Translation, MatrixD.Transpose(grid.World));
            if (grid.Volume.IsDry(local, grid.Levels)) return true;
        }
        return false;
    }

    // ---- the mod's puff

    /// <summary>Once, before the mod is compiled: later its code may already hold a copy of a method that short.</summary>
    public static void Patch()
    {
        try
        {
            var method = AccessTools.Method(typeof(MyParticlesManager), nameof(MyParticlesManager.TryCreateParticleEffect),
                new[] { typeof(string), typeof(MatrixD).MakeByRefType(), typeof(Vector3D).MakeByRefType(), typeof(uint), typeof(MyParticleEffect).MakeByRefType(), typeof(int) });
            if (method == null)
                throw new MissingMethodException("MyParticlesManager.TryCreateParticleEffect not found");
            new Harmony(Plugin.Name + ".ModSplashes").Patch(method, prefix: new HarmonyMethod(typeof(SplashWatch), nameof(Prefix)));
        }
        catch (Exception e)
        {
            Log.Warn("Could not patch the game's particle effects; the Water Mod's puffs stay beside the splashes: " + e.Message);
        }
    }

    private static bool Prefix(string effectName, ref Vector3D worldPosition, ref MyParticleEffect effect, ref bool __result)
    {
        Places places = hidden;
        if (places == null || effectName != "WaterSplashSmall")
            return true;
        for (int i = 0; i < places.Count; i++)
        {
            Vector4D p = places.At[i];
            if (Vector3D.DistanceSquared(new Vector3D(p.X, p.Y, p.Z), worldPosition) > p.W)
                continue;
            effect = null;
            return __result = false;
        }
        return true;
    }
}
