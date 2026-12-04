using System.Collections.Generic;
using System.Reflection;
using ClientPlugin.Render;
using HarmonyLib;
using Sandbox.Game.Entities;
using VRage.Game;
using VRage.Game.Components;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Patches;

/// <summary>
/// M7 fix: marks a spotlight block's or searchlight's DrawReflectorCone, so the grid-local beam billboard it adds can be
/// tinted for the water (<see cref="BeamTint"/>).
/// </summary>
[HarmonyPatch]
public static class ReflectorConePatch
{
    private static readonly string[] Types = { "Sandbox.Game.Components.MyRenderComponentReflectorLight", "SpaceEngineers.Game.Entities.MyRenderComponentSearchlight" };

    private static MethodBase Find(string type)
    {
        var t = AccessTools.TypeByName(type);
        return t == null ? null : AccessTools.Method(t, "DrawReflectorCone");
    }

    private static bool Prepare()
    {
        bool any = false;
        foreach (string type in Types)
        {
            if (Find(type) != null)
                any = true;
            else
                Log.Info($"{type}.DrawReflectorCone not found; its beams are not tinted under water");
        }
        return any;
    }

    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (string type in Types)
        {
            var method = Find(type);
            if (method != null)
                yield return method;
        }
    }

    public static void Prefix(MyEntityComponentBase __instance)
    {
        if (__instance.Entity is MyCubeBlock block && block.CubeGrid != null)
            BeamTint.BeginBlock(block.CubeGrid.WorldMatrix);
    }

    public static void Finalizer() => BeamTint.EndBlock();
}

/// <summary>M7 fix: the beam billboard of spotlight blocks and searchlights (grid-local).</summary>
[HarmonyPatch]
public static class LocalLineBillboardPatch
{
    private static MethodBase TargetMethod() => AccessTools.Method(typeof(MyTransparentGeometry), nameof(MyTransparentGeometry.AddLocalLineBillboard));

    private static bool Prepare()
    {
        if (TargetMethod() != null)
            return true;
        Log.Info("MyTransparentGeometry.AddLocalLineBillboard not found; block beams are not tinted under water");
        return false;
    }

    public static void Prefix(ref Vector4 color, Vector3D origin, Vector3 directionNormalized, float length)
    {
        BeamTint.TintLocalLine(ref color, origin, directionNormalized, length);
    }
}

/// <summary>M7 fix: the character's headlamp beams (world-space line billboards). The short overload forwards here.</summary>
[HarmonyPatch]
public static class LineBillboardPatch
{
    private static MethodBase TargetMethod() => AccessTools.Method(typeof(MyTransparentGeometry), nameof(MyTransparentGeometry.AddLineBillboard),
        new[] { typeof(MyStringId), typeof(Vector4), typeof(Vector3D), typeof(uint), typeof(MatrixD).MakeByRefType(), typeof(Vector3), typeof(float),
            typeof(float), typeof(MyBillboard.BlendTypeEnum), typeof(int), typeof(float), typeof(List<MyBillboard>) });

    private static bool Prepare()
    {
        if (TargetMethod() != null)
            return true;
        Log.Info("MyTransparentGeometry.AddLineBillboard(..., ref MatrixD, ...) not found; headlamp beams are not tinted under water");
        return false;
    }

    public static void Prefix(MyStringId material, ref Vector4 color, Vector3D origin, Vector3 directionNormalized, float length)
    {
        BeamTint.TintWorldLine(material, ref color, origin, directionNormalized, length);
    }
}
