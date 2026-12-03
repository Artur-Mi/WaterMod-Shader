using System;
using System.Reflection;
using ClientPlugin.Bridge;
using ClientPlugin.DebugView;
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
        WaterModBridge.Dispose();
        Instance = null;
    }

    public void Update()
    {
        if (updateFailed || !Config.Current.Enabled)
            return;
        try
        {
            WaterModBridge.Update();
            WaterDebugDraw.Draw();
        }
        catch (Exception e)
        {
            updateFailed = true;
            Log.Error(e, "Update failed; plugin off until restart");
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
