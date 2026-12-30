using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ClientPlugin.Render;
using HarmonyLib;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8: leaves out the Water Mod's flat foam sprites at every ship with foam of its own: the simulated one and those with light water. All other
/// ships keep the mod's. The mod makes a sprite at a block that goes faster than 10 m/s, as an AnimatedBillboard with the
/// material JFoam, and fades it from its first colour within a second. A postfix on that constructor, patched by name each
/// session like ModSurfaceSuppression, makes both colours nothing. Not a patch on MyTransparentGeometry.AddBillboard: a
/// method that short may be inlined into the mod's code, past the patch. If this fails, the mod's wakes stay and it says so once.
/// </summary>
public static class ModWakeHiding
{
    private sealed class Place
    {
        public Vector3D Middle;
        public double Radius;
    }

    private const string HarmonyId = Plugin.Name + ".ModWakes";
    private const double Beyond = 10;           // m: a sprite of a large block reaches that far out of the hull
    // The render side says anew in each frame which ships it draws foam at, and for a moment of it none. A sprite made in that moment would show for a second
    private const int HoldTicks = 15;
    private static readonly Harmony harmony = new Harmony(HarmonyId);
    private static readonly MyStringId Foam = MyStringId.GetOrCompute("JFoam");

    private static MethodBase patched;
    private static FieldInfo billboardField;
    private static FieldInfo initialColorField;
    private static volatile Place[] hidden = new Place[0];      // the mod makes its wakes on worker threads: replaced, never changed
    private static readonly Place[] None = new Place[0];
    private static readonly List<Place> places = new List<Place>();
    private static readonly Dictionary<long, int> shownAt = new Dictionary<long, int>();       // ticks
    private static int tick;

    /// <summary>Game thread, every tick. shown: the sea is drawn with this ship's water and foam. others: the ships with light water, each if that is drawn.</summary>
    public static void Update(HullState ship, bool shown, HullState[] others)
    {
        places.Clear();
        tick++;
        if (patched != null)
        {
            if (ship != null)
                Add(ship, shown || Fleet.FoamAt(ship.GridId));
            foreach (var other in others)
                Add(other, Fleet.FoamAt(other.GridId));
            if (places.Count == 0)
                shownAt.Clear();
        }
        if (places.Count > 0 || hidden.Length > 0)
            hidden = places.Count == 0 ? None : places.ToArray();
    }

    private static void Add(HullState ship, bool shown)
    {
        if (shown)
            shownAt[ship.GridId] = tick;
        else if (!shownAt.TryGetValue(ship.GridId, out int at) || tick - at > HoldTicks)
            return;
        places.Add(Around(ship));
    }

    private static Place Around(HullState ship) => new Place
    {
        Middle = Vector3D.Transform((ship.Field.Min + ship.Field.Max) / 2, ship.World),
        Radius = (ship.Field.Max - ship.Field.Min).Length() / 2 + Beyond,
    };

    public static void Apply(Assembly modAssembly)
    {
        Remove();
        try
        {
            const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type type = modAssembly.GetTypes().FirstOrDefault(t => t.Name == "AnimatedBillboard" && t.FullName != null && t.FullName.StartsWith("Jakaria"));
            ConstructorInfo ctor = type?.GetConstructors(inst).FirstOrDefault(c =>
            {
                var p = c.GetParameters();
                return p.Length == 10 && p[0].ParameterType == typeof(MyStringId) && p[0].Name == "material";
            });
            billboardField = type?.GetField("Billboard", inst);
            initialColorField = type?.GetField("_initialColor", inst);
            if (ctor == null || billboardField == null || billboardField.FieldType != typeof(MyBillboard) ||
                initialColorField == null || initialColorField.FieldType != typeof(Vector4))
                throw new MissingMemberException("AnimatedBillboard's constructor, Billboard or _initialColor not found");
            harmony.Patch(ctor, postfix: new HarmonyMethod(typeof(ModWakeHiding), nameof(Postfix)));
            patched = ctor;
            Log.Info("Patched the Water Mod's AnimatedBillboard (its wake foam is left out at the ship with foam of its own)");
        }
        catch (Exception e)
        {
            Log.Warn("Could not patch the Water Mod's wake foam; it stays visible: " + e.Message);
        }
    }

    public static void Remove()
    {
        hidden = None;
        try
        {
            if (patched != null)
                harmony.Unpatch(patched, HarmonyPatchType.Postfix, HarmonyId);
        }
        catch (Exception e)
        {
            Log.Error(e, "Unpatching the mod's wake foam failed");
        }
        patched = null;
    }

    private static void Postfix(object __instance, MyStringId material)
    {
        Place[] all = hidden;
        if (all.Length == 0 || material != Foam)
            return;
        try
        {
            if (!(billboardField.GetValue(__instance) is MyBillboard b))
                return;
            Vector3D middle = (b.Position0 + b.Position2) / 2;
            foreach (var place in all)
            {
                if (Vector3D.DistanceSquared(middle, place.Middle) > place.Radius * place.Radius)
                    continue;
                b.Color = Vector4.Zero;
                initialColorField.SetValue(__instance, Vector4.Zero);
                return;
            }
        }
        catch
        {
            // the sprite stays as it is
        }
    }
}
