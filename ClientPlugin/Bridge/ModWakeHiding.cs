using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8: hides the Water Mod's flat foam wake sprites behind moving grids on the seas the plugin draws, where the dynamic
/// waves draw the wakes. The mod makes each wake an AnimatedBillboard with the JFoam material, added to the scene in its
/// constructor and faded from its initial colour over 60 ticks. A postfix on that constructor, patched by name each
/// session like ModSurfaceSuppression, sets the colour and the initial colour to zero, so the sprite fades from nothing.
/// Not a patch on MyTransparentGeometry.AddBillboard: that two-line method can be inlined into the mod's code, which
/// would skip the patch. A failure leaves the mod's wakes visible and logs once.
/// </summary>
public static class ModWakeHiding
{
    private const string HarmonyId = Plugin.Name + ".ModWakes";
    private static readonly Harmony harmony = new Harmony(HarmonyId);
    private static readonly MyStringId Foam = MyStringId.GetOrCompute("JFoam");

    private static MethodBase patched;
    private static FieldInfo billboardField;
    private static FieldInfo initialColorField;

    /// <summary>Set by the game thread every tick: hide the wakes the mod makes from now on.</summary>
    public static volatile bool Hide;

    public static void Apply(Assembly modAssembly)
    {
        Remove();
        try
        {
            const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type type = modAssembly.GetTypes().FirstOrDefault(t => t.Name == "AnimatedBillboard" && t.FullName != null && t.FullName.StartsWith("Jakaria"))
                        ?? modAssembly.GetTypes().FirstOrDefault(t => t.Name == "AnimatedBillboard");
            ConstructorInfo ctor = type?.GetConstructors(inst).FirstOrDefault(c =>
            {
                var p = c.GetParameters();
                return p.Length == 10 && p[0].ParameterType == typeof(MyStringId) && p[0].Name == "material";
            });
            billboardField = type?.GetField("Billboard", inst);
            initialColorField = type?.GetField("_initialColor", inst);
            if (ctor == null || billboardField == null || billboardField.FieldType != typeof(MyBillboard) ||
                initialColorField == null || initialColorField.FieldType != typeof(Vector4))
                throw new MissingMemberException("AnimatedBillboard's wake constructor, Billboard or _initialColor not found");

            harmony.Patch(ctor, postfix: new HarmonyMethod(typeof(ModWakeHiding), nameof(Postfix)));
            patched = ctor;
            Log.Info("Patched the Water Mod's AnimatedBillboard (its grid wakes are hidden while Dynamic waves draws them)");
        }
        catch (Exception e)
        {
            Log.Warn("Could not patch the Water Mod's wake sprites; they stay visible: " + e.Message);
        }
    }

    public static void Remove()
    {
        try
        {
            if (patched != null)
                harmony.Unpatch(patched, HarmonyPatchType.Postfix, HarmonyId);
        }
        catch (Exception e)
        {
            Log.Error(e, "Unpatching the mod's wake sprites failed");
        }
        patched = null;
    }

    // The mod creates wakes from its grid physics update, possibly on worker threads: this reads a flag and writes only
    // the new object's own fields.
    private static void Postfix(object __instance, MyStringId material)
    {
        try
        {
            if (!Hide || material != Foam)
                return;
            if (billboardField.GetValue(__instance) is MyBillboard billboard)
                billboard.Color = Vector4.Zero;
            initialColorField.SetValue(__instance, Vector4.Zero);
        }
        catch
        {
            // leave the wake as it is
        }
    }
}
