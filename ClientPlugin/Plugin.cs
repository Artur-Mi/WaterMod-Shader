using System;
using System.Reflection;
using ClientPlugin.Bridge;
using ClientPlugin.DebugView;
using ClientPlugin.Render;
using ClientPlugin.Settings;
using ClientPlugin.Settings.Layouts;
using HarmonyLib;
using Sandbox.Graphics.GUI;
using VRage.Plugins;

// Define assembly version when compiled by Pulsar
#if !LOCAL_BUILD
[assembly: AssemblyVersion("0.0.1.0")]
[assembly: AssemblyFileVersion("0.0.1.0")]

#endif
namespace ClientPlugin;

// ReSharper disable once UnusedType.Global
public class Plugin : IPlugin
{
    public const string Name = "WaterModShader";
    public static Plugin Instance { get; private set; }
    public static string AssetFolder { get; private set; }
    private SettingsGenerator settingsGenerator;
    private bool updateFailed;

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining
    )]
    public void Init(object gameInstance)
    {
        Instance = this;
        try
        {
            Instance.settingsGenerator = new SettingsGenerator();
            var harmony = new Harmony(Name);
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            WaterModBridge.Init();
            WaterTakeover.Init();
            SplashWatch.Patch();
            WaterModBridge.SessionUnloading += HullShape.Clear;
            WaterModBridge.SessionUnloading += DryRooms.Clear;
            WaterModBridge.SessionUnloading += SplashWatch.Clear;
            Log.Info($"Initialized (Enabled {Config.Current.Enabled}, DebugDraw {Config.Current.DebugDraw}, assets {AssetFolder ?? "none"})");
        }
        catch (Exception e)
        {
            Log.Error(e, "Init failed");
        }
    }

    public void Dispose()
    {
        // IMPORTANT: Do NOT call harmony.UnpatchAll() here! It may break other plugins.
        WaterModBridge.SessionUnloading -= HullShape.Clear;
        WaterModBridge.SessionUnloading -= DryRooms.Clear;
        WaterModBridge.SessionUnloading -= SplashWatch.Clear;
        WaterTakeover.Dispose();
        WaterModBridge.Dispose();
        Instance = null;
    }

    public void Update()
    {
        if (updateFailed)
            return;
        try
        {
            // The bridge keeps running while disabled, so turning Enabled off hands
            // the sea back to the mod at once and turning it on takes it again.
            WaterModBridge.Update();
            WaterTakeover.Update();
            HullShape.Update(Config.Current.Enabled && (Config.Current.HullWater || Config.Current.DebugView == WaterDebugView.HullWater));
            ModWakeHiding.Update(HullShape.Current, HullFluid.FoamOnSea, HullShape.Others);
            DryRooms.Update(Config.Current.Enabled && Config.Current.DryRooms, Config.Current.Flooding, Config.Current.SimulatesShips && HullFluid.Usable);
            SplashWatch.Update(Config.Current.Enabled && Config.Current.Splashes && WaterRenderer.ShadersReady && !WaterRenderer.Failed && Splashes.Usable);
            if (Config.Current.Enabled)
                WaterDebugDraw.Draw();
            WaveParityProbe.Update();
        }
        catch (Exception e)
        {
            updateFailed = true;
            try
            {
                WaterRenderer.PublishHandled(new Bridge.WaterSnapshot[0]);
                ModSurfaceSuppression.Remove();
            }
            catch { }
            Log.Error(e, "Update failed; plugin off until restart, the mod's sea is restored");
        }
    }

    // ReSharper disable once UnusedMember.Global
    public void OpenConfigDialog()
    {
        Instance.settingsGenerator.SetLayout<Simple>();
        MyGuiSandbox.AddScreen(Instance.settingsGenerator.Dialog);
    }

    // Called by Pulsar with the AssetFolder declared in WaterModShader.xml (ClientPlugin/Shaders).
    // ReSharper disable once UnusedMember.Global
    public void LoadAssets(string folder)
    {
        AssetFolder = folder;
        Log.Info("Asset folder: " + folder);
    }
}
