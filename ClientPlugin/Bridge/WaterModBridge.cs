using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Sandbox;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.Components;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// Reads water data from the Water Mod (Workshop 2200451495) on the game thread.
/// API first (mod message 50271), reflection only for what the API lacks.
/// Every entry point is fail-soft: nothing here throws into the game.
/// </summary>
public static class WaterModBridge
{
    public const long ModApiMessageId = 50271;

    // The latest frame, swapped atomically for the render thread.
    private static volatile WaterFrame current = WaterFrame.Empty;
    public static WaterFrame Current => current;

    public static bool ApiReady { get; private set; }

    /// <summary>The mod's compiled script assembly for this session (null until the API arrives).</summary>
    public static Assembly ModAssembly { get; private set; }

    /// <summary>Raised on the game thread when a session ends.</summary>
    public static event Action SessionUnloading;

    // API delegates (exact keys and types from WaterAPIComponent / WaterModAPI V3.22)
    private static Func<MyPlanet, bool> hasWater;
    private static Func<MyPlanet, MyTuple<Vector3D, float, float, float>> getPhysicalData;
    private static Func<MyPlanet, MyTuple<float, float, float, int>> getWaveData;
    private static Func<MyPlanet, MyTuple<Vector3D, bool, bool>> getRenderData;
    private static Func<MyPlanet, MyTuple<float, float>> getTideData;
    private static Func<MyPlanet, Vector3D> getTideDirection;
    private static Func<Vector3D, MyPlanet, Vector3D> getClosestSurfacePoint;

    // Reflection (null = unavailable; the features that need it are off)
    private static Type waterComponentType;
    private static FieldInfo waveTimerField;
    private static FieldInfo radiusField;
    private static FieldInfo settingsField;
    private static MemberInfo volumetricMember;
    private static MemberInfo textureMember;
    private static MemberInfo enableFoamMember;
    private static MethodInfo getWaveModifierMethod;
    private static FieldInfo waveModHeightField;
    private static FieldInfo waveModScaleField;

    private static readonly HashSet<string> loggedOnce = new HashSet<string>();
    private static bool registered;
    private static bool worldLogged;
    private static int ticksSinceLoad;

    public static Func<Vector3D, MyPlanet, Vector3D> GetClosestSurfacePoint => getClosestSurfacePoint;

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

    // Raised from MySession.LoadDataComponents, before any session component's BeforeStart.
    private static void OnSessionLoading()
    {
        try
        {
            Clear();
            if (!Config.Current.Enabled)
                return;
            MyAPIGateway.Utilities.RegisterMessageHandler(ModApiMessageId, OnModMessage);
            registered = true;
            Log.Info("Session loading: listening for the Water Mod API on message " + ModApiMessageId);
        }
        catch (Exception e)
        {
            Log.Error(e, "Could not register the Water Mod API handler");
        }
    }

    private static void OnSessionUnloading()
    {
        try
        {
            if (registered)
                MyAPIGateway.Utilities?.UnregisterMessageHandler(ModApiMessageId, OnModMessage);
        }
        catch (Exception e)
        {
            Log.Error(e, "Could not unregister the Water Mod API handler");
        }
        try { SessionUnloading?.Invoke(); }
        catch (Exception e) { Log.Error(e, "Session unload handler failed"); }
        if (registered || ApiReady)
            Log.Info("Session unloading: bridge cleared");
        Clear();
    }

    private static void Clear()
    {
        registered = false;
        ApiReady = false;
        ModAssembly = null;
        hasWater = null; getPhysicalData = null; getWaveData = null; getRenderData = null;
        getTideData = null; getTideDirection = null; getClosestSurfacePoint = null;
        waterComponentType = null; waveTimerField = null; radiusField = null; settingsField = null;
        volumetricMember = null; textureMember = null; enableFoamMember = null;
        getWaveModifierMethod = null; waveModHeightField = null; waveModScaleField = null;
        loggedOnce.Clear();
        worldLogged = false;
        ticksSinceLoad = 0;
        current = WaterFrame.Empty;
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
            if (!(payload is Dictionary<string, Delegate> dict))
            {
                // Other mods use the same id for their client wrappers; ignore anything else.
                return;
            }

            hasWater = Pick<Func<MyPlanet, bool>>(dict, "HasWater");
            getPhysicalData = Pick<Func<MyPlanet, MyTuple<Vector3D, float, float, float>>>(dict, "GetPhysicalData");
            getWaveData = Pick<Func<MyPlanet, MyTuple<float, float, float, int>>>(dict, "GetWaveData");
            getRenderData = Pick<Func<MyPlanet, MyTuple<Vector3D, bool, bool>>>(dict, "GetRenderData");
            getTideData = Pick<Func<MyPlanet, MyTuple<float, float>>>(dict, "GetTideData");
            getTideDirection = Pick<Func<MyPlanet, Vector3D>>(dict, "GetTideDirection");
            getClosestSurfacePoint = Pick<Func<Vector3D, MyPlanet, Vector3D>>(dict, "GetClosestSurfacePoint");

            ApiReady = hasWater != null && getPhysicalData != null;
            Log.Info($"Water Mod API received ({dict.Count} entries); core API {(ApiReady ? "ready" : "MISSING, bridge off")}");

            Assembly modAssembly = hasWater?.Method?.DeclaringType?.Assembly;
            ModAssembly = modAssembly;
            if (modAssembly != null)
                ResolveReflection(modAssembly);
            else
                LogOnce("asm", "Could not find the Water Mod's script assembly; reflection features off");
        }
        catch (Exception e)
        {
            Log.Error(e, "Failed to read the Water Mod API");
            ApiReady = false;
        }
    }

    private static T Pick<T>(Dictionary<string, Delegate> dict, string key) where T : class
    {
        if (!dict.TryGetValue(key, out var d) || d == null)
        {
            LogOnce("api:" + key, $"Water Mod API has no '{key}'");
            return null;
        }
        if (d is T typed)
            return typed;
        LogOnce("api:" + key, $"Water Mod API '{key}' has type {d.GetType()}, expected {typeof(T)}");
        return null;
    }

    private static void ResolveReflection(Assembly asm)
    {
        const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        Type[] types;
        try { types = asm.GetTypes(); }
        catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }

        Type Find(string name) =>
            types.FirstOrDefault(t => t.FullName != null && t.FullName.StartsWith("Jakaria") && t.Name == name)
            ?? types.FirstOrDefault(t => t.Name == name);

        waterComponentType = Find("WaterComponent");
        if (waterComponentType == null || !typeof(MyComponentBase).IsAssignableFrom(waterComponentType))
        {
            waterComponentType = null;
            LogOnce("WaterComponent", "Type WaterComponent not found; WaveTimer and settings reflection off");
        }
        else
        {
            waveTimerField = waterComponentType.GetField("WaveTimer", inst);
            if (waveTimerField == null || waveTimerField.FieldType != typeof(double))
            {
                waveTimerField = null;
                LogOnce("WaveTimer", "WaterComponent.WaveTimer (double) not found; wave phase unavailable");
            }

            // The API's GetPhysicalData casts the radius to float (mm steps); read the double.
            radiusField = waterComponentType.GetField("Radius", inst);
            if (radiusField == null || radiusField.FieldType != typeof(double))
            {
                radiusField = null;
                LogOnce("Radius", "WaterComponent.Radius (double) not found; using the API's float radius");
            }

            settingsField = waterComponentType.GetField("Settings", inst);
            if (settingsField == null)
            {
                LogOnce("Settings", "WaterComponent.Settings not found; Volumetric/Texture/EnableFoam unavailable");
            }
            else
            {
                Type st = settingsField.FieldType;
                volumetricMember = Member(st, "Volumetric", inst);
                textureMember = Member(st, "Texture", inst);
                enableFoamMember = Member(st, "EnableFoam", inst);
                if (volumetricMember == null) LogOnce("Volumetric", "Settings.Volumetric not found");
                if (textureMember == null) LogOnce("Texture", "Settings.Texture not found");
                if (enableFoamMember == null) LogOnce("EnableFoam", "Settings.EnableFoam not found");
            }
        }

        Type utils = Find("WaterUtils");
        getWaveModifierMethod = utils?.GetMethod("GetWaveModifier", stat, null, new[] { typeof(Vector3D) }, null);
        if (getWaveModifierMethod != null)
        {
            Type rt = getWaveModifierMethod.ReturnType;
            waveModHeightField = rt.GetField("HeightMultiplier", inst);
            waveModScaleField = rt.GetField("ScaleMultiplier", inst);
            if (waveModHeightField == null || waveModScaleField == null)
                getWaveModifierMethod = null;
        }
        if (getWaveModifierMethod == null)
            LogOnce("GetWaveModifier", "WaterUtils.GetWaveModifier not found; weather multipliers fixed at 1");

        Log.Info($"Reflection: WaveTimer {Ok(waveTimerField)}, Radius {Ok(radiusField)}, Volumetric {Ok(volumetricMember)}, Texture {Ok(textureMember)}, " +
                 $"EnableFoam {Ok(enableFoamMember)}, GetWaveModifier {Ok(getWaveModifierMethod)} (assembly {asm.GetName().Name})");
    }

    private static string Ok(object o) => o != null ? "ok" : "missing";

    private static MemberInfo Member(Type t, string name, BindingFlags flags)
    {
        return (MemberInfo)t.GetField(name, flags) ?? t.GetProperty(name, flags);
    }

    private static object ReadMember(MemberInfo m, object target)
    {
        if (m is FieldInfo f) return f.GetValue(target);
        if (m is PropertyInfo p) return p.GetValue(target, null);
        return null;
    }

    /// <summary>Game thread, once per simulation tick.</summary>
    public static void Update()
    {
        if (!ApiReady || MySession.Static == null)
            return;

        try
        {
            ticksSinceLoad++;
            current = BuildFrame();

            // Wait a moment after load so the mod has finished syncing its settings.
            if (!worldLogged && ticksSinceLoad >= 120)
            {
                worldLogged = true;
                var waters = current.Waters;
                Log.Info($"World loaded: {waters.Count} water planet(s)");
                foreach (var w in waters)
                    Log.Info("  " + w);
            }
        }
        catch (Exception e)
        {
            // An exception here means the mod changed in a way we do not understand: stop for this session.
            Log.Error(e, "Water bridge update failed; bridge off for this session");
            ApiReady = false;
            current = WaterFrame.Empty;
        }
    }

    private static WaterFrame BuildFrame()
    {
        long now = Stopwatch.GetTimestamp();
        var list = new List<WaterSnapshot>();
        Vector3D camera = MyAPIGateway.Session?.Camera?.Position ?? Vector3D.Zero;

        // The mod advances WaveTimer once per simulation tick (WaterComponent.Simulate from
        // UpdateAfterSimulation); ticks run at 60/s times the local simulation speed.
        double ticksPerSecond = MySandboxGame.IsPaused ? 0.0
            : MyEngineConstants.UPDATE_STEPS_PER_SECOND * MathHelper.Clamp(Sandbox.Engine.Physics.MyPhysics.SimulationRatio, 0f, 1.5f);

        float heightMul = 1f, scaleMul = 1f;
        if (getWaveModifierMethod != null)
        {
            try
            {
                object mod = getWaveModifierMethod.Invoke(null, new object[] { camera });
                heightMul = (float)waveModHeightField.GetValue(mod);
                scaleMul = (float)waveModScaleField.GetValue(mod);
            }
            catch (Exception e)
            {
                LogOnce("GetWaveModifier.call", "GetWaveModifier failed, weather multipliers off: " + e.Message);
                getWaveModifierMethod = null;
            }
        }

        foreach (MyPlanet planet in MyPlanets.GetPlanets())
        {
            if (planet == null || planet.Closed)
                continue;
            if (!hasWater(planet))
                continue;

            var phys = getPhysicalData(planet);
            var wave = getWaveData?.Invoke(planet) ?? default;
            var render = getRenderData?.Invoke(planet) ?? default;
            var tide = getTideData?.Invoke(planet) ?? default;
            Vector3D tideDir = getTideDirection?.Invoke(planet) ?? Vector3D.Zero;

            double waveTimer = double.NaN;
            double radius = phys.Item2;
            bool? volumetric = null, foam = null;
            string texture = null;

            if (waterComponentType != null && planet.Components.TryGet(waterComponentType, out MyComponentBase comp) && comp != null)
            {
                if (waveTimerField != null)
                    waveTimer = (double)waveTimerField.GetValue(comp);
                if (radiusField != null)
                    radius = (double)radiusField.GetValue(comp);

                object settings = settingsField?.GetValue(comp);
                if (settings != null)
                {
                    if (volumetricMember != null && ReadMember(volumetricMember, settings) is bool v) volumetric = v;
                    if (enableFoamMember != null && ReadMember(enableFoamMember, settings) is bool f) foam = f;
                    if (textureMember != null)
                        texture = TextureName(ReadMember(textureMember, settings));
                }
            }

            list.Add(new WaterSnapshot(
                planet.EntityId, phys.Item1, radius,
                wave.Item1, wave.Item2, wave.Item3,
                tide.Item1, tide.Item2, tideDir,
                render.Item1, render.Item2, render.Item3,
                volumetric, texture, foam,
                waveTimer, now, ticksPerSecond, heightMul, scaleMul));
        }

        return new WaterFrame(list.ToArray(), now);
    }

    private static string TextureName(object tex)
    {
        if (tex == null) return null;
        try
        {
            var p = tex.GetType().GetProperty("String", BindingFlags.Instance | BindingFlags.Public);
            if (p != null && p.PropertyType == typeof(string))
                return (string)p.GetValue(tex, null);
        }
        catch { }
        return tex.ToString();
    }

    /// <summary>Find the planet entity for a snapshot (game thread only).</summary>
    public static MyPlanet FindPlanet(long id)
    {
        foreach (var p in MyPlanets.GetPlanets())
            if (p != null && p.EntityId == id)
                return p;
        return null;
    }
}
