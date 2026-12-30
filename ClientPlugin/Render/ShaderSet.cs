using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using VRage.FileSystem;
using SharpDX.Direct3D;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Finds the shader sources (Pulsar asset folder, or the copies embedded in the assembly),
/// flattens their includes and creates them through the game's shader registries, which
/// cache the bytecode and recompile after device resets. Flattening avoids the include
/// handler callback, which the Linux build's D3D compiler never receives.
/// All of it runs on threads of its own, and only for the permutations in use: compiled forms that ship with the plugin
/// are taken first (<see cref="ShippedShaders"/>), and the mod draws its sea until the first ones are there.
/// </summary>
public static class ShaderSet
{
    private static readonly string[] Files = { "WaterCommon.hlsli", "WaveNoise.hlsli", "WaterLights.hlsli", "WaterVS.hlsl", "SeaPlacePS.hlsl", "PaneTintPS.hlsl", "SeaShadePS.hlsl", "SeabedShadePS.hlsl", "SunBeside.hlsli", "WaterPS.hlsl", "RoomLightVS.hlsl", "UnderwaterVS.hlsl", "HullFluidCS.hlsl", "HullLightCS.hlsl", "HullField.hlsli", "HullPatch.hlsli", "Fleet.hlsli", "HullRing.hlsli", "HullPatchKernels.hlsli", "HullFoam.hlsli", "HullSpray.hlsli", "Splash.hlsli", "HullSprayVS.hlsl", "HullSprayPS.hlsl", "HullBubblesVS.hlsl", "HullBubblesPS.hlsl", "DryRooms.hlsli", "HullRoom.hlsli", "BurstVS.hlsl", "BurstPS.hlsl", "RoomMouth.hlsli", "FloodMouths.hlsli", "FloodVS.hlsl", "FloodPS.hlsl", "SeaWaves.hlsli", "SeaMirror.hlsli", "SeaMirrorCS.hlsl", "SeaWavesCS.hlsl", "SeaAir.hlsli", "SeaAirCS.hlsl" };

    public static MyVertexShaders.Id VertexShader = MyVertexShaders.Id.NULL;
    /// <summary>Full-screen triangle, for the sea's second step and the underwater volume pass (M6).</summary>
    public static MyVertexShaders.Id VolumeVertexShader = MyVertexShaders.Id.NULL;
    /// <summary>The same triangle for the shaders with dry rooms: it brings the light in a flooded room along (RoomLightVS.hlsl).</summary>
    public static MyVertexShaders.Id RoomVertexShader = MyVertexShaders.Id.NULL;
    /// <summary>
    /// Pixel shader per permutation: shadow variant + <see cref="ShadowVariants"/> × set, where set 0 is the opaque sea,
    /// 1 the refraction (scene copy) set and 2 the underwater volume pass (M6). The second half are the same with DRY_ROOMS
    /// (M8 step 4). Of their own (D16): most frames have no dry room. All that over again for each of <see cref="SeaParts"/>, which
    /// only the first two sets have.
    /// </summary>
    private static readonly MyPixelShaders.Id[] pixelShaders = new MyPixelShaders.Id[2 * Plain * SeaParts.Kinds];
    private static readonly int[] state = new int[2 * Plain * SeaParts.Kinds];      // 0 not asked for, 1 on its way, 2 ready, 3 failed
    private const int Plain = ShadowVariants * 5;
    // The slowest shader takes one core 13 s; a start needs three of them.
    private static readonly SemaphoreSlim cores = new SemaphoreSlim(3);
    public const int ShadowVariants = 4;
    public const int VolumeSet = 2;
    /// <summary>M8 step 7: lights a ship's spray. Only asked for when there is some, and never with DRY_ROOMS.</summary>
    public const int SpraySet = 3;
    /// <summary>The sea's first step (SeaPlacePS.hlsl), as a permutation: it needs no shadows.</summary>
    public const int Place = 4 * ShadowVariants;
    /// <summary>The underwater pass once more, for the water before the game's glass alone (D23): it needs none either.</summary>
    public const int BeforeGlass = Place + 1;
    /// <summary>M8 step 6: lights the bubbles in a ship's water, which bring their shadows along. Only asked for when there are some.</summary>
    public const int Bubbles = BeforeGlass + 1;

    /// <summary>
    /// Low and Medium cap the shadow filter at the game's LOW gather (8 PCF taps), High at NORMAL (12 taps): the moving sea hides the
    /// difference, and the shadow lookup is one of the larger costs of the pass (M5).
    /// </summary>
    public static int Variant(bool refraction, WaterQuality preset)
    {
        int shadow = ShadowVariant();
        if (shadow > 1 && (preset == WaterQuality.Low || preset == WaterQuality.Medium))
            shadow = 1;
        else if (shadow > 2 && preset == WaterQuality.High)
            shadow = 2; // 12 taps with cascade blend, no distortion

        return shadow + (refraction ? ShadowVariants : 0);
    }

    // Same defines as the game's main-view shadow gather (MyShadowCascadesPostProcess.InitShaders).
    private static readonly ShaderMacro[][] PixelMacros =
    {
        new[] { new ShaderMacro("NO_SHADOWS", null) },
        new[] { new ShaderMacro("ENABLE_PCF", null), new ShaderMacro("PoissonSamplesNum", 8) },
        new[]
        {
            new ShaderMacro("ENABLE_PCF", null), new ShaderMacro("PoissonSamplesNum", 12),
            new ShaderMacro("HIGHER_CASCADE_PREFERENCE", null), new ShaderMacro("ENABLE_CASCADE_BLEND", null),
        },
        new[]
        {
            new ShaderMacro("ENABLE_PCF", null), new ShaderMacro("PoissonSamplesNum", 16),
            new ShaderMacro("HIGHER_CASCADE_PREFERENCE", null), new ShaderMacro("ENABLE_DISTORTION", null),
            new ShaderMacro("ENABLE_CASCADE_BLEND", null),
        },
    };

    /// <summary>The permutation matching the game's current shadow settings (as MyLightsRendering and the shadow gather pick).</summary>
    public static int ShadowVariant()
    {
        if (!MyRender11.Settings.EnableShadows || !MyRender11.DebugOverrides.Shadows ||
            MyRender11.Settings.User.ShadowQuality == MyShadowsQuality.DISABLED)
            return 0;
        switch (MyRender11.Settings.User.ShadowGPUQuality)
        {
            case MyRenderQualityEnum.LOW: return 1;
            case MyRenderQualityEnum.NORMAL: return 2;
            default: return 3;
        }
    }

    private static ShaderMacro[] MacrosOf(int variant, bool dry, int parts)
    {
        if (variant == Place)
            return dry ? new[] { new ShaderMacro("DRY_ROOMS", null) } : null;
        if (variant == Bubbles)
            return dry ? new[] { new ShaderMacro("NO_SHADOWS", null), new ShaderMacro("WATER_BUBBLES", null), new ShaderMacro("DRY_ROOMS", null) } : new[] { new ShaderMacro("NO_SHADOWS", null), new ShaderMacro("WATER_BUBBLES", null) };
        var macros = new List<ShaderMacro>(PixelMacros[variant == BeforeGlass ? 0 : variant % ShadowVariants]);
        int set = variant == BeforeGlass ? VolumeSet : variant / ShadowVariants;
        if (set == SpraySet)
            macros.Add(new ShaderMacro("WATER_SPRAY", null));
        else if (set >= 1)
            macros.Add(new ShaderMacro("WATER_REFRACTION", null));
        if (set == VolumeSet)
            macros.Add(new ShaderMacro("WATER_VOLUME", null));
        if (variant == BeforeGlass)
            macros.Add(new ShaderMacro("WATER_GLASS", null));
        if (set < VolumeSet && parts != SeaParts.Debug)
        {
            macros.Add(new ShaderMacro("NO_DEBUG", null));
            if ((parts & SeaParts.Ship) == 0)
                macros.Add(new ShaderMacro("NO_SHIP", null));
            else if ((parts & SeaParts.Falls) == 0)
                macros.Add(new ShaderMacro("NO_FALLS", null));
            if ((parts & SeaParts.Lamps) == 0)
                macros.Add(new ShaderMacro("NO_LAMPS", null));
        }
        if (dry)
            macros.Add(new ShaderMacro("DRY_ROOMS", null));
        if (dry && set < VolumeSet && (parts & (SeaParts.Flood | SeaParts.Debug)) == 0)
            macros.Add(new ShaderMacro("NO_FLOOD", null));
        return macros.ToArray();
    }

    /// <summary>The shader of a permutation that <see cref="Usable"/>, <see cref="Resolve"/> or <see cref="Ready"/> said is there.</summary>
    public static MyPixelShaders.Id Pixel(int variant, bool dry) => pixelShaders[Index(variant, dry, 0)];

    private static int Index(int variant, bool dry, int parts) => variant + (dry ? Plain : 0) + 2 * Plain * parts;

    /// <summary>
    /// The shader for a piece of the sea, for a variant whose plain one is there. While the one with these parts is on its way: one that has
    /// more, else one that has less.
    /// </summary>
    public static MyPixelShaders.Id Sea(int variant, bool dry, int parts)
    {
        if (parts != 0 && !Ready(variant, dry, parts))
        {
            int flood = parts & SeaParts.Flood, other = StandIn(variant, dry, parts & ~flood, flood);
            if (other < 0 && flood != 0)
                other = There(variant, dry, parts & ~flood) ? parts & ~flood : StandIn(variant, dry, parts & ~flood, 0);
            parts = Math.Max(other, 0);
        }
        return pixelShaders[Index(variant, dry, parts)];
    }

    private static int StandIn(int variant, bool dry, int parts, int flood)
    {
        bool falls = (parts & SeaParts.Falls) != 0;
        if (!falls && There(variant, dry, SeaParts.Both | flood))
            return SeaParts.Both | flood;
        if (There(variant, dry, SeaParts.Both | SeaParts.Falls | flood))
            return SeaParts.Both | SeaParts.Falls | flood;
        if (There(variant, dry, SeaParts.Debug))
            return SeaParts.Debug;
        return falls && There(variant, dry, SeaParts.Both | flood) ? SeaParts.Both | flood : -1;
    }

    private static bool There(int variant, bool dry, int parts) => Volatile.Read(ref state[Index(variant, dry, parts)]) == 2;

    /// <summary>Has the shaders of all parts made, so that the first lamp, ship or splash finds them there. Every frame.</summary>
    /// <param name="flooding">water stands in a room</param>
    public static void Prepare(int variant, bool dry, bool flooding)
    {
        for (int parts = 1; parts <= SeaParts.Both; parts++)
            Ready(variant, dry, parts);
        Ready(variant, dry, SeaParts.Both | SeaParts.Falls);        // the first splash is over before a shader is made
        if (dry)
            Ready(variant, true, SeaParts.Both | SeaParts.Falls | SeaParts.Flood);      // stands in for the others when a room is holed
        for (int parts = 0; flooding && parts <= SeaParts.Both; parts++)
            Ready(variant, true, parts | SeaParts.Flood);
    }

    /// <summary>
    /// Render thread, no waiting: true once the shader of this very permutation is there. The first call starts it on a thread
    /// of its own.
    /// </summary>
    public static bool Ready(int variant, bool dry, int parts = 0)
    {
        if (Volatile.Read(ref common) != 2)
            return false;
        int i = Index(variant, dry, parts);
        int now = Volatile.Read(ref state[i]);
        if (now != 0)
            return now == 2;
        state[i] = 1;
        Compile(i, variant, dry, parts);
        return false;
    }

    // Of its own: Ready runs every frame, and what a lambda captures is allocated where its method begins
    private static void Compile(int i, int variant, bool dry, int parts)
    {
        Start("shader " + i, () =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var macros = MacrosOf(variant, dry, parts);
                string flat = variant == Place ? placeFlat : pixelFlat;
                ShippedShaders.Offer(sourceDir, flat, MyShaderProfile.ps_5_0, macros);
                pixelShaders[i] = MyPixelShaders.Create(flat, macros);
                if (pixelShaders[i] == MyPixelShaders.Id.NULL)
                    throw new InvalidOperationException("no shader came back");
                Log.Info($"Shader {i} ({(variant == Place ? "place " : "")}{string.Join(" ", Array.ConvertAll(macros ?? new ShaderMacro[0], m => m.Name + (string.IsNullOrEmpty(m.Definition) ? "" : "=" + m.Definition)))}) ready in {watch.ElapsedMilliseconds} ms; so far {ShippedShaders.Counts}");
                Volatile.Write(ref state[i], 2);
            }
            catch (Exception e)
            {
                Volatile.Write(ref state[i], 3);
                Log.Error(e, $"Shader {i} did not compile" + (variant == Bubbles ? "; ships leave no bubbles under water" : variant == BeforeGlass ? "; windows look too dark from under water" : parts != 0 ? "; another stands in for it where a ship or a lamp is" : dry ? "; the sea shows inside watertight rooms" : ""));
            }
        });
    }

    /// <summary>
    /// The permutation to draw with now: this one, or while it is on its way another that is there and shows nearly the same
    /// (other shadow filter; for the opaque sea also the refracting one). -1: none. Never one with shadows in place of one
    /// without, whose shadow maps are not there.
    /// </summary>
    public static int Resolve(int variant)
    {
        if (Ready(variant, false))
            return variant;
        int shadow = variant % ShadowVariants, set = variant / ShadowVariants;
        for (int s = set; s <= Math.Max(set, 1); s++)
        for (int near = shadow == 0 ? 0 : ShadowVariants - 1; near >= 0; near--)
            if (Volatile.Read(ref state[near + s * ShadowVariants]) == 2)
                return near + s * ShadowVariants;
        return -1;
    }

    private static int common;                  // the sources and the vertex shaders: 0 not asked for, 1 on their way, 2 ready, 3 failed
    private static string sourceDir, pixelFlat, placeFlat;

    /// <summary>The sources or a shader without which there is no sea did not compile.</summary>
    public static bool Failed { get; private set; }

    /// <summary>
    /// Render thread, every frame, no waiting: true when the sea can be drawn with these settings, above and below water. The
    /// first call starts what is missing.
    /// </summary>
    public static bool Usable(WaterQualitySettings settings)
    {
        int now = Volatile.Read(ref common);
        if (now == 0)
        {
            common = 1;
            Start("sources", Prepare);
        }
        if (now != 2)
        {
            Failed = now == 3;
            return false;
        }
        int refracting = Variant(true, settings.Preset), surface = Variant(settings.Refraction, settings.Preset);
        int volume = refracting % ShadowVariants + VolumeSet * ShadowVariants;
        // All asked for at once, so that they compile side by side
        bool usable = (Resolve(surface) >= 0) & (Resolve(refracting) >= 0) & (Resolve(volume) >= 0) & Ready(Place, false);
        if (!usable)
            Failed = Broken(surface) || Broken(refracting) || Broken(volume) || Volatile.Read(ref state[Place]) == 3;
        return usable;
    }

    private static bool Broken(int variant) => Volatile.Read(ref state[variant]) == 3 && Resolve(variant) < 0;

    private static void Prepare()
    {
        try
        {
            sourceDir = SourceDirectory();
            pixelFlat = FlatFile("WaterPS.hlsl");
            placeFlat = FlatFile("SeaPlacePS.hlsl");
            string surface = FlatFile("WaterVS.hlsl"), volume = FlatFile("UnderwaterVS.hlsl");
            ShippedShaders.Offer(sourceDir, surface, MyShaderProfile.vs_5_0, null);
            VertexShader = MyVertexShaders.Create(surface);
            ShippedShaders.Offer(sourceDir, volume, MyShaderProfile.vs_5_0, null);
            VolumeVertexShader = MyVertexShaders.Create(volume);
            if (VertexShader == MyVertexShaders.Id.NULL || VolumeVertexShader == MyVertexShaders.Id.NULL)
                throw new InvalidOperationException("no vertex shader came back");
            try
            {
                string rooms = FlatFile("RoomLightVS.hlsl");
                ShippedShaders.Offer(sourceDir, rooms, MyShaderProfile.vs_5_0, null);
                RoomVertexShader = MyVertexShaders.Create(rooms);
            }
            catch (Exception e)
            {
                Log.Error(e, "No shader for the light in rooms; the sea shows inside them for this session");
            }
            Volatile.Write(ref common, 2);
        }
        catch (Exception e)
        {
            Volatile.Write(ref common, 3);
            Log.Error(e, "The shaders could not be prepared");
        }
    }

    internal static void Start(string name, Action work)
    {
        new Thread(() =>
        {
            cores.Wait();
            try { work(); }
            finally { cores.Release(); }
        }) { IsBackground = true, Name = "WaterModShader " + name }.Start();
    }

    public static string StorageDirectory => Path.Combine(MyFileSystem.UserDataPath, "Storage", Plugin.Name);

    /// <summary>Pulsar's asset folder if it holds the shaders, else the embedded copies extracted to storage.</summary>
    public static string SourceDirectory()
    {
        var assets = Plugin.AssetFolder;
        if (assets != null && File.Exists(Path.Combine(assets, "WaterVS.hlsl")))
            return assets;

        var dir = Path.Combine(StorageDirectory, "ShaderSources");
        Directory.CreateDirectory(dir);
        var asm = Assembly.GetExecutingAssembly();
        foreach (var file in Files)
        {
            using var stream = asm.GetManifestResourceStream("WaterModShader.Shaders." + file);
            if (stream == null)
                throw new FileNotFoundException("Shader not in the asset folder nor embedded: " + file);
            using var reader = new StreamReader(stream);
            File.WriteAllText(Path.Combine(dir, file), reader.ReadToEnd());
        }
        return dir;
    }

    /// <summary>One more shader file, flattened into the storage folder (M8). Any thread.</summary>
    public static string FlatFile(string file)
    {
        var flatDir = Path.Combine(StorageDirectory, "Shaders");
        Directory.CreateDirectory(flatDir);
        string flat = Path.Combine(flatDir, Path.GetFileNameWithoutExtension(file) + ".flat.hlsl");
        File.WriteAllText(flat, ShaderText.Flatten(Path.Combine(SourceDirectory(), file), MyShaderCompiler.ShadersPath));
        return flat;
    }
}
