using System;
using VRage.Utils;

namespace ClientPlugin;

public static class Log
{
    private const string Prefix = "[WaterModShader] ";

    public static void Info(string msg)
    {
        try { MyLog.Default.WriteLineAndConsole(Prefix + msg); } catch { }
    }

    public static void Warn(string msg)
    {
        try { MyLog.Default.WriteLineAndConsole(Prefix + "WARNING: " + msg); } catch { }
    }

    public static void Error(Exception e, string msg)
    {
        try { MyLog.Default.WriteLineAndConsole(Prefix + "ERROR: " + msg + ": " + e); } catch { }
    }
}
