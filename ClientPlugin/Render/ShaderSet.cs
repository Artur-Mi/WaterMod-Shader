using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using VRage.FileSystem;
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
    private static readonly string[] Files = { "WaterCommon.hlsli", "WaveNoise.hlsli", "WaterVS.hlsl", "WaterPS.hlsl" };

    private static readonly Regex IncludeRegex = new Regex(
        @"^\s*#\s*include\s+(?:<(?<angled>[^>]+)>|""(?<quoted>[^""]+)"")\s*$",
        RegexOptions.Compiled);

    public static MyVertexShaders.Id VertexShader = MyVertexShaders.Id.NULL;
    public static MyPixelShaders.Id PixelShader = MyPixelShaders.Id.NULL;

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

        VertexShader = MyVertexShaders.Create(vsFlat);
        PixelShader = MyPixelShaders.Create(psFlat);
        ok = VertexShader != MyVertexShaders.Id.NULL && PixelShader != MyPixelShaders.Id.NULL;

        if (ok)
            Log.Info($"Shaders compiled from {sourceDir} in {(DateTime.UtcNow - started).TotalMilliseconds:F0} ms");
        else
            Log.Warn($"Shader compilation failed (vs {VertexShader != MyVertexShaders.Id.NULL}, ps {PixelShader != MyPixelShaders.Id.NULL}); see the game log above for compiler errors");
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
