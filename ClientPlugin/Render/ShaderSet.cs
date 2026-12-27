using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using VRage.FileSystem;
using SharpDX.Direct3D;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Finds the shader sources (Pulsar asset folder, or the copies embedded in the assembly),
/// flattens their includes and compiles them through the game's shader registries, which
/// cache the bytecode and recompile after device resets. Flattening avoids the include
/// handler callback, which the Linux build's D3D compiler never receives.
/// </summary>
public static class ShaderSet
{
    private static readonly string[] Files = { "WaterCommon.hlsli", "WaveNoise.hlsli", "WaterLights.hlsli", "WaterVS.hlsl", "WaterPS.hlsl", "UnderwaterVS.hlsl", "HullFluidCS.hlsl", "HullField.hlsli", "DryRooms.hlsli" };

    private static readonly Regex IncludeRegex = new Regex(
        @"^\s*#\s*include\s+(?:<(?<angled>[^>]+)>|""(?<quoted>[^""]+)"")\s*$",
        RegexOptions.Compiled);

    public static MyVertexShaders.Id VertexShader = MyVertexShaders.Id.NULL;
    /// <summary>Full-screen triangle for the underwater volume pass (M6).</summary>
    public static MyVertexShaders.Id VolumeVertexShader = MyVertexShaders.Id.NULL;
    /// <summary>
    /// Pixel shader per permutation: shadow variant + <see cref="ShadowVariants"/> × set, where set 0 is the opaque sea,
    /// 1 the refraction (scene copy) set and 2 the underwater volume pass (M6).
    /// </summary>
    public static readonly MyPixelShaders.Id[] PixelShaders = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Repeat(MyPixelShaders.Id.NULL, ShadowVariants * 3));
    /// <summary>
    /// M8 step 4: the same permutations with DRY_ROOMS. Of their own (D16): a shader that can drop a pixel costs the GPU its
    /// early depth test, and most frames have no dry room. Compiled when first needed, see <see cref="DryReady"/>.
    /// </summary>
    public static readonly MyPixelShaders.Id[] DryPixelShaders = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Repeat(MyPixelShaders.Id.NULL, ShadowVariants * 3));
    private static readonly int[] dryState = new int[ShadowVariants * 3];      // 0 not asked for, 1 on its way, 2 ready, 3 failed
    private static readonly object dryLock = new object();
    public const int ShadowVariants = 4;
    public const int VolumeSet = 2;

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

    private static ShaderMacro[] MacrosOf(int variant, bool dry)
    {
        var macros = new List<ShaderMacro>(PixelMacros[variant % ShadowVariants]);
        int set = variant / ShadowVariants;
        if (set >= 1)
            macros.Add(new ShaderMacro("WATER_REFRACTION", null));
        if (set == VolumeSet)
            macros.Add(new ShaderMacro("WATER_VOLUME", null));
        if (dry)
            macros.Add(new ShaderMacro("DRY_ROOMS", null));
        return macros.ToArray();
    }

    /// <summary>
    /// Render thread, no waiting: true once the DRY_ROOMS shader of this permutation is there. The first call starts its
    /// compile on a thread of its own; until then the plain one draws.
    /// </summary>
    public static bool DryReady(int variant)
    {
        int state = System.Threading.Volatile.Read(ref dryState[variant]);
        if (state != 0)
            return state == 2;
        dryState[variant] = 1;
        new System.Threading.Thread(() =>
        {
            try
            {
                lock (dryLock)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    DryPixelShaders[variant] = MyPixelShaders.Create(Path.Combine(StorageDirectory, "Shaders", "WaterPS.flat.hlsl"), MacrosOf(variant, true));
                    if (DryPixelShaders[variant] == MyPixelShaders.Id.NULL)
                        throw new InvalidOperationException("no shader came back");
                    Log.Info($"Dry rooms: shader {variant} ready in {watch.ElapsedMilliseconds} ms");
                }
                System.Threading.Volatile.Write(ref dryState[variant], 2);
            }
            catch (Exception e)
            {
                System.Threading.Volatile.Write(ref dryState[variant], 3);
                Log.Error(e, "Dry rooms: a shader did not compile; the sea shows inside watertight rooms");
            }
        }) { IsBackground = true, Name = "WaterModShader dry rooms" }.Start();
        return false;
    }

    private static bool attempted;
    private static bool ok;

    public static string StorageDirectory => Path.Combine(MyFileSystem.UserDataPath, "Storage", Plugin.Name);

    /// <summary>Compiles once per process (render thread). Returns false if compiling failed.</summary>
    public static bool Ensure()
    {
        if (attempted)
            return ok;
        attempted = true;

        string sourceDir = SourceDirectory();
        var flatDir = Path.Combine(StorageDirectory, "Shaders");
        Directory.CreateDirectory(flatDir);

        var started = DateTime.UtcNow;
        string vsFlat = Path.Combine(flatDir, "WaterVS.flat.hlsl");
        string psFlat = Path.Combine(flatDir, "WaterPS.flat.hlsl");
        Flatten(Path.Combine(sourceDir, "WaterVS.hlsl"), vsFlat);
        Flatten(Path.Combine(sourceDir, "WaterPS.hlsl"), psFlat);
        string volumeVsFlat = Path.Combine(flatDir, "UnderwaterVS.flat.hlsl");
        Flatten(Path.Combine(sourceDir, "UnderwaterVS.hlsl"), volumeVsFlat);

        VertexShader = MyVertexShaders.Create(vsFlat);
        VolumeVertexShader = MyVertexShaders.Create(volumeVsFlat);
        ok = VertexShader != MyVertexShaders.Id.NULL && VolumeVertexShader != MyVertexShaders.Id.NULL;
        for (int i = 0; i < PixelShaders.Length; i++)
        {
            PixelShaders[i] = MyPixelShaders.Create(psFlat, MacrosOf(i, false));
            ok &= PixelShaders[i] != MyPixelShaders.Id.NULL;
        }

        if (ok)
            Log.Info($"Shaders compiled from {sourceDir} in {(DateTime.UtcNow - started).TotalMilliseconds:F0} ms");
        else
            Log.Warn($"Shader compilation failed (vs {VertexShader != MyVertexShaders.Id.NULL}, ps {string.Join(",", Array.ConvertAll(PixelShaders, p => p != MyPixelShaders.Id.NULL))}); see the game log above for compiler errors");
        return ok;
    }

    /// <summary>Pulsar's asset folder if it holds the shaders, else the embedded copies extracted to storage.</summary>
    private static string SourceDirectory()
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
        Flatten(Path.Combine(SourceDirectory(), file), flat);
        return flat;
    }

    private static void Flatten(string sourcePath, string targetPath)
    {
        var output = new StringBuilder(16 * 1024);
        AppendFlattened(Path.GetFullPath(sourcePath), output, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        File.WriteAllText(targetPath, output.ToString());
    }

    private static void AppendFlattened(string path, StringBuilder output, HashSet<string> included)
    {
        var directory = Path.GetDirectoryName(path);
        foreach (var line in File.ReadLines(path))
        {
            var match = IncludeRegex.Match(line);
            if (!match.Success)
            {
                output.AppendLine(line);
                continue;
            }

            bool quoted = match.Groups["quoted"].Success;
            var name = (quoted ? match.Groups["quoted"].Value : match.Groups["angled"].Value)
                .Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);

            string resolved = null;
            if (quoted && File.Exists(Path.Combine(directory, name)))
                resolved = Path.GetFullPath(Path.Combine(directory, name));
            else if (File.Exists(Path.Combine(MyShaderCompiler.ShadersPath, name)))
                resolved = Path.GetFullPath(Path.Combine(MyShaderCompiler.ShadersPath, name));

            if (resolved == null)
            {
                output.AppendLine(line);
                continue;
            }
            if (!included.Add(resolved))
                continue;

            output.AppendLine($"// [{Plugin.Name}] begin {name}");
            AppendFlattened(resolved, output, included);
            output.AppendLine($"// [{Plugin.Name}] end {name}");
        }
    }
}
