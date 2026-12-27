using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ClientPlugin.Render;

/// <summary>
/// A shader's whole source as one text, and the name under which its compiled form ships (<see cref="ShippedShaders"/>).
/// Knows nothing of the game, so that tools/fluidbox, which compiles what ships, uses this very code.
/// </summary>
public static class ShaderText
{
    private const string Mark = "//> ";         // our own remarks in the text: not part of its name

    private static readonly Regex IncludeRegex = new Regex(
        @"^\s*#\s*include\s+(?:<(?<angled>[^>]+)>|""(?<quoted>[^""]+)"")\s*$",
        RegexOptions.Compiled);

    /// <summary>The file with all includes put in, each once: the file's own folder first for quoted ones, then the game's shaders.</summary>
    public static string Flatten(string path, string gameShaders)
    {
        var output = new StringBuilder(256 * 1024);
        Append(Path.GetFullPath(path), gameShaders, output, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return output.ToString();
    }

    private static void Append(string path, string gameShaders, StringBuilder output, HashSet<string> included)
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
            else if (File.Exists(Path.Combine(gameShaders, name)))
                resolved = Path.GetFullPath(Path.Combine(gameShaders, name));

            if (resolved == null)
            {
                output.AppendLine(line);
                continue;
            }
            if (!included.Add(resolved))
                continue;

            output.AppendLine(Mark + "begin " + name);
            Append(resolved, gameShaders, output, included);
            output.AppendLine(Mark + "end " + name);
        }
    }

    /// <summary>
    /// The name of a shader's compiled form: a hash of its source (the game's own headers included, as this player has them),
    /// profile and macros ("NAME=value" or "NAME"). Another source is another name, so an old file is never used. Line ends
    /// and the order of the macros do not count.
    /// </summary>
    public static string Key(string flat, string profile, IEnumerable<string> macros)
    {
        var names = new List<string>();
        foreach (var macro in macros)
            names.Add(macro.EndsWith("=") ? macro.Substring(0, macro.Length - 1) : macro);
        names.Sort(StringComparer.Ordinal);
        var text = new StringBuilder(flat.Length + 200);
        text.Append("1\n").Append(profile).Append('\n').Append(string.Join(";", names)).Append('\n');
        using (var lines = new StringReader(flat))
            for (string line; (line = lines.ReadLine()) != null;)
                if (!line.StartsWith(Mark, StringComparison.Ordinal))
                    text.Append(line.TrimEnd()).Append('\n');
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())), 0, 16).Replace("-", "");
    }
}
