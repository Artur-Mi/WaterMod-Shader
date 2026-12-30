// What every script of the tests can use in the game (SeMcp class_body). The plugin and the Water Mod are reached by name:
// after a rename these throw and say which.
const BindingFlags BF = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
static string N(double v) { return v.ToString("0.###", Inv); }
static object Get(object o, string name) { return Member(o.GetType(), o, name); }
static object Member(Type type, object o, string name)
{
    for (var t = type; t != null; t = t.BaseType)
    {
        var f = t.GetField(name, BF); if (f != null) return f.GetValue(o);
        var p = t.GetProperty(name, BF); if (p != null) return p.GetValue(o);
    }
    throw new Exception(type.Name + " has no member " + name + ": renamed?");
}
static void Set(object o, string name, object value)
{
    var p = o.GetType().GetProperty(name, BF); if (p != null && p.CanWrite) { p.SetValue(o, value); return; }
    var f = o.GetType().GetField(name, BF); if (f == null) throw new Exception(o.GetType().Name + " has no member " + name + ": renamed?");
    f.SetValue(o, value);
}
static object Call(object o, string name, params object[] args)
{
    var m = o.GetType().GetMethods(BF).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == args.Length); if (m == null) throw new Exception(o.GetType().Name + " has no method " + name + ": renamed?");
    try { return m.Invoke(o, args); } catch (TargetInvocationException e) { throw new Exception(name + ": " + e.InnerException); }
}

// ---- the plugin. Other plugins have a ClientPlugin namespace too, so it is found by a type that only this one has. The newest
// copy counts: Pulsar may have compiled it more than once
static Assembly PluginAssembly { get { return AppDomain.CurrentDomain.GetAssemblies().LastOrDefault(a => !a.IsDynamic && a.GetType("ClientPlugin.Render.WaterRenderer") != null); } }
static Type Of(string type) { var a = PluginAssembly; if (a == null) throw new Exception("the Water Mod Shader plugin is not loaded in this game"); return a.GetType("ClientPlugin." + type, true); }
static object Static(string type, string name) { return Member(Of(type), null, name); }
static object Settings { get { return Static("Config", "Current"); } }
// "Name=value;Name=value", in memory only: the plugin writes its file when its settings dialog closes, not on a change
static void Configure(string pairs)
{
    foreach (var pair in pairs.Split(';').Where(x => x != ""))
    {
        var at = pair.IndexOf('='); var p = Settings.GetType().GetProperty(pair.Substring(0, at)); if (p == null) throw new Exception("no setting " + pair);
        var text = pair.Substring(at + 1);
        p.SetValue(Settings, p.PropertyType.IsEnum ? Enum.Parse(p.PropertyType, text) : Convert.ChangeType(text, p.PropertyType, Inv));
    }
}
static readonly string[] Plain = { "Boolean", "Single", "Int32" };
static string Configured() { return string.Join(";", Settings.GetType().GetProperties().Where(p => p.CanWrite && p.CanRead && (p.PropertyType.IsEnum || Plain.Contains(p.PropertyType.Name))).Select(p => p.Name + "=" + Convert.ToString(p.GetValue(Settings), Inv))); }

// ---- the Water Mod
static object WaterApi
{
    get
    {
        foreach (var c in (IEnumerable)Get(Get(MySession.Static, "m_sessionComponents"), "Values"))
            if (c.GetType().FullName == "Jakaria.Session") foreach (var part in ((IDictionary)Get(c, "_sessionComponents")).Values) if (part.GetType().Name == "WaterAPIComponent") return part;
        throw new Exception("the Water Mod is not running in this world");
    }
}
static object Sea { get { foreach (var c in Arena.Components) if (c.GetType().Name == "WaterComponent") return c; return null; } }

// ---- the test place: an earth-like planet that is never saved. Frame: origin on the calm sea, y up, x along the test boat
const string ArenaName = "WaterShaderArena";
static MyPlanet Arena { get { return MyEntities.GetEntities().OfType<MyPlanet>().FirstOrDefault(p => !p.MarkedForClose && p.StorageName != null && p.StorageName.StartsWith(ArenaName)) ?? throw new Exception("the test planet is not in the world"); } }
static MatrixD Place(string which) { var at = AppDomain.CurrentDomain.GetData("wms-" + which); if (at == null) throw new Exception("no place called " + which + " was found on the test planet"); return (MatrixD)at; }
static Vector3D At(string which, Vector3D p) { return Vector3D.Transform(p, Place(which)); }
// Height of the ground over the calm sea (m) in a direction from the planet's middle
static double Ground(Vector3D dir)
{
    var c = Arena.PositionComp.GetPosition(); var q = c + dir * Arena.AverageRadius; var g = Arena.GetClosestSurfacePointGlobal(ref q); return (g - c).Length() - (double)Get(Sea, "Radius");
}
static void Look(string which, Vector3D eye, Vector3D target)
{
    MySession.Static.SetCameraController(MyCameraControllerEnum.SpectatorFixed, null, At(which, eye)); MySpectatorCameraController.Static.SetTarget(At(which, target), Place(which).Up);
}
static void Sun(string which, Vector3D dir)
{
    var sun = Vector3D.Normalize(Vector3D.TransformNormal(dir, Place(which))); MySector.SunProperties.SunDirectionNormalized = sun; MySector.SunProperties.BaseSunDirectionNormalized = sun;
}
static MyObjectBuilder_CubeBlock Block(string type, string subtype, int x, int y, int z, Base6Directions.Direction forward = Base6Directions.Direction.Forward, Base6Directions.Direction up = Base6Directions.Direction.Up)
{
    var b = (MyObjectBuilder_CubeBlock)MyObjectBuilderSerializer.CreateNewObject(MyObjectBuilderType.Parse("MyObjectBuilder_" + type), subtype);
    b.Min = new SerializableVector3I(x, y, z); b.BlockOrientation = new SerializableBlockOrientation(forward, up); b.Owner = b.BuiltBy = MySession.Static.LocalPlayerId; return b;
}
// The middle of the ship that sinks, m from the middle of its first block
static Vector3D Mid { get { return (Vector3D?)AppDomain.CurrentDomain.GetData("wms-mid") ?? new Vector3D(12.5, 5, 5); } }
static MyCubeGrid Boat { get { return MyEntities.GetEntities().OfType<MyCubeGrid>().FirstOrDefault(g => !g.MarkedForClose && g.DisplayName == "WaterShader boat"); } }
static MyCubeGrid[] Boats { get { return MyEntities.GetEntities().OfType<MyCubeGrid>().Where(g => !g.MarkedForClose && g.DisplayName != null && g.DisplayName.StartsWith("WaterShader boat")).OrderBy(g => g.DisplayName).ToArray(); } }
// A ship's water without the simulation (Render/LightShip.cs), if it has some; and which water it has: simulated, light or none
static object LightWater(MyCubeGrid g) { return ((Array)Static("Render.Fleet", "ships")).Cast<object>().FirstOrDefault(s => (long)Get(s, "GridId") == g.EntityId); }
static string WaterOf(MyCubeGrid g)
{
    for (int i = 0; i < 10; i++)          // for a moment of each frame the render side has not said yet
    {
        var first = Static("Bridge.HullShape", "Current"); if (first != null && (long)Get(first, "GridId") == g.EntityId && (bool)Static("Render.HullFluid", "patchShown")) return "simulated";
        var its = LightWater(g); if (its != null && (bool)Get(its, "Waves") && (bool)Static("Render.Fleet", "Shown")) return "light";
        System.Threading.Thread.Sleep(2);
    }
    return "none";
}
static bool ShipWaterFailed { get { return (bool)Static("Render.HullFluid", "Failed") || (bool)Static("Render.Fleet", "Failed") || (bool)Static("Bridge.HullShape", "failed") || (bool)Static("Bridge.HullShape", "othersFailed"); } }
// Drives a grid round a circle through the place's origin, rolling, pitching and heaving: set each tick, whatever the physics say
[MySessionComponentDescriptor(MyUpdateOrder.BeforeSimulation)]
class Driver : MySessionComponentBase
{
    public MyCubeGrid Grid; public MatrixD Place; public Vector3D Middle; public double Speed, Radius, Wild = 1; public Vector3D? Eye, Target; public double Way; public bool Real; double t;
    // The game tells session components apart by name and priority: a driver of an earlier scene would keep this one out
    public Driver() { int n = ((int?)AppDomain.CurrentDomain.GetData("wms-drivers") ?? 0) + 1; AppDomain.CurrentDomain.SetData("wms-drivers", n); typeof(MySessionComponentBase).GetField("Priority").SetValue(this, n); }
    // Eye, Target: a camera that goes along, in the boat's level frame. Real: a ship, no station: for the game, too, she goes that fast
    public override void UpdateBeforeSimulation()
    {
        if (Grid == null || Grid.MarkedForClose) { Grid = null; return; }
        t += 1 / 60.0; Way += Speed / 60 * Math.Min(1, t / 2); double a = Way / Radius, wild = Wild * Math.Min(1, t / 4);
        // Round with the planet: on a flat circle of 300 m the boat hung 1.5 m too high at its far side, out of the water
        var level = MatrixD.CreateRotationY(-a) * MatrixD.CreateTranslation(Radius * Math.Sin(a), 0, Radius * (1 - Math.Cos(a))) * Place;
        var middle = Arena.PositionComp.GetPosition(); var up = Vector3D.Normalize(level.Translation - middle);
        level = MatrixD.CreateWorld(middle + up * (Place.Translation - middle).Length(), Vector3D.Normalize(Vector3D.Reject(level.Forward, up)), up);
        Grid.PositionComp.SetWorldMatrix(MatrixD.CreateTranslation(-Middle) * MatrixD.CreateRotationX(0.10 * wild * Math.Sin(1.1 * t)) * MatrixD.CreateRotationZ(0.05 * wild * Math.Sin(0.8 * t))
            * MatrixD.CreateTranslation(0, 0.4 * wild * Math.Sin(0.9 * t), 0) * level);
        if (Real && Grid.Physics != null) { Grid.Physics.LinearVelocity = (Vector3)(level.Right * (Speed * Math.Min(1, t / 2))); Grid.Physics.AngularVelocity = Vector3.Zero; }      // she lies along the place's x
        if (Eye == null || Target == null) return;
        MySession.Static.SetCameraController(MyCameraControllerEnum.SpectatorFixed, null, Vector3D.Transform(Eye.Value, level));
        MySpectatorCameraController.Static.SetTarget(Vector3D.Transform(Target.Value, level), Place.Up);
    }
}
// What the Water Mod leaves out: it lifts a sealed room as a whole, and not at all from the moment one of its blocks is gone. This gives a holed room the
// same lift (the mod's 0.35 of its volume) for the part of it that is under the sea and not flooded yet, by the plugin's own count of the water in it
[MySessionComponentDescriptor(MyUpdateOrder.BeforeSimulation)]
class Flooder : MySessionComponentBase
{
    public MyCubeGrid Grid; public Vector3I[][] Holds; public double[] Wet = { 0, 0 }; public bool[] Seen = { false, false }, Full = { false, false }; public double Wall, Lift; int tick;
    readonly double[] level = { -99, -99 }; Vector3D up = Vector3D.Up;
    public Flooder() { int n = ((int?)AppDomain.CurrentDomain.GetData("wms-drivers") ?? 0) + 1; AppDomain.CurrentDomain.SetData("wms-drivers", n); typeof(MySessionComponentBase).GetField("Priority").SetValue(this, n); }
    public override void UpdateBeforeSimulation()
    {
        if (Grid == null || Grid.MarkedForClose || Grid.Physics == null) return;
        var middle = Arena.PositionComp.GetPosition(); double radius = (double)Get(Sea, "Radius"), size = Grid.GridSize; var its = Get(Sea, "Settings");
        if (tick++ % 10 == 0)
        {
            var there = new[] { false, false };
            foreach (var g in (Array)Static("Bridge.DryRooms", "Current")) if ((long)Get(g, "GridId") == Grid.EntityId)
            {
                var flood = Get(Get(g, "Volume"), "Flood"); if (flood == null) continue; up = (Vector3)Get(flood, "Up");
                foreach (var r in (Array)Get(flood, "Rooms"))
                {
                    var low = (Vector3)Get(r, "Low"); var high = (Vector3)Get(r, "High");
                    for (int h = 0; h < 2; h++)     // ahead of the bulkhead, behind it, or both: an explosion may take that, too
                    {
                        if (h == 0 ? high.X < Wall + size : low.X > Wall - size) continue;
                        there[h] = Seen[h] = true; Full[h] |= (bool)Get(r, "Done"); level[h] = Convert.ToDouble(Get(r, "Level"));
                    }
                }
            }
            for (int h = 0; h < 2; h++) if (Seen[h] && !there[h]) Full[h] = true;       // full, it counts as the sea
        }
        Lift = 0; var at = Vector3D.Zero;
        for (int h = 0; h < Holds.Length; h++)
        {
            Wet[h] = 0;
            if (Grid.IsRoomAtPositionAirtight(Holds[h][Holds[h].Length / 2])) continue;       // the mod's
            foreach (var c in Holds[h])
            {
                var p = Vector3D.Transform((Vector3D)c * size, Grid.WorldMatrix); double under = MathHelper.Clamp((radius - (p - middle).Length()) / size + 0.5, 0, 1);
                double wet = Full[h] ? 1 : Seen[h] ? MathHelper.Clamp((level[h] - Vector3D.Dot((Vector3D)c * size, up)) / size + 0.5, 0, 1) : 0;
                Wet[h] += wet / Holds[h].Length; double lift = Math.Max(under - wet, 0) * size * size * size * 0.35; Lift += lift; at += p * lift;
            }
        }
        if (Lift < 0.1) return;
        double density = Convert.ToDouble(Get(Get(its, "Material"), "Density")) * Convert.ToDouble(Get(its, "Buoyancy"));
        Grid.Physics.AddForce(MyPhysicsForceType.APPLY_WORLD_FORCE, (Vector3)(-Grid.Physics.Gravity * (float)(Lift * density)), at / Lift, null);
    }
}
// A camera that goes with the test ship and keeps every second picture or so, named by the game's tick. Dives: it goes down after her once she is under.
// Diver: 3 m under water beside her from when the sea closes over her, looking up at what lies on it, until the end
// Takes a picture every other tick from where the camera is, and counts the Water Mod's own puffs meanwhile. Eyes: from the head of the player's character
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
class Shooter : MySessionComponentBase
{
    public string Folder; public bool Eyes; public int Taken, Puffs, Most, Live; int last; long drawn;
    static readonly PropertyInfo Frame = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("VRageRender.MyCommon")).First(t => t != null).GetProperty("FrameCounter", BF);
    public Shooter() { int n = ((int?)AppDomain.CurrentDomain.GetData("wms-drivers") ?? 0) + 1; AppDomain.CurrentDomain.SetData("wms-drivers", n); typeof(MySessionComponentBase).GetField("Priority").SetValue(this, n); }
    public override void UpdateAfterSimulation()
    {
        if (Folder == null) return;
        Puffs = Math.Max(Puffs, MyParticlesManager.Effects.Count(e => e.GetName() == "WaterSplashSmall"));
        Most = Math.Max(Most, (int)Static("Render.Splashes", "count")); Live = Math.Max(Live, ((System.Collections.ICollection)Static("Bridge.SplashWatch", "live")).Count);
        if (Eyes)
        {
            // Looking a little down and ahead, as one does who falls
            var c = MySession.Static.LocalCharacter.PositionComp.GetPosition(); var up = Vector3D.Normalize(c - Arena.PositionComp.GetPosition()); var ahead = Vector3D.Normalize(Vector3D.Reject(Place("sea").Forward, up));
            MySession.Static.SetCameraController(MyCameraControllerEnum.SpectatorFixed, null, c + up * 1.65 + ahead * 0.25); MySpectatorCameraController.Static.SetTarget(c + up * 1.2 + ahead * 3, up);
        }
        int now = MySession.Static.GameplayFrameCounter; long frame = (long)Frame.GetValue(null);
        if (Folder == "" || now - last < 2 || frame < drawn + 2) return;
        VRageRender.MyRenderProxy.TakeScreenshot(new Vector2(0.8f), Folder + "/" + now + ".jpg", false, true, false); last = now; drawn = frame; Taken++;
    }
}
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
class Filmer : MySessionComponentBase
{
    public MyCubeGrid Grid; public string Folder; public bool Dives, Diver; public int Taken; public double Top;
    public Vector3D Size; public double Spot;       // of a large ship (m), and where along her it looks as long as her deck is dry
    static readonly PropertyInfo Frame = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("VRageRender.MyCommon")).First(t => t != null).GetProperty("FrameCounter", BF);
    int ticks, last, down; long drawn; bool notes = true; double low = 6, far = 27, aim = -1; Vector3D? at; Vector3D ahead;
    public Filmer() { int n = ((int?)AppDomain.CurrentDomain.GetData("wms-drivers") ?? 0) + 1; AppDomain.CurrentDomain.SetData("wms-drivers", n); typeof(MySessionComponentBase).GetField("Priority").SetValue(this, n); }
    public override void UpdateAfterSimulation()
    {
        if (Folder == null || Grid == null || Grid.MarkedForClose) return;
        var middle = Arena.PositionComp.GetPosition(); double radius = (double)Get(Sea, "Radius"); var m = Grid.WorldMatrix;
        var p = Vector3D.Transform(Mid, m) - middle; var up = Vector3D.Normalize(p); double height = p.Length() - radius;
        if (at == null) { at = up * radius; ahead = Vector3D.Normalize(Vector3D.Reject(m.Right, up)); }
        var corners = new Vector3D[8]; ((BoundingBoxD)Grid.PositionComp.LocalAABB).GetCorners(corners); Top = corners.Max(c => (Vector3D.Transform(c, m) - middle).Length()) - radius;
        if (Size.X > 0) Along(middle, radius, m, up, height);
        else if (Diver) Beside(middle, radius, m, up);
        else
        {
        double under = Dives ? MathHelper.Clamp((2 - Top) / 5, 0, 1) : 0; under *= under * (3 - 2 * under);
        // Softly: she rolls and pitches, the camera does not
        at = at.Value + (up * radius - at.Value) * 0.02; low += (MathHelper.Lerp(6, Top - 4, under) - low) * 0.025; far += (MathHelper.Lerp(27, 21, under) - far) * 0.02;
        aim += (MathHelper.Lerp(Math.Max(height, -2), height + 2, under) - aim) * 0.03;
        double turn = 0.15 - 0.00012 * ticks++; var level = Vector3D.Normalize(Vector3D.Reject(ahead, up)); var side = Vector3D.Cross(level, up);
        MySession.Static.SetCameraController(MyCameraControllerEnum.SpectatorFixed, null, middle + at.Value + up * low - (side * Math.Cos(turn) + level * Math.Sin(turn)) * far);
        MySpectatorCameraController.Static.SetTarget(middle + at.Value + up * aim, up);
        }
        if (Folder != "" && notes) try { Note(height); } catch (Exception e) { notes = false; System.IO.File.WriteAllText(Folder + "/steps-stopped.txt", e.ToString()); }      // only a record: it must not end the scene
        int now = MySession.Static.GameplayFrameCounter; long frame = (long)Frame.GetValue(null);
        if (Folder == "" || now - last < 2 || frame < drawn + 2) return;      // no folder: only to be watched
        VRageRender.MyRenderProxy.TakeScreenshot(new Vector2(0.8f), Folder + "/" + now + ".jpg", false, true, false); last = now; drawn = frame; Taken++;
    }
    void Beside(Vector3D middle, double radius, MatrixD m, Vector3D up)
    {
        if (down > 0 || (bool)Static("Render.HullFluid", "sinking")) down++;
        double under = MathHelper.Clamp(down / 150.0, 0, 1); under *= under * (3 - 2 * under);
        if (Top > -2) at = at.Value + (up * radius - at.Value) * 0.02;      // then where she went down
        var level = Vector3D.Normalize(Vector3D.Reject(ahead, up)); var side = Vector3D.Cross(level, up); double turn = 0.15 - 0.0004 * ticks++;
        MySession.Static.SetCameraController(MyCameraControllerEnum.SpectatorFixed, null, middle + at.Value + up * MathHelper.Lerp(6, -3, under) - (side * Math.Cos(turn) + level * Math.Sin(turn)) * MathHelper.Lerp(27, 17, under));
        MySpectatorCameraController.Static.SetTarget(middle + at.Value + up * MathHelper.Lerp(-1, 0.5, under), up);
    }
    // A large ship: from near where the sea meets her deck (rooms burst only for an eye within 60 m). While that closes over her, for 8 s out of 16 from where all of her is seen
    void Along(Vector3D middle, double radius, MatrixD m, Vector3D up, double height)
    {
        Func<double, Vector3D> deck = x => Vector3D.Transform(new Vector3D(x - 1.25, Size.Y - 1.25, Size.Z / 2 - 1.25), m) - middle;
        double bow = deck(Size.X).Length() - radius, stern = deck(0).Length() - radius;
        if (bow < 0 != stern < 0) Spot = Size.X * stern / (stern - bow);
        far = ticks++ == 0 ? Spot : far + (Spot - far) * 0.02;
        var q = Vector3D.Normalize(deck(far)); var level = Vector3D.Normalize(Vector3D.Reject(ahead, up)); var side = Vector3D.Cross(level, up);
        aim += (Math.Max(height, -6) - aim) * 0.03; low = (bool)Static("Render.HullFluid", "sinking") ? low + 1 : 0;
        bool all = low % 960 >= 480; at = at.Value + (up * radius - at.Value) * 0.05;
        MySession.Static.SetCameraController(MyCameraControllerEnum.SpectatorFixed, null, middle + (all ? at.Value + up * 28 - side * 105 + level * 25 : q * radius + up * 13 - side * 36 + level * 24));
        MySpectatorCameraController.Static.SetTarget(middle + (all ? at.Value + up * aim : q * radius + up - level * 6), up);
    }
    // steps.csv beside the pictures: what the simulation was told at every tick. Its water boiled up once without a reason that was found (filmsinking, 2026-12-29)
    void Note(double height)
    {
        string file = Folder + "/steps.csv"; Func<object, string> n = o => Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture);
        if (!System.IO.File.Exists(file)) System.IO.File.WriteAllText(file, "tick;height;bow speed;turning;room;sinking;calm;level;box down;step s;steps owed;hull at 0;hull spin;box move;room steps\n");
        var burst = Static("Bridge.DryRooms", "Burst"); var box = Static("Render.HullFluid", "box"); var h = Get(box, "H");
        System.IO.File.AppendAllText(file, string.Join(";", new[] { MySession.Static.GameplayFrameCounter, height, Grid.Physics == null ? 0 : (object)Grid.Physics.GetVelocityAtPoint(Vector3D.Transform(new Vector3D(Size.X > 0 ? Size.X : 26, 5, 5), Grid.WorldMatrix)).Length(),
            Grid.Physics == null ? 0 : (object)Grid.Physics.AngularVelocity.Length(), burst == null ? -1 : Get(burst, "Number"), Static("Render.HullFluid", "sinking"), burst == null ? -1 : Get(burst, "Calm"), burst == null ? "" : Get(burst, "Level"),
            Get(box, "sunk"), Get(Static("Render.HullFluid", "k"), "Dt"), Static("Render.HullFluid", "halves"), Get(h, "HullAt0"), Get(h, "HullSpin"), Get(h, "BoxMove"), Static("Render.HullFluid", "roomSteps") }.Select(n)) + "\n");
    }
}
