using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using HarmonyLib;
using SharpDX.Direct3D;
using VRage.Render11.Shader;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Compiled shaders that come with the plugin, in the folder Compiled beside the sources, written by
/// tools/compile_shaders.py. When the game looks for one of our shaders in its own cache and has none, it is handed the
/// shipped file, which then also goes into that cache. Without a fitting file (the game's headers or our source changed) the
/// game compiles as ever. Any thread.
/// </summary>
public static class ShippedShaders
{
    private static int fromCache, fromFiles, toCompile;

    /// <summary>The shipped file of the shader this thread creates next; "" when there is none; null: not one of ours.</summary>
    [ThreadStatic] private static string offered;

    /// <summary>For the log and the tests: how the shaders asked for so far were found.</summary>
    public static string Counts => $"{fromCache} from the game's cache, {fromFiles} shipped, {toCompile} compiled";
    public static int ToCompile => toCompile;

    /// <summary>Call right before creating the shader, on the same thread.</summary>
    public static void Offer(string folder, string flatFile, MyShaderProfile profile, ShaderMacro[] macros)
    {
        offered = "";
        try
        {
            string key = ShaderText.Key(File.ReadAllText(flatFile), MyShaderCompiler.ProfileToString(profile),
                Array.ConvertAll(macros ?? new ShaderMacro[0], m => m.Name + "=" + m.Definition));
            string file = Path.Combine(folder, "Compiled", key + ".bin");
            if (File.Exists(file))
                offered = file;
        }
        catch (Exception e)
        {
            Log.Warn($"A shipped shader could not be looked up, the game compiles it: {e.GetType().Name}: {e.Message}");
        }
    }

    // Here and not before the game's compile: only the game knows the text it looks up, and native Linux (LinuxCompat) makes
    // it another way than Windows.
    [HarmonyPatch(typeof(MyShaderCache), nameof(MyShaderCache.TryFetch),
        new[] { typeof(string), typeof(MyShaderProfile), typeof(string), typeof(byte[]) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out })]
    private static class TryFetchPatch
    {
        public static void Postfix(ref bool __result, string preprocessedSource, MyShaderProfile profile, string preprocessedSourceHash, ref byte[] cache)
        {
            string file = offered;
            if (file == null)
                return;
            offered = null;
            if (__result)
            {
                Interlocked.Increment(ref fromCache);
                return;
            }
            try
            {
                if (file != "")
                {
                    using var packed = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
                    using var code = new MemoryStream();
                    packed.CopyTo(code);
                    byte[] bytes = code.ToArray();
                    MyShaderCache.Store(preprocessedSource, profile, bytes, preprocessedSourceHash);
                    cache = bytes;
                    __result = true;
                    Interlocked.Increment(ref fromFiles);
                    return;
                }
            }
            catch (Exception e)
            {
                Log.Warn($"A shipped shader could not be used, the game compiles it: {e.GetType().Name}: {e.Message}");
            }
            Interlocked.Increment(ref toCompile);
        }
    }
}
