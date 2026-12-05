using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>A Nascente chunk as the render thread sees it: a still lake (level + mask) or a built surface.</summary>
public struct NascenteChunkView
{
    public int Bx, By;
    /// <summary>1 still lake, 2 resting cells, 3 moving cells (Nascente's Estado).</summary>
    public int State;
    public float LakeLevel;
    public int LakeMask;
    /// <summary>Null for lakes, and for cell chunks until their cells were copied.</summary>
    public NascenteSurface Surface;
}

/// <summary>One spring and its chunks. Immutable once published.</summary>
public sealed class NascenteSpringView
{
    public long Id, PlanetId;
    public Vector3D Centre, Origin, Dir, Front;
    public double R0;
    public float CellSize;
    public NascenteChunkView[] Cells = new NascenteChunkView[0];
    public NascenteChunkView[] Lakes = new NascenteChunkView[0];
}

/// <summary>All springs for one frame, published by volatile swap like <see cref="WaterFrame"/>.</summary>
public sealed class NascenteFrame
{
    public static readonly NascenteFrame Empty = new NascenteFrame(new NascenteSpringView[0]);
    public readonly NascenteSpringView[] Springs;
    public NascenteFrame(NascenteSpringView[] springs) { Springs = springs; }
}

/// <summary>
/// Reads Nascente's water through its render API (mod message 2026112801, integration/nascente/NascenteRenderApi.cs) on the
/// game thread, mirrors the chunks, builds their surfaces (<see cref="NascenteSurfaceBuilder"/>) and publishes a
/// <see cref="NascenteFrame"/> for the render thread. Tells Nascente which layers the plugin draws (SetExternalLayers),
/// every tick, so Nascente draws them itself again 2 s after the plugin stops. Fail-soft: never throws into the game.
/// </summary>
public static class NascenteBridge
{
    public const long ApiMessageId = 2026112801L;
    public const int SupportedApiVersion = 1;

    // Layers (NascenteRenderApi.cs).
    public const int LayerSheets = 1, LayerUnderwater = 2, LayerCaves = 4;

    private const int SpringPollTicks = 30;
    private const int ChunkListPollTicks = 10;
    private const int MovingPollTicks = 6;     // ~10 Hz, like Nascente's own redraw of moving water
    private const int RestingPollTicks = 120;
    private const int CopiesPerTick = 16;
    private const int BuildsPerTick = 8;       // ~80 us each (NascenteSurfaceBuilder, measured on .NET 10)

    private static volatile NascenteFrame current = NascenteFrame.Empty;
    public static NascenteFrame Current => current;

    public static bool ApiReady { get; private set; }

    /// <summary>Layers the plugin draws this tick, set by the takeover; sent to Nascente every tick.</summary>
    public static int WantedLayers;

    /// <summary>Simulation ticks per real second (60 x simulation speed, 0 while paused), for the render thread's clock.</summary>
    public static volatile float TicksPerSecond = 60f;

    private static Func<int> apiVersion;
    private static Func<int> chunkCells;
    private static Action<List<MyTuple<long, long, Vector3D, Vector3D, Vector3D, float>>> getSprings;
    private static Action<long, List<MyTuple<int, int, int, float, int>>> getChunks;
    private static Func<long, int, int, float[], float[], byte[], bool> copyChunk;
    private static Action<int> setExternalLayers;

    private sealed class ChunkMirror
    {
        public int Bx, By, State;
        public float LakeLevel;
        public int LakeMask;
        public NascenteCells Cells, Scratch;
        public bool HasCells, Dirty;
        public int NextPoll, SeenTick;
        public NascenteSurface Surface;
    }

    private sealed class SpringMirror
    {
        public long Id, PlanetId;
        public Vector3D Centre, Origin, Dir, Front;
        public double R0;
        public float CellSize;
        public int SeenTick, NextChunkPoll;
        public readonly Dictionary<long, ChunkMirror> Chunks = new Dictionary<long, ChunkMirror>();
        /// <summary>The same chunks in a list, walked round-robin so a large river never starves its far end.</summary>
        public readonly List<ChunkMirror> Order = new List<ChunkMirror>();
        public int CopyCursor, BuildCursor;
        public bool CellsChanged = true, LakesChanged = true;
        public NascenteSpringView View;
    }

    private static readonly Dictionary<long, SpringMirror> springs = new Dictionary<long, SpringMirror>();
    private static readonly List<MyTuple<long, long, Vector3D, Vector3D, Vector3D, float>> springList = new List<MyTuple<long, long, Vector3D, Vector3D, Vector3D, float>>();
    private static readonly List<MyTuple<int, int, int, float, int>> chunkList = new List<MyTuple<int, int, int, float, int>>();
    private static readonly List<long> removeKeys = new List<long>();
    private static readonly NascenteCells[] neighbourhood = new NascenteCells[9];
    private static readonly HashSet<string> loggedOnce = new HashSet<string>();
    private static bool registered, worldLogged;
    private static readonly System.Diagnostics.Stopwatch updateWatch = new System.Diagnostics.Stopwatch();
    private static double updateMsSum, updateMsMax;
    private static int updateCopies, updateBuilds;
    private static int tick, nextSpringPoll;

    public static long Key(int bx, int by) => ((long)bx << 32) ^ (uint)by;   // Nascente.Chave

    public static void Init()
    {
        MySession.OnLoading += OnSessionLoading;
        MySession.OnUnloading += OnSessionUnloading;
    }

    public static void Dispose()
    {
        try
        {
            MySession.OnLoading -= OnSessionLoading;
            MySession.OnUnloading -= OnSessionUnloading;
            OnSessionUnloading();
        }
        catch { }
    }

    private static void OnSessionLoading()
    {
        try
        {
            Clear();
            MyAPIGateway.Utilities.RegisterMessageHandler(ApiMessageId, OnModMessage);
            registered = true;
        }
        catch (Exception e)
        {
            Log.Error(e, "Could not register the Nascente API handler");
        }
    }

    private static void OnSessionUnloading()
    {
        try
        {
            if (registered)
                MyAPIGateway.Utilities?.UnregisterMessageHandler(ApiMessageId, OnModMessage);
        }
        catch (Exception e)
        {
            Log.Error(e, "Could not unregister the Nascente API handler");
        }
        Clear();
    }

    private static void Clear()
    {
        registered = false;
        ApiReady = false;
        apiVersion = null; chunkCells = null; getSprings = null; getChunks = null; copyChunk = null; setExternalLayers = null;
        springs.Clear();
        loggedOnce.Clear();
        worldLogged = false;
        tick = 0;
        nextSpringPoll = 0;
        WantedLayers = 0;
        current = NascenteFrame.Empty;
    }

    private static void LogOnce(string key, string message)
    {
        if (loggedOnce.Add(key))
            Log.Warn(message);
    }

    private static void OnModMessage(object payload)
    {
        try
        {
            // Nascente also gets "pedir" strings on this id from other mods: only its dictionary matters.
            if (!(payload is Dictionary<string, Delegate> dict))
                return;
            apiVersion = Pick<Func<int>>(dict, "RenderApiVersion");
            if (apiVersion == null)
            {
                LogOnce("noapi", "Nascente found, but without the render API (integration/nascente/NascenteRenderApi.cs): its water stays with Nascente");
                return;
            }
            int version = apiVersion();
            chunkCells = Pick<Func<int>>(dict, "ChunkCells");
            getSprings = Pick<Action<List<MyTuple<long, long, Vector3D, Vector3D, Vector3D, float>>>>(dict, "GetSprings");
            getChunks = Pick<Action<long, List<MyTuple<int, int, int, float, int>>>>(dict, "GetChunks");
            copyChunk = Pick<Func<long, int, int, float[], float[], byte[], bool>>(dict, "CopyChunk");
            setExternalLayers = Pick<Action<int>>(dict, "SetExternalLayers");
            int cells = chunkCells?.Invoke() ?? 0;
            ApiReady = version == SupportedApiVersion && cells == NascenteCells.C
                       && getSprings != null && getChunks != null && copyChunk != null && setExternalLayers != null;
            Log.Info($"Nascente render API received: version {version}, {cells} cells per chunk; {(ApiReady ? "ready" : "NOT supported, its water stays with Nascente")}");
        }
        catch (Exception e)
        {
            Log.Error(e, "Failed to read the Nascente render API");
            ApiReady = false;
        }
    }

    private static T Pick<T>(Dictionary<string, Delegate> dict, string key) where T : class
    {
        if (!dict.TryGetValue(key, out var d) || d == null)
        {
            LogOnce("api:" + key, $"Nascente render API has no '{key}'");
            return null;
        }
        if (d is T typed)
            return typed;
        LogOnce("api:" + key, $"Nascente render API '{key}' has type {d.GetType()}, expected {typeof(T)}");
        return null;
    }

    /// <summary>Game thread, once per simulation tick.</summary>
    public static void Update()
    {
        if (!ApiReady || MySession.Static == null)
            return;
        updateWatch.Restart();
        try
        {
            tick++;
            setExternalLayers(WantedLayers);
            TicksPerSecond = MySandboxGame.IsPaused ? 0f
                : (float)(MyEngineConstants.UPDATE_STEPS_PER_SECOND * MathHelper.Clamp(Sandbox.Engine.Physics.MyPhysics.SimulationRatio, 0f, 1.5f));
            if (tick >= nextSpringPoll)
            {
                nextSpringPoll = tick + SpringPollTicks;
                PollSprings();
            }
            bool changed = false;
            foreach (var s in springs.Values)
                changed |= UpdateSpring(s);
            if (changed)
                Publish();

            // Cost on the game thread (N1 check): average and peak per tick, every 10 s while Nascente has springs.
            double ms = updateWatch.Elapsed.TotalMilliseconds;
            updateMsSum += ms;
            updateMsMax = Math.Max(updateMsMax, ms);
            if (tick % 600 == 0)
            {
                if (springs.Count > 0)
                    Log.Info($"Nascente bridge: {updateMsSum / 600:F3} ms per tick (peak {updateMsMax:F2}), {updateCopies} chunk copies, {updateBuilds} surface builds in 10 s");
                updateMsSum = updateMsMax = 0;
                updateCopies = updateBuilds = 0;
            }

            if (!worldLogged && tick >= 300)
            {
                worldLogged = true;
                foreach (var s in springs.Values)
                    Log.Info($"Nascente spring {s.Id} on planet {s.PlanetId}: R0 {s.R0:F2} m, cell {s.CellSize} m, {s.Chunks.Count} chunk(s)");
            }
        }
        catch (Exception e)
        {
            // Nascente changed in a way we do not understand: hand everything back to it for this session.
            Log.Error(e, "Nascente bridge update failed; Nascente draws its own water again for this session");
            try { setExternalLayers?.Invoke(0); } catch { }
            ApiReady = false;
            current = NascenteFrame.Empty;
        }
    }

    private static void PollSprings()
    {
        getSprings(springList);
        foreach (var t in springList)
        {
            if (!springs.TryGetValue(t.Item1, out var s))
            {
                s = new SpringMirror { Id = t.Item1 };
                springs[t.Item1] = s;
            }
            s.PlanetId = t.Item2;
            s.Centre = t.Item3;
            s.Origin = t.Item4;
            s.Dir = t.Item5;
            s.CellSize = t.Item6;
            // Exactly as Nascente.Iniciar.
            Vector3D up = Vector3D.Normalize(s.Origin - s.Centre);
            s.Front = Vector3D.Cross(up, s.Dir);
            s.R0 = (s.Origin - s.Centre).Length();
            s.SeenTick = tick;
        }
        removeKeys.Clear();
        foreach (var kv in springs)
            if (kv.Value.SeenTick != tick)
                removeKeys.Add(kv.Key);
        foreach (var k in removeKeys)
            springs.Remove(k);
        if (removeKeys.Count > 0)
            Publish();
    }

    /// <summary>Refreshes one spring's chunk list, copies due chunks, rebuilds dirty surfaces. True if its view changed.</summary>
    private static bool UpdateSpring(SpringMirror s)
    {
        if (tick >= s.NextChunkPoll)
        {
            s.NextChunkPoll = tick + ChunkListPollTicks;
            getChunks(s.Id, chunkList);
            foreach (var t in chunkList)
            {
                long key = Key(t.Item1, t.Item2);
                if (!s.Chunks.TryGetValue(key, out var c))
                {
                    c = new ChunkMirror { Bx = t.Item1, By = t.Item2, State = -1 };
                    s.Chunks[key] = c;
                    s.Order.Add(c);
                }
                if (c.State != t.Item3)
                {
                    bool wasLake = c.State == 1, isLake = t.Item3 == 1;
                    if (wasLake || isLake) s.LakesChanged = true;
                    if (!isLake) s.CellsChanged = true;
                    c.State = t.Item3;
                    c.NextPoll = tick;   // copy it now
                    if (isLake) { c.HasCells = false; c.Surface = null; MarkNeighbours(s, c); }
                }
                if (c.State == 1 && (c.LakeLevel != t.Item4 || c.LakeMask != t.Item5))
                    s.LakesChanged = true;
                c.LakeLevel = t.Item4;
                c.LakeMask = t.Item5;
                c.SeenTick = tick;
            }
            removeKeys.Clear();
            foreach (var kv in s.Chunks)
                if (kv.Value.SeenTick != tick)
                    removeKeys.Add(kv.Key);
            foreach (var k in removeKeys)
            {
                var gone = s.Chunks[k];
                s.Chunks.Remove(k);
                s.Order.Remove(gone);
                if (gone.State == 1) s.LakesChanged = true; else s.CellsChanged = true;
                MarkNeighbours(s, gone);
            }
        }

        // Copy the chunks that are due (moving water ~10 Hz, resting water every 2 s), within the budget.
        int copies = 0;
        for (int n = 0; n < s.Order.Count && copies < CopiesPerTick; n++)
        {
            s.CopyCursor = (s.CopyCursor + 1) % s.Order.Count;
            var c = s.Order[s.CopyCursor];
            if (c.State < 2 || tick < c.NextPoll)
                continue;
            copies++;
            updateCopies++;
            c.NextPoll = tick + (c.State == 3 ? MovingPollTicks : RestingPollTicks) + (int)((uint)(c.Bx * 7 + c.By * 13) % 5);
            c.Scratch ??= new NascenteCells();
            if (!copyChunk(s.Id, c.Bx, c.By, c.Scratch.Ground, c.Scratch.Depth, c.Scratch.Flags))
                continue;
            int touched = c.HasCells ? c.Scratch.ChangeMask(c.Cells) : 0x1FF;
            if (touched == 0)
                continue;
            (c.Cells, c.Scratch) = (c.Scratch, c.Cells);
            c.HasCells = true;
            MarkNeighbours(s, c, touched);
        }

        // Rebuild dirty surfaces (a chunk's border texels depend on its 8 neighbours).
        int builds = 0;
        for (int n = 0; n < s.Order.Count && builds < BuildsPerTick; n++)
        {
            s.BuildCursor = (s.BuildCursor + 1) % s.Order.Count;
            var c = s.Order[s.BuildCursor];
            if (!c.Dirty)
                continue;
            c.Dirty = false;
            if (!c.HasCells || c.State < 2)
                continue;
            builds++;
            updateBuilds++;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                s.Chunks.TryGetValue(Key(c.Bx + dx, c.By + dy), out var nb);
                neighbourhood[(dy + 1) * 3 + (dx + 1)] = nb != null && nb.HasCells && nb.State >= 2 ? nb.Cells : null;
            }
            c.Surface = NascenteSurfaceBuilder.Build(neighbourhood, s.CellSize);
            s.CellsChanged = true;
        }
        return s.CellsChanged || s.LakesChanged;
    }

    /// <summary>Marks the chunk and its neighbours for a rebuild; <paramref name="mask"/> picks which (bit (dy + 1) * 3 + (dx + 1)).</summary>
    private static void MarkNeighbours(SpringMirror s, ChunkMirror c, int mask = 0x1FF)
    {
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
            if ((mask & (1 << ((dy + 1) * 3 + dx + 1))) != 0 && s.Chunks.TryGetValue(Key(c.Bx + dx, c.By + dy), out var n))
                n.Dirty = true;
    }

    private static void Publish()
    {
        var list = new NascenteSpringView[springs.Count];
        int i = 0;
        foreach (var s in springs.Values)
        {
            var old = s.View;
            var v = new NascenteSpringView
            {
                Id = s.Id, PlanetId = s.PlanetId, Centre = s.Centre, Origin = s.Origin, Dir = s.Dir, Front = s.Front,
                R0 = s.R0, CellSize = s.CellSize,
                Cells = s.CellsChanged || old == null ? Collect(s, false) : old.Cells,
                Lakes = s.LakesChanged || old == null ? Collect(s, true) : old.Lakes,
            };
            s.CellsChanged = s.LakesChanged = false;
            s.View = v;
            list[i++] = v;
        }
        current = new NascenteFrame(list);
    }

    private static NascenteChunkView[] Collect(SpringMirror s, bool lakes)
    {
        int n = 0;
        foreach (var c in s.Chunks.Values)
            if (lakes ? c.State == 1 : c.Surface != null && c.Surface.DrawnCells > 0)
                n++;
        var a = new NascenteChunkView[n];
        int i = 0;
        foreach (var c in s.Chunks.Values)
        {
            if (lakes ? c.State != 1 : c.Surface == null || c.Surface.DrawnCells == 0)
                continue;
            a[i++] = new NascenteChunkView { Bx = c.Bx, By = c.By, State = c.State, LakeLevel = c.LakeLevel, LakeMask = c.LakeMask, Surface = lakes ? null : c.Surface };
        }
        return a;
    }
    /// <summary>Gives every layer back to Nascente at once (the plugin's update failed or is shutting down).</summary>
    public static void HandBack()
    {
        WantedLayers = 0;
        try
        {
            if (ApiReady)
                setExternalLayers?.Invoke(0);
        }
        catch { }
    }

    private static readonly MyStringId DebugMaterial = MyStringId.GetOrCompute("Square");
    private static readonly Vector4 DebugWater = new Vector4(1f, 0.9f, 0f, 1f);
    private static readonly Vector4 DebugBank = new Vector4(1f, 0.3f, 0f, 1f);

    /// <summary>
    /// Debug view (N0): a yellow point at the surface Nascente's buoyancy uses (ground + depth at the cell centre) for each
    /// water cell within <paramref name="range"/> of the camera, an orange one at the level of each bank cell. Game thread.
    /// </summary>
    public static void DrawDebug(Vector3D camera, double range)
    {
        if (!ApiReady)
            return;
        foreach (var s in springs.Values)
        {
            foreach (var c in s.Order)
            {
                if (!c.HasCells || c.State < 2 || c.Surface == null)
                    continue;
                double cs = s.CellSize;
                double half = NascenteCells.C * 0.5;
                Vector3D middle = s.Centre + Vector3D.Normalize(s.Origin + s.Dir * ((c.Bx * 2 + 1) * half * cs) + s.Front * ((c.By * 2 + 1) * half * cs) - s.Centre)
                                  * (s.R0 + 0.5 * (c.Surface.MinHeight + c.Surface.MaxHeight));
                if (Vector3D.Distance(middle, camera) > range + NascenteCells.C * cs + 0.5 * (c.Surface.MaxHeight - c.Surface.MinHeight))
                    continue;
                for (int j = 0; j < NascenteCells.C; j++)
                for (int i = 0; i < NascenteCells.C; i++)
                {
                    int k = i + j * NascenteCells.C;
                    int t = ((j + 1) * NascenteSurface.Side + (i + 1)) * 4;
                    float code = c.Surface.Texels[t + 3];
                    if (code == NascenteSurfaceBuilder.CodeNone)
                        continue;
                    double x = (c.Bx * (double)NascenteCells.C + i + 0.5) * cs, y = (c.By * (double)NascenteCells.C + j + 0.5) * cs;
                    double h = code == NascenteSurfaceBuilder.CodeWater ? c.Cells.Ground[k] + c.Cells.Depth[k] : c.Surface.Texels[t];
                    Vector3D p = s.Centre + Vector3D.Normalize(s.Origin + s.Dir * x + s.Front * y - s.Centre) * (s.R0 + h);
                    if (Vector3D.DistanceSquared(p, camera) > range * range)
                        continue;
                    MyTransparentGeometry.AddPointBillboard(DebugMaterial, code == NascenteSurfaceBuilder.CodeWater ? DebugWater : DebugBank, p, 0.06f, 0f);
                }
            }
        }
    }
}
