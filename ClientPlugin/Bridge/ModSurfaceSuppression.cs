using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using VRage.Game;
using VRage.Game.Components;
using VRage.Utils;
using VRageRender;

namespace ClientPlugin.Bridge;

/// <summary>
/// Hides the mod's sea on the planets the plugin draws (PLAN 5.2), leaving splashes,
/// bubbles and the rest alone. Primary: a prefix on the mod's WaterRenderComponent.Draw,
/// patched by name each session once the mod's assembly is known. Fallback, only if that
/// fails: a filter on MyTransparentGeometry.AddBillboards dropping the handled sea textures.
/// </summary>
public static class ModSurfaceSuppression
{
    private const string HarmonyId = Plugin.Name + ".ModSurface";
    private static readonly Harmony harmony = new Harmony(HarmonyId);

    private static MethodBase patchedDraw;
    private static MethodBase patchedAddBillboards;

    // Written by the game thread, read by the mod's (possibly parallel) draw code.
    private static volatile HashSet<long> handledIds = new HashSet<long>();
    private static volatile HashSet<MyStringId> handledMaterials = new HashSet<MyStringId>();

    private static readonly MyStringId FoamMaterial = MyStringId.GetOrCompute("JFoam");
    private static readonly MyStringId FoamLightMaterial = MyStringId.GetOrCompute("JFoamLight");

    public static bool Active => patchedDraw != null || patchedAddBillboards != null;

    public static void SetHandled(IEnumerable<WaterSnapshot> planets)
    {
        var ids = new HashSet<long>();
        var mats = new HashSet<MyStringId>();
        foreach (var p in planets)
        {
            ids.Add(p.PlanetId);
            if (p.Texture != null)
                mats.Add(MyStringId.GetOrCompute(p.Texture));
        }
        if (mats.Count > 0)
        {
            mats.Add(FoamMaterial);
            mats.Add(FoamLightMaterial);
        }
        handledIds = ids;
        handledMaterials = mats;
    }

    /// <summary>Patches the mod's draw for this session. Called once the mod's assembly is found.</summary>
    public static void Apply(Assembly modAssembly)
    {
        Remove();
        try
        {
            Type type = modAssembly.GetTypes().FirstOrDefault(t => t.Name == "WaterRenderComponent" && t.FullName != null && t.FullName.StartsWith("Jakaria"))
                        ?? modAssembly.GetTypes().FirstOrDefault(t => t.Name == "WaterRenderComponent");
            MethodInfo draw = type?.GetMethod("Draw", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            if (draw == null || !typeof(MyEntityComponentBase).IsAssignableFrom(type))
                throw new MissingMethodException("WaterRenderComponent.Draw() not found");

            harmony.Patch(draw, prefix: new HarmonyMethod(typeof(ModSurfaceSuppression), nameof(DrawPrefix)));
            patchedDraw = draw;
            Log.Info("Patched the Water Mod's WaterRenderComponent.Draw (sea hidden on handled planets)");
        }
        catch (Exception e)
        {
            Log.Warn("Could not patch WaterRenderComponent.Draw, using the billboard material filter instead: " + e.Message);
            ApplyFallback();
        }
    }

    private static void ApplyFallback()
    {
        try
        {
            MethodInfo add = typeof(MyTransparentGeometry).GetMethod(nameof(MyTransparentGeometry.AddBillboards),
                new[] { typeof(IEnumerable<MyBillboard>), typeof(bool) });
            harmony.Patch(add, prefix: new HarmonyMethod(typeof(ModSurfaceSuppression), nameof(AddBillboardsPrefix)));
            patchedAddBillboards = add;
            Log.Info("Patched MyTransparentGeometry.AddBillboards (fallback sea filter)");
        }
        catch (Exception e)
        {
            Log.Error(e, "Could not apply the billboard filter either; the mod's sea stays visible");
        }
    }

    public static void Remove()
    {
        try
        {
            if (patchedDraw != null)
                harmony.Unpatch(patchedDraw, HarmonyPatchType.Prefix, HarmonyId);
            if (patchedAddBillboards != null)
                harmony.Unpatch(patchedAddBillboards, HarmonyPatchType.Prefix, HarmonyId);
        }
        catch (Exception e)
        {
            Log.Error(e, "Unpatching the mod's sea suppression failed");
        }
        patchedDraw = null;
        patchedAddBillboards = null;
        handledIds = new HashSet<long>();
        handledMaterials = new HashSet<MyStringId>();
    }

    // Returning false skips the mod's sea for that planet.
    private static bool DrawPrefix(MyEntityComponentBase __instance)
    {
        try
        {
            var ids = handledIds;
            return ids.Count == 0 || __instance?.Entity == null || !ids.Contains(__instance.Entity.EntityId);
        }
        catch
        {
            return true;
        }
    }

    // Thread-safe: only replaces the argument with a filtered copy, never touches the caller's list.
    private static void AddBillboardsPrefix(ref IEnumerable<MyBillboard> billboards)
    {
        try
        {
            var mats = handledMaterials;
            if (mats.Count == 0 || billboards == null)
                return;
            billboards = billboards.Where(b => b == null || !mats.Contains(b.Material)).ToList();
        }
        catch
        {
            // Keep the original billboards.
        }
    }
}
