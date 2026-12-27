using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using SharpDX.Direct3D;
using VRage.Render11.Shader;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Compiled shaders that come with the plugin, in the folder Compiled beside the sources, written by
/// tools/compile_shaders.py. Before a shader is created its compiled form is put into the game's own shader cache, under the
/// key this player's game works out, so the game finds it instead of compiling. Without a fitting file (the game's headers
/// or our source changed) nothing happens, and the game compiles as ever. Any thread.
/// </summary>
public static class ShippedShaders
{
    private static int fromCache, fromFiles, toCompile;

    /// <summary>For the log and the tests: how the shaders asked for so far were found.</summary>
    public static string Counts => $"{fromCache} from the game's cache, {fromFiles} shipped, {toCompile} compiled";
    public static int ToCompile => toCompile;

    public static void Offer(string folder, string flatFile, MyShaderProfile profile, ShaderMacro[] macros)
    {
        try
        {
            macros ??= new ShaderMacro[0];
            string text = MyShaderCompiler.PreprocessShader(flatFile, macros, out _);
            if (text != null)
            {
                string hash = MyShaderCache.GetShaderHash(text, profile);
                if (MyShaderCache.TryFetch(text, profile, hash, out _))
                {
                    Interlocked.Increment(ref fromCache);
                    return;
                }
                string key = ShaderText.Key(File.ReadAllText(flatFile), MyShaderCompiler.ProfileToString(profile),
                    Array.ConvertAll(macros, m => m.Name + "=" + m.Definition));
                string file = Path.Combine(folder, "Compiled", key + ".bin");
                if (File.Exists(file))
                {
                    using var packed = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
                    using var code = new MemoryStream();
                    packed.CopyTo(code);
                    MyShaderCache.Store(text, profile, code.ToArray(), hash);
                    Interlocked.Increment(ref fromFiles);
                    return;
                }
            }
        }
        catch (Exception e)
        {
            Log.Warn($"A shipped shader could not be used, the game compiles it: {e.GetType().Name}: {e.Message}");
        }
        Interlocked.Increment(ref toCompile);
    }
}
