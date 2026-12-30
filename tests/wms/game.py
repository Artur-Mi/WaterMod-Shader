"""Plays one scene in the test world: sets camera, sun and settings, waits for the plugin to draw, measures and takes pictures."""
import io
import json
import os
import re
import shutil
import time
from pathlib import Path

from .semcp import GameError

OUT = Path(__file__).resolve().parents[1] / "out"

# Remembers the settings once, so that every scene starts from what the player has
SETUP = """
if (AppDomain.CurrentDomain.GetData("wms-settings") == null) AppDomain.CurrentDomain.SetData("wms-settings", Configured());
Configure((string)AppDomain.CurrentDomain.GetData("wms-settings")); Configure("Enabled=true;DebugView=None;CostSweep=false;DebugDraw=false;GpuTiming=true"); Configure($settings$);
foreach (var boat in Boats) { boat.Close(); yield return null; }
Look($place$, $eye$, $target$); Sun($place$, $sun$);
MySession.Static.LocalCharacter.PositionComp.SetPosition(At($place$, $eye$ + new Vector3D(0, 400, 0)));       // out of the picture
MyHud.MinimalHud = true;
"""

BOAT = """
var grid = (MyObjectBuilder_CubeGrid)MyObjectBuilderSerializer.CreateNewObject(typeof(MyObjectBuilder_CubeGrid));
grid.GridSizeEnum = MyCubeSize.Large; grid.IsStatic = true; grid.DisplayName = "WaterShader boat"; grid.PersistentFlags = MyPersistentEntityFlags2.InScene;
for (int x = 0; x < 8; x++) for (int y = 0; y < 2; y++) for (int z = 0; z < 3; z++) if (y == 0 || z != 1 || x == 0 || x == 7) grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", x, y, z));
grid.CubeBlocks.Add(Block("BatteryBlock", "LargeBlockBatteryBlock", 3, 1, 1)); ((MyObjectBuilder_BatteryBlock)grid.CubeBlocks.Last()).CurrentStoredPower = 1;
// M8 step 3: a pointed bow, its lower row sloped underneath too: slopes both ways at the waterline
for (int y = 0; y < 2; y++) for (int z = 0; z < 3; z++) if ($pointed$)
    grid.CubeBlocks.Add(z == 1 && y == 1 ? Block("CubeBlock", "LargeBlockArmorBlock", 8, y, z) : Block("CubeBlock", "LargeBlockArmorSlope", 8, y, z, Base6Directions.Direction.Left,
        z == 0 ? Base6Directions.Direction.Forward : z == 2 ? Base6Directions.Direction.Backward : Base6Directions.Direction.Down));
for (int z = 0; z < 3; z += 2) if (!$pointed$) grid.CubeBlocks.Add(Block("ReflectorLight", "LargeBlockFrontLight", 8, 1, z, Base6Directions.Direction.Right));
var place = Place($place$); grid.PositionAndOrientation = new MyPositionAndOrientation(At($place$, new Vector3D(-8.75, -0.25, -2.5)), place.Forward, place.Up);
if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null) throw new Exception("the game did not make the boat");
for (int i = 0; i < 60; i++) yield return null;
"""

DRIVE = """
var driver = new Driver { Grid = Boat, Place = Place($place$), Middle = new Vector3D(8.75, 0.25, 2.5), Speed = 8, Radius = 20 };
MySession.Static.RegisterComponent(driver, MyUpdateOrder.BeforeSimulation, 0); yield return null;
"""

SHAPE = """
var hull = Static("Bridge.HullShape", "Current");
Console.Write(string.Join("|", "steps=" + Static("Render.HullFluid", "step"), "hull_failed=" + (((bool)Static("Render.HullFluid", "Failed")) || (bool)Static("Bridge.HullShape", "failed")), "ship=" + (hull == null ? "" : "" + Get(hull, "GridId")), "boat=" + (Boat == null ? "" : "" + Boat.EntityId)));
"""

CRUISE = """
var driver = new Driver { Grid = Boat, Place = Place($place$), Middle = new Vector3D(8.75, 0.25, 2.5), Speed = 10, Radius = 150, Wild = 0, Eye = $eye$, Target = $target$ };
MySession.Static.RegisterComponent(driver, MyUpdateOrder.BeforeSimulation, 0); AppDomain.CurrentDomain.SetData("wms-driver", driver); yield return null;
"""

ALONG = """
// Each script is an assembly of its own, so the Driver of an earlier one is another type here
var driver = AppDomain.CurrentDomain.GetData("wms-driver"); driver.GetType().GetField("Eye").SetValue(driver, $eye$); driver.GetType().GetField("Target").SetValue(driver, $target$); for (int i = 0; i < 30; i++) yield return null;
"""

WAVES = """
var its = Boat == null ? null : LightWater(Boat);
Console.Write(string.Join("|", "shown=" + (Boat == null ? Static("Render.HullFluid", "patchShown") : WaterOf(Boat) != "none"), "strength=" + N(its != null ? (float)Get(its, "strength") : (float)Static("Render.HullFluid", "strength")), "hull_failed=" + ShipWaterFailed));
"""

WATER_TIME = """
// How much time the hull's water goes through in 5 s of the game: 1 is right, less makes a thin band of foam out of a bow wave
var its = LightWater(Boat); Func<string, object> of = name => its != null && WaterOf(Boat) != "simulated" ? Get(its, name) : Static("Render.HullFluid", name);
double water = 0; int first = (int)of("step"), last = first; var from = MySession.Static.GameplayFrameCounter;
while (MySession.Static.GameplayFrameCounter - from < 300) { yield return null; int now = (int)of("step"); water += (now - last) * (double)(float)Get(of("k"), "Dt"); last = now; }
Console.Write("water_time=" + N(water * 60 / (MySession.Static.GameplayFrameCounter - from)) + "|steps_a_second=" + N((last - first) * 60.0 / (MySession.Static.GameplayFrameCounter - from)));
"""

AIM = """
Look($place$, $eye$, $target$); yield return null; yield return null; yield return null;
"""

# An open boat of small blocks, 12 x 4.5 m: a floor, sides three blocks high and a rail of half blocks. Or the first grid of a file (WMS_BOAT)
WAKE = """
// The mod's own wake foam at this boat and 500 m from it, made as the mod makes it but never drawn
var type = ((Assembly)Static("Bridge.WaterModBridge", "ModAssembly")).GetTypes().First(t => t.Name == "AnimatedBillboard" && t.FullName.StartsWith("Jakaria"));
Func<Vector3D, double> seen = at =>
{
    var quad = new MyQuadD { Point0 = at, Point1 = at + Vector3D.Right, Point2 = at + Vector3D.Right + Vector3D.Up, Point3 = at + Vector3D.Up };
    var made = Activator.CreateInstance(type, MyStringId.GetOrCompute("JFoam"), Vector2.One, Vector2.Zero, quad, Vector3D.Zero, 60, true, false, Vector4.One, 1f);
    return ((VRageRender.MyBillboard)Get(made, "Billboard")).Color.W + ((Vector4)Get(made, "_initialColor")).W;
};
var middle = Boat.PositionComp.WorldAABB.Center;
Console.Write("wake_here=" + N((float)seen(middle)) + "|wake_far=" + N((float)seen(middle + Boat.WorldMatrix.Right * 500)));
"""

OPEN_BOAT = """
MyObjectBuilder_CubeGrid grid = null; var file = $file$;       // its text: a script may not open files
if (file != "") { grid = MyAPIGateway.Utilities.SerializeFromXML<MyObjectBuilder_CubeGrid>(file); MyEntities.RemapObjectBuilder(grid); }
else
{
    grid = (MyObjectBuilder_CubeGrid)MyObjectBuilderSerializer.CreateNewObject(typeof(MyObjectBuilder_CubeGrid)); grid.GridSizeEnum = MyCubeSize.Small;
    for (int x = 0; x < 24; x++) for (int y = 0; y < 5; y++) for (int z = 0; z < 9; z++)
        if (y == 0 || x == 0 || x == 23 || z == 0 || z == 8) grid.CubeBlocks.Add(Block("CubeBlock", y == 4 ? "HalfArmorBlock" : "SmallBlockArmorBlock", x, y, z));
}
grid.IsStatic = true; grid.DisplayName = "WaterShader boat"; grid.PersistentFlags = MyPersistentEntityFlags2.InScene; grid.LinearVelocity = grid.AngularVelocity = new SerializableVector3();
double size = grid.GridSizeEnum == MyCubeSize.Small ? 0.5 : 2.5; var lo = new Vector3D(1e9); var hi = -lo;
foreach (var b in grid.CubeBlocks) { var p = new Vector3D(b.Min.X, b.Min.Y, b.Min.Z) * size; lo = Vector3D.Min(lo, p); hi = Vector3D.Max(hi, p); }
var middle = (lo + hi) / 2; middle.Y = $sea$; AppDomain.CurrentDomain.SetData("wms-middle", middle);
var place = Place($place$); grid.PositionAndOrientation = new MyPositionAndOrientation(At($place$, -middle), place.Forward, place.Up);
if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null) throw new Exception("the game did not make the boat");
for (int i = 0; i < 240; i++) yield return null;
"""

SINK = """
var middle = (Vector3D)AppDomain.CurrentDomain.GetData("wms-middle"); middle.Y = $sea$; AppDomain.CurrentDomain.SetData("wms-middle", middle);
var at = Boat.WorldMatrix; at.Translation = At($place$, -middle); Boat.PositionComp.SetWorldMatrix(at); for (int i = 0; i < 240; i++) yield return null;
"""

SAIL = """
var driver = new Driver { Grid = Boat, Place = Place($place$), Middle = (Vector3D)AppDomain.CurrentDomain.GetData("wms-middle"), Speed = $speed$, Radius = 150, Wild = 0.4, Eye = $eye$, Target = $target$ };
MySession.Static.RegisterComponent(driver, MyUpdateOrder.BeforeSimulation, 0); AppDomain.CurrentDomain.SetData("wms-driver", driver); yield return null;
"""

HOLD = """
var middle = (Vector3D)AppDomain.CurrentDomain.GetData("wms-middle"); string text = "volume=none|cells=0|hold=False|cell=0";
foreach (var g in (Array)Static("Bridge.DryRooms", "Current")) if ((long)Get(g, "GridId") == Boat.EntityId)
{
    var v = Get(g, "Volume"); int n = 0; foreach (var b in (byte[])Get(v, "Data")) if (b >> 4 == 1) n++;      // the high half: 1 dry, 2 and more a flooding room (DryVolume.Data)
    text = "volume=" + Get(v, "Size") + "|cells=" + n + "|hold=" + Call(v, "IsDry", (Vector3)middle) + "|cell=" + Get(v, "Cell");
}
var hull = Static("Bridge.HullShape", "Current"); text += "|speed=" + N(hull == null ? 0 : ((Vector3)Get(hull, "Velocity")).Length());
Console.Write(text + "|dry_failed=" + ((bool)Static("Bridge.DryRooms", "Failed") || (bool)Static("Render.DryWater", "failed")));
"""

# M8 step 4: 5 x 5 x 5 blocks of steel, hollow, its middle on the calm sea; ahead (+x) a window of 3 x 3 blocks, a door at -z. No air vent
ROOM = """
var grid = (MyObjectBuilder_CubeGrid)MyObjectBuilderSerializer.CreateNewObject(typeof(MyObjectBuilder_CubeGrid));
grid.GridSizeEnum = MyCubeSize.Large; grid.IsStatic = true; grid.DisplayName = "WaterShader boat"; grid.PersistentFlags = MyPersistentEntityFlags2.InScene;
for (int x = 0; x < 5; x++) for (int y = 0; y < 5; y++) for (int z = 0; z < 5; z++)
{
    bool window = x == 4 && y % 4 != 0 && z % 4 != 0, door = x == 2 && y == 1 && z == 0;
    if ((x % 4 == 0 || y % 4 == 0 || z % 4 == 0) && !window && !door) grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", x, y, z));
}
// Its clear side to the room and the dark one to the sea, as people build it. Until 2026-12-28 it stood the other way round
grid.CubeBlocks.Add(Block("CubeBlock", "Window3x3Flat", 4, 1, 1, Base6Directions.Direction.Backward, Base6Directions.Direction.Up));
grid.CubeBlocks.Add(Block("Door", "", 2, 1, 0));
grid.CubeBlocks.Add(Block("InteriorLight", "SmallLight", 1, 3, 2, Base6Directions.Direction.Down, Base6Directions.Direction.Forward));
grid.CubeBlocks.Add(Block("BatteryBlock", "LargeBlockBatteryBlock", 1, 1, 3)); ((MyObjectBuilder_BatteryBlock)grid.CubeBlocks.Last()).CurrentStoredPower = 1;
var place = Place($place$); grid.PositionAndOrientation = new MyPositionAndOrientation(At($place$, new Vector3D(-5, -5, -5)), place.Forward, place.Up);
if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null) throw new Exception("the game did not make the room");
for (int i = 0; i < 120; i++) yield return null;
"""

SETTLE = """
Sun("ship", $sun$); MySession.Static.LocalCharacter.PositionComp.SetPosition(At("ship", new Vector3D(0, 400, 0))); for (int i = 0; i < 30; i++) yield return null;
"""

# M8 step 7b: an open hull of steel, 5 x 5 blocks and 4 high, with a window of 3 x 3 blocks at each end, dark side out. It gets a place of its own,
# "hull": out from the beach, over the first ground that is deep enough
HULL_WINDOWS = """
var shore = Place("shore"); var c = Arena.PositionComp.GetPosition(); var radius = (double)Get(Sea, "Radius"); double ground = 0; bool found = false;
for (double z = 20; z < 1500 && !found; z += 5)
{
    var up = Vector3D.Normalize(At("shore", new Vector3D(0, 0, z)) - c); ground = Ground(up);
    if (ground > -11) continue;
    AppDomain.CurrentDomain.SetData("wms-hull", MatrixD.CreateWorld(c + up * radius, Vector3D.Normalize(Vector3D.Reject(shore.Forward, up)), up)); found = true;
}
if (!found) throw new Exception("no ground 11 m under the sea off the test beach");
var grid = (MyObjectBuilder_CubeGrid)MyObjectBuilderSerializer.CreateNewObject(typeof(MyObjectBuilder_CubeGrid));
grid.GridSizeEnum = MyCubeSize.Large; grid.IsStatic = true; grid.DisplayName = "WaterShader boat"; grid.PersistentFlags = MyPersistentEntityFlags2.InScene;
for (int x = 0; x < 5; x++) for (int y = 0; y < 4; y++) for (int z = 0; z < 5; z++)
    if ((x % 4 == 0 || y == 0 || z % 4 == 0) && !(x % 4 == 0 && y != 0 && z % 4 != 0)) grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", x, y, z));
grid.CubeBlocks.Add(Block("CubeBlock", "Window3x3Flat", 4, 1, 1, Base6Directions.Direction.Backward, Base6Directions.Direction.Up));
grid.CubeBlocks.Add(Block("CubeBlock", "Window3x3Flat", 0, 1, 1, Base6Directions.Direction.Forward, Base6Directions.Direction.Up));
var place = Place("hull"); grid.PositionAndOrientation = new MyPositionAndOrientation(At("hull", new Vector3D(-5, -5, -5)), place.Forward, place.Up);
if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null) throw new Exception("the game did not make the boat");
AppDomain.CurrentDomain.SetData("wms-middle", new Vector3D(5, 5, 5));
for (int i = 0; i < 240; i++) yield return null;
Console.Write(N(ground) + " " + Boat.BlocksCount);
"""

# A ship that hangs in the air: a hull of 20 x 7.5 m, wings and a tower. "ship" is where it hangs: point number $spot$ of 40000 all over the planet
# (two with a bottom of old grass, where no trees grow), 0: off the beach over 14 m of water, -1: the deep sea
SHIP = """
foreach (var boat in Boats) { boat.Close(); yield return null; }
var from = Place("shore"); var c = Arena.PositionComp.GetPosition(); var radius = (double)Get(Sea, "Radius"); double ground = 0; int spot = $spot$; bool found = spot != 0;
if (spot < 0) AppDomain.CurrentDomain.SetData("wms-ship", Place("sea"));
if (spot > 0)
{
    double y = 1 - 2 * (spot + 0.5) / 40000, r = Math.Sqrt(1 - y * y), a = spot * 2.399963229728653; var up = new Vector3D(Math.Cos(a) * r, y, Math.Sin(a) * r); ground = Ground(up);
    AppDomain.CurrentDomain.SetData("wms-ship", MatrixD.CreateWorld(c + up * radius, Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(up)), up));
}
for (double z = 10; z < 1500 && !found; z += 3)
{
    var up = Vector3D.Normalize(At("shore", new Vector3D(0, 0, z)) - c); ground = Ground(up);
    if (ground > -14) continue;
    AppDomain.CurrentDomain.SetData("wms-ship", MatrixD.CreateWorld(c + up * radius, Vector3D.Normalize(Vector3D.Reject(from.Forward, up)), up)); found = true;
}
if (!found) throw new Exception("no ground 14 m deep under the sea off the test beach");
var grid = (MyObjectBuilder_CubeGrid)MyObjectBuilderSerializer.CreateNewObject(typeof(MyObjectBuilder_CubeGrid));
grid.GridSizeEnum = MyCubeSize.Large; grid.IsStatic = true; grid.DisplayName = "WaterShader boat"; grid.PersistentFlags = MyPersistentEntityFlags2.InScene;
for (int x = 0; x < 8; x++) for (int y = 0; y < 2; y++) for (int z = 0; z < 3; z++) grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", x, y, z));
for (int x = 3; x < 5; x++) for (int z = -3; z < 6; z++) if (z < 0 || z > 2) grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", x, 0, z));
for (int y = 2; y < 4; y++) grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", 5, y, 1));
var place = Place("ship"); grid.PositionAndOrientation = new MyPositionAndOrientation(At("ship", new Vector3D(-8.75, $height$, -2.5)), place.Forward, place.Up);
if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null) throw new Exception("the game did not make the ship");
for (int i = 0; i < 90; i++) yield return null;
Console.Write(N(ground));
"""

# One of the two steps for shadows under the sea, off and on again as if it had failed. SeaShade: then the water has the surface's own shadow.
# SeabedShade: then the one on the seabed has a hard, still edge
SHADE = """
var part = "Render." + $part$; Of(part).GetField("failed", BF).SetValue(null, !$on$); for (int i = 0; i < 20; i++) yield return null;
Console.Write(Static(part, "state") + " " + Static(part, "failed"));
"""

# The tint of glass under the sea, off and on again as if it had failed
TINT = """
Of("Render.GlassMap").GetField("failed", BF).SetValue(null, !$on$); yield return null; yield return null; yield return null;
Console.Write(Static("Render.GlassMap", "state") + " " + Static("Render.GlassMap", "failed"));
"""

# What the flooding rooms of the test room hold: how many, m3 of water, of how many, how high it stands over the grid's middle, tight again
# A film of the ship (Filmer, helpers.cs), from now on until FILMED
FILMER = """
var filmer = new Filmer { Grid = Boat, Folder = $folder$, Dives = $dives$, Diver = $diver$, Size = $size$, Spot = $spot$ }; MySession.Static.RegisterComponent(filmer, MyUpdateOrder.AfterSimulation, 0); AppDomain.CurrentDomain.SetData("wms-filmer", filmer);
"""

FILMED = """
var f = AppDomain.CurrentDomain.GetData("wms-filmer"); Set(f, "Folder", null); for (int i = 0; i < 60; i++) yield return null; Console.Write(Get(f, "Taken"));
"""

FOAM = """
Console.Write((bool)Static("Render.HullFluid", "foamShown") ? N(((Vector4)Get(Get(Static("Render.HullFluid", "box"), "H"), "FoamParams")).X) : "0");
"""

# Lets something fall into the sea: "rock", "block" (a large one of steel), "person" (the player's character) or "hail" (24 rocks at once). The person is held up there
# for so many ticks first
DROP = """
var place = Place("sea"); var at = At("sea", $at$); string kind = $kind$; double high = $height$;
if (kind == "person")
{
    var c = MySession.Static.LocalCharacter; if (c.JetpackComp != null) c.JetpackComp.TurnOnJetpack(false);
    for (int i = 0; i < $hold$; i++) { c.PositionComp.SetPosition(at + place.Up * high); if (c.Physics != null) c.Physics.LinearVelocity = Vector3.Zero; yield return null; }
}
else if (kind == "block")
{
    var grid = (MyObjectBuilder_CubeGrid)MyObjectBuilderSerializer.CreateNewObject(typeof(MyObjectBuilder_CubeGrid)); grid.GridSizeEnum = MyCubeSize.Large; grid.DisplayName = "WaterShader wreckage"; grid.PersistentFlags = MyPersistentEntityFlags2.InScene;
    grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", 0, 0, 0)); grid.PositionAndOrientation = new MyPositionAndOrientation(at + place.Up * high, Vector3D.Normalize(place.Forward + place.Up * 0.4), Vector3D.Normalize(place.Up - place.Forward * 0.4));
    if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null) throw new Exception("the game did not make the wreckage");
}
else for (int i = 0; i < (kind == "hail" ? 24 : 1); i++)
{
    var aside = kind == "hail" ? place.Right * (i * 7.3 % 24 - 8) + place.Forward * (i * 4.1 % 16 - 8) + place.Up * (i * 1.1 % 14) : Vector3D.Zero;
    MyFloatingObjects.Spawn(new MyPhysicalInventoryItem((VRage.MyFixedPoint)(kind == "hail" ? 200 + 40 * i : 1500), new MyObjectBuilder_Ore { SubtypeName = "Stone" }), at + place.Up * high + aside, place.Forward, place.Up);
}
yield return null;
"""

SHOOT = """
var shooter = new Shooter { Folder = $folder$, Eyes = $eyes$ }; MySession.Static.RegisterComponent(shooter, MyUpdateOrder.AfterSimulation, 0); AppDomain.CurrentDomain.SetData("wms-shooter", shooter);
"""

SHOT = """
var f = AppDomain.CurrentDomain.GetData("wms-shooter"); Set(f, "Folder", null); for (int i = 0; i < 60; i++) yield return null;
Console.Write(string.Join("|", "taken=" + Get(f, "Taken"), "puffs=" + Get(f, "Puffs"), "drawn=" + Get(f, "Most"), "live=" + Get(f, "Live")));
"""

SPLASHES = """
Console.Write(string.Join("|", "made=" + Static("Bridge.SplashWatch", "number"), "state=" + Static("Render.Splashes", "state"), "failed=" + ((bool)Static("Bridge.SplashWatch", "failed") || (bool)Static("Render.Splashes", "failed") || (bool)Static("Render.HullSpray", "failed") || (bool)Static("Render.HullBubbles", "failed"))));
"""

SWEEP = """
foreach (var e in MyEntities.GetEntities().ToArray()) if (e is MyFloatingObject || e.DisplayName == "WaterShader wreckage") e.Close(); yield return null;
"""

# Frames per second over the next ticks of the game
RATE = """
var frame = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("VRageRender.MyCommon")).First(t => t != null).GetProperty("FrameCounter", BF);
long first = (long)frame.GetValue(null); var watch = System.Diagnostics.Stopwatch.StartNew(); int most = 0;
for (int i = 0; i < $ticks$; i++) { yield return null; most = Math.Max(most, (int)Static("Render.Splashes", "count")); }
Console.Write("fps=" + N(((long)frame.GetValue(null) - first) / watch.Elapsed.TotalSeconds) + "|splashes=" + most);
"""

FLOOD = """
string text = "rooms=0|holes=0|water=0|holds=0|level=-99|shut=False|dry=False", sea = "-99";
foreach (var g in (Array)Static("Bridge.DryRooms", "Current")) if ((long)Get(g, "GridId") == Boat.EntityId)
{
    var flood = Get(Get(g, "Volume"), "Flood"); if (flood == null) { text = text.Replace("dry=False", "dry=True"); break; }
    var rooms = (Array)Get(flood, "Rooms"); var r = rooms.GetValue(0);
    text = "rooms=" + rooms.Length + "|holes=" + ((Array)Get(r, "Mouths")).Length + "|water=" + N(Convert.ToSingle(Get(r, "Water"))) + "|holds=" + N(Convert.ToSingle(Get(r, "Total"))) + "|level=" + N(Convert.ToSingle(Get(r, "Level"))) + "|shut=" + Get(r, "Shut") + "|dry=False"; sea = N(Convert.ToSingle(Get(r, "Sea")));
}
Console.Write(text + "|sea=" + sea + "|burst=" + Static("Render.HullFluid", "RoomShown") + "|sinks=" + ((bool)Static("Render.HullFluid", "sinking") && (bool)Static("Render.HullFluid", "patchShown")) + "|wreck=" + (Static("Bridge.DryRooms", "Burst") != null && !(bool)Static("Render.HullFluid", "RoomShown")) + "|flood_failed=" + ((bool)Static("Render.HullFluid", "Failed") || (bool)Static("Render.BurstSurface", "failed") || (bool)Static("Bridge.DryRooms", "Failed") || (bool)Static("Render.DryWater", "failed") || (bool)Static("Render.FloodSurfaces", "failed")));
"""

# M8 step 7b: a ship that floats by itself, 11 x 5 x 5 blocks, a heavy bottom and a bulkhead: a hold of 3 blocks ahead, one of 5 behind it. The mod
# seals rooms in worlds with oxygen, where an air vent is. Holed, it floods and sinks (Flooder, helpers.cs)
FERRY = """
var world = MySession.Static.Settings; if (AppDomain.CurrentDomain.GetData("wms-oxygen") == null) AppDomain.CurrentDomain.SetData("wms-oxygen", new[] { world.EnableOxygen, world.EnableOxygenPressurization });
world.EnableOxygen = world.EnableOxygenPressurization = true;
var grid = (MyObjectBuilder_CubeGrid)MyObjectBuilderSerializer.CreateNewObject(typeof(MyObjectBuilder_CubeGrid));
grid.GridSizeEnum = MyCubeSize.Large; grid.IsStatic = false; grid.DisplayName = "WaterShader boat"; grid.PersistentFlags = MyPersistentEntityFlags2.InScene;
for (int x = 0; x < 11; x++) for (int y = 0; y < 5; y++) for (int z = 0; z < 5; z++)
    if (x == 0 || x == 6 || x == 10 || y % 4 == 0 || z % 4 == 0)
        grid.CubeBlocks.Add(Block("CubeBlock", y == 0 || y == 1 && z % 4 == 0 && x > 1 && x < 10 ? "LargeHeavyBlockArmorBlock" : "LargeBlockArmorBlock", x, y, z));
AppDomain.CurrentDomain.SetData("wms-mid", null);
foreach (int x in new[] { 9, 1 })
{
    grid.CubeBlocks.Add(Block("AirVent", "", x, 3, 3)); grid.CubeBlocks.Add(Block("InteriorLight", "SmallLight", x == 9 ? 8 : 3, 3, 2, Base6Directions.Direction.Down, Base6Directions.Direction.Forward));
}
grid.CubeBlocks.Add(Block("BatteryBlock", "LargeBlockBatteryBlock", 1, 1, 2)); ((MyObjectBuilder_BatteryBlock)grid.CubeBlocks.Last()).CurrentStoredPower = 1;
var place = Place($place$); grid.PositionAndOrientation = new MyPositionAndOrientation(At($place$, new Vector3D(-12.5, -5, -5)), place.Forward, place.Up);
if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null) throw new Exception("the game did not make the ship");
Func<int, int, Vector3I[]> hold = (from, to) => { var all = new List<Vector3I>(); for (int x = from; x <= to; x++) for (int y = 1; y < 4; y++) for (int z = 1; z < 4; z++) all.Add(new Vector3I(x, y, z)); return all.ToArray(); };
var flooder = new Flooder { Grid = Boat, Holds = new[] { hold(7, 9), hold(1, 5) }, Wall = 15 };
MySession.Static.RegisterComponent(flooder, MyUpdateOrder.BeforeSimulation, 0); AppDomain.CurrentDomain.SetData("wms-flooder", flooder);
for (int i = 0; i < 900; i++) yield return null;
"""

# A ship of 200 x 20 x 17.5 m (80 x 7 x 8 blocks and a house): a bow that narrows, two rows of heavy blocks as ballast, a bulkhead: holds of about 11000 and 18000 m3.
LINER = """
var world = MySession.Static.Settings; if (AppDomain.CurrentDomain.GetData("wms-oxygen") == null) AppDomain.CurrentDomain.SetData("wms-oxygen", new[] { world.EnableOxygen, world.EnableOxygenPressurization });
world.EnableOxygen = world.EnableOxygenPressurization = true;
var grid = (MyObjectBuilder_CubeGrid)MyObjectBuilderSerializer.CreateNewObject(typeof(MyObjectBuilder_CubeGrid));
grid.GridSizeEnum = MyCubeSize.Large; grid.IsStatic = false; grid.DisplayName = "WaterShader boat"; grid.PersistentFlags = MyPersistentEntityFlags2.InScene;
int L = 80, H = 7, B = 8, wall = 49; var holds = new[] { new List<Vector3I>(), new List<Vector3I>() };
Func<int, int, int, bool> her = (x, y, z) => { int s = Math.Max(0, (x - 69) / 3); return x >= 0 && x < L && y >= 0 && y < H && z >= s && z < B - s; };
for (int x = 0; x < L; x++) for (int y = 0; y < H; y++) for (int z = 0; z < B; z++)
{
    if (!her(x, y, z)) continue;
    bool shell = x == wall || y < 2 || !her(x - 1, y, z) || !her(x + 1, y, z) || !her(x, y + 1, z) || !her(x, y, z - 1) || !her(x, y, z + 1);
    if (shell) grid.CubeBlocks.Add(Block("CubeBlock", y == H - 1 ? "LargeBlockArmorBlock" : "LargeHeavyBlockArmorBlock", x, y, z)); else holds[x > wall ? 0 : 1].Add(new Vector3I(x, y, z));
}
for (int x = 14; x < 26; x++) for (int y = H; y < H + 4; y++) for (int z = 2; z < 6; z++) if (y < H + 2 || x > 17 && x < 24) grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", x, y, z));
for (int x = 60; x < 64; x++) for (int z = 2; z < 6; z++) grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", x, H, z));
foreach (int x in new[] { 60, 20 }) grid.CubeBlocks.Add(Block("AirVent", "", x, H - 2, 3));
grid.CubeBlocks.Add(Block("BatteryBlock", "LargeBlockBatteryBlock", 20, 2, 3)); ((MyObjectBuilder_BatteryBlock)grid.CubeBlocks.Last()).CurrentStoredPower = 1;
var mid = new Vector3D(L - 1, H - 1, B - 1) * 1.25; AppDomain.CurrentDomain.SetData("wms-mid", mid);
var place = Place($place$); grid.PositionAndOrientation = new MyPositionAndOrientation(At($place$, -mid), place.Forward, place.Up);
if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null) throw new Exception("the game did not make the ship");
var flooder = new Flooder { Grid = Boat, Holds = holds.Select(h => h.ToArray()).ToArray(), Wall = wall * 2.5 };
MySession.Static.RegisterComponent(flooder, MyUpdateOrder.BeforeSimulation, 0); AppDomain.CurrentDomain.SetData("wms-flooder", flooder);
for (int i = 0; i < 900; i++) yield return null;
"""

# How it lies: its middle over the calm sea (m), bow up and heel (degrees), m/s, how full its holds are, whether the mod still lifts them
FERRY_LIES = """
var f = AppDomain.CurrentDomain.GetData("wms-flooder"); var m = Boat.WorldMatrix; var p = Vector3D.Transform(Mid, m) - Arena.PositionComp.GetPosition(); var up = Vector3D.Normalize(p); var wet = (double[])Get(f, "Wet"); var holds = (Vector3I[][])Get(f, "Holds");
double sea = (double)Get(Sea, "Radius"), top = new BoundingBoxD(Boat.PositionComp.LocalAABB.Min, Boat.PositionComp.LocalAABB.Max).GetCorners().Max(c => (Vector3D.Transform(c, m) - Arena.PositionComp.GetPosition()).Length()) - sea;
Console.Write(string.Join("|", "height=" + N(p.Length() - (double)Get(Sea, "Radius")), "bow=" + N(Math.Asin(Vector3D.Dot(m.Right, up)) * 180 / Math.PI), "heel=" + N(Math.Asin(Vector3D.Dot(m.Backward, up)) * 180 / Math.PI), "speed=" + N(Boat.Physics.LinearVelocity.Length()),
  "fore=" + N(wet[0]), "aft=" + N(wet[1]), "top=" + N(top), "sealed=" + string.Join(",", holds.Select(h => Boat.IsRoomAtPositionAirtight(h[h.Length / 2]))), "lift=" + N((double)Get(f, "Lift")), "tons=" + N(Boat.Physics.Mass / 1000)));
"""

# Lifts it so far that its lowest point is this high over the calm sea, its bow up by so many degrees, and lets go; for so many ticks before that it is held
# just over the waves (HELD)
DROP_SHIP = """
double a = $bow$ * Math.PI / 180; var m = MatrixD.CreateTranslation(-Mid) * MatrixD.CreateRotationZ(a); var box = (BoundingBoxD)Boat.PositionComp.LocalAABB;
double low = box.GetCorners().Min(c => Vector3D.Transform(c, m).Y); MatrixD over = m * MatrixD.CreateTranslation(0, 2.5 - low, 0) * Place($place$); m *= MatrixD.CreateTranslation(0, $height$ - low, 0) * Place($place$);
for (int i = 0; i < $hold$ + 2; i++) { Boat.PositionComp.SetWorldMatrix(i < $hold$ ? over : m); Boat.Physics.LinearVelocity = Vector3.Zero; Boat.Physics.AngularVelocity = Vector3.Zero; yield return null; }
"""

# A camera that goes with it: level, x its way ahead, or fixed to its blocks (from the middle of the first block)
FOLLOW = """
for (int i = 0; i < 4; i++)
{
    var m = Boat.WorldMatrix; var c = Arena.PositionComp.GetPosition(); var p = Vector3D.Transform(Mid, m) - c; var up = Vector3D.Normalize(p); var ahead = Vector3D.Normalize(Vector3D.Reject(m.Right, up));
    AppDomain.CurrentDomain.SetData("wms-ferry", $inside$ ? m : new MatrixD { Right = ahead, Up = up, Backward = Vector3D.Cross(ahead, up), M44 = 1, Translation = c + up * (double)Get(Sea, "Radius") });
    Look("ferry", $eye$, $target$); if (i < 3) yield return null;
}
"""

# The block of a side wall that the waterline crosses, near this x
AT_SEA = """
double best = 1e9; int y = 2; for (int k = $low$; k <= $high$; k++) { var p = Vector3D.Transform(new Vector3D($x$ * 2.5, k * 2.5, 0), Boat.WorldMatrix) - Arena.PositionComp.GetPosition(); double d = Math.Abs(p.Length() - (double)Get(Sea, "Radius")); if (d < best) { best = d; y = k; } }
Console.Write(y + " " + N(best));
"""

NO_OXYGEN = """
var was = (bool[])AppDomain.CurrentDomain.GetData("wms-oxygen"); if (was != null) { MySession.Static.Settings.EnableOxygen = was[0]; MySession.Static.Settings.EnableOxygenPressurization = was[1]; }
"""

HOLE = """
var at = Vector3I.Round($at$); if (!Boat.CubeExists(at)) throw new Exception("no block there"); Boat.RazeBlock(at); for (int i = 0; i < 5; i++) yield return null; Console.Write(!Boat.CubeExists(at));
"""

# A hole of many blocks in the side at z = 0: between two corners. Written: how many are gone
RAZE = """
var all = new List<Vector3I>(); var a = Vector3I.Round($from$); var b = Vector3I.Round($to$); for (int x = a.X; x <= b.X; x++) for (int y = a.Y; y <= b.Y; y++) all.Add(new Vector3I(x, y, 0));
all.RemoveAll(c => !Boat.CubeExists(c)); Boat.RazeBlocks(all); for (int i = 0; i < 5; i++) yield return null; Console.Write(all.Count(c => !Boat.CubeExists(c)));
"""

# An explosion as the game makes them. Written: blocks that are gone from the ship, and parts that broke off
BLAST = """
int had = Boat.BlocksCount, parts = 0; var grid = Boat; Action<MyCubeGrid, MyCubeGrid> broke = (from, part) => parts++; grid.OnGridSplit += broke;
Sandbox.Game.MyVisualScriptLogicProvider.CreateExplosion(Vector3D.Transform($at$ * 2.5, grid.WorldMatrix), $radius$f, $damage$); for (int i = 0; i < 30; i++) yield return null;
grid.OnGridSplit -= broke; Console.Write((had - grid.BlocksCount) + " " + parts);
"""

SHUT = """
foreach (var d in Boat.GetFatBlocks().OfType<Sandbox.ModAPI.IMyDoor>()) if ($open$) d.OpenDoor(); else d.CloseDoor(); yield return null;
"""

DOOR = """
int n = 0; foreach (var d in Boat.GetFatBlocks().OfType<Sandbox.ModAPI.IMyDoor>()) { d.OpenDoor(); n++; }
if (n != 1) throw new Exception(n + " doors in the test room"); for (int i = 0; i < 300; i++) yield return null;
foreach (var d in Boat.GetFatBlocks().OfType<Sandbox.ModAPI.IMyDoor>()) Console.Write(d.Status);
"""

SET = """
Configure($pairs$); yield return null; yield return null; yield return null;
"""

MIRRORS = """
Console.Write(Get(Settings, "Reflections"));
"""

DRY = """
Console.Write(string.Join("|", "rooms=" + ((Array)Static("Bridge.DryRooms", "Current")).Length, "camera_dry=" + Static("Render.DryWater", "CameraDry"), "dry_failed=" + ((bool)Static("Bridge.DryRooms", "Failed") || (bool)Static("Render.DryWater", "failed")),
  "blocks=" + (Boat == null ? 0 : Boat.BlocksCount)));
"""

WAIT = """
for (int i = 0; i < $ticks$; i++) yield return null;
"""

SWITCH = """
Configure("Enabled=" + ($on$ ? "true" : "false")); for (int i = 0; i < 90; i++) yield return null;
"""

# The eye this deep under the sea as it is now, looking along it: the waves pass, so the depth is asked for again after each move
JUST_UNDER = """
double y = 0; Func<double> height = () => (double)Get(((Array)Static("Render.WaterRenderer", "cameraStates")).GetValue(0), "Height");
for (int i = 0; i < 5; i++)
{
    Look($place$, new Vector3D(0, y, 0), new Vector3D(30, y, 0)); for (int k = 0; k < 3; k++) yield return null;
    if (i < 4) y -= height() + $depth$;
}
Console.Write(N(height()));
"""

HEIGHT = """
Console.Write(N((double)Get(((Array)Static("Render.WaterRenderer", "cameraStates")).GetValue(0), "Height")));
"""

LOOK = """
Console.Write(string.Join("|", "failed=" + Static("Render.WaterRenderer", "Failed"), "ready=" + Static("Render.WaterRenderer", "ShadersReady"), "patches=" + Static("Render.WaterRenderer", "LastPatchCount"),
  "ms=" + N((float)Static("Render.GpuTimer", "LastAverageMs")), "handled=" + ((Array)Static("Render.WaterRenderer", "handled")).Length, "enabled=" + Get(Settings, "Enabled"),
  "compiled=" + Static("Render.ShippedShaders", "ToCompile"), "shaders=" + Static("Render.ShippedShaders", "Counts")));
"""

# M8: frame rate limit off, so that a cost shows in the frame time too
FPS = """
VRageRender.MyRenderProxy.RenderThread.TargetFrameRate = $fps$;
"""

HULL = """
Console.Write(string.Join("|", "step=" + N((float)Static("Render.GpuTimer", "LastHullStepMs")), "worst_half=" + N((float)Static("Render.GpuTimer", "LastHullWorstMs")), "fps=" + N((float)Static("Render.GpuTimer", "LastFps")),
  "sea=" + N((float)Static("Render.GpuTimer", "LastAverageMs")), "fleet=" + N((float)Static("Render.GpuTimer", "LastFleetMs")), "hull_failed=" + ShipWaterFailed));
"""

BACK = """
var kept = (string)AppDomain.CurrentDomain.GetData("wms-settings"); if (kept != null) Configure(kept); if (Boat != null) Boat.Close();
"""


def _look(mcp):
    return dict(x.split("=", 1) for x in mcp.run(LOOK, timeout=20).split("|"))


def _difference(a, b):
    """Mean difference of two pictures, 0..255."""
    import io
    from PIL import Image, ImageChops, ImageStat
    one, two = (Image.open(io.BytesIO(x)).convert("RGB") for x in (a, b))
    return sum(ImageStat.Stat(ImageChops.difference(one, two)).mean) / 3 if one.size == two.size else 255.0


def _dark(a):
    import io
    from PIL import Image, ImageStat
    return max(ImageStat.Stat(Image.open(io.BytesIO(a)).convert("RGB")).stddev) < 1


def _black_patch(picture):
    """How much of it is wholly black (%). One pixel without a number in it, and the game's glow makes a black octagon of it."""
    from PIL import Image
    small = Image.open(picture).convert("L").resize((180, 112))
    return 100 * small.histogram()[0] / (180 * 112)


def _colours(picture):
    """Pixels of the debug view HullWater by colour (WaterPS.hlsl, HullWaterView)."""
    import io
    from PIL import Image
    count = dict.fromkeys(("red", "yellow", "magenta", "green"), 0)
    for r, g, b in Image.open(io.BytesIO(picture)).convert("RGB").getdata():
        if r > 90 and r > 2 * g and r > 2 * b: count["red"] += 1
        elif r > 90 and b > 90 and min(r, b) > 1.8 * g: count["magenta"] += 1
        elif r > 90 and g > 90 and min(r, g) > 1.8 * b: count["yellow"] += 1
        elif g > 40 and g > 1.5 * r and g > 1.3 * b: count["green"] += 1
    return count


def _hull_view(mcp, scene, folder):
    """(faults, numbers): the simulated hull on the real one, at rest and turning. Red may only be where the ship hides it."""
    read = lambda: dict(x.split("=", 1) for x in mcp.run(SHAPE, timeout=20).split("|"))
    for _ in range(20):                                      # the kernels compile first
        now = read()
        if int(now["steps"]) > 5 or now["hull_failed"] == "True":
            break
        mcp.run(WAIT, timeout=60, ticks=180)
    if now["hull_failed"] == "True" or int(now["steps"]) <= 5:
        return ["the hull water did not run"], now
    faults = [] if now["ship"] == now["boat"] else ["another ship than the test boat was picked"]
    shots = [("rest", scene.eye, scene.target)]
    pictures = {"rest": mcp.picture()}
    mcp.run(DRIVE, timeout=20, place=scene.place)
    mcp.run(WAIT, timeout=60, ticks=400)
    for name, eye, target in (("turning1", scene.eye, scene.target), ("turning2", scene.eye, scene.target), ("turning_low", (-30, 6, 20), (0, 0, 20))):
        mcp.run(AIM, timeout=20, place=scene.place, eye=eye, target=target)
        mcp.run(WAIT, timeout=60, ticks=100)
        pictures[name] = mcp.picture()
    for name, picture in pictures.items():
        (folder / f"{name}.jpg").write_bytes(picture)
        c = now[name] = _colours(picture)
        if c["yellow"] < 300 or c["green"] < 3000:
            faults.append(f"{name}: the simulated hull is not in the picture ({c})")
        elif c["red"] > 0.05 * c["yellow"]:
            faults.append(f"{name}: the simulated hull sticks out of the ship ({c})")
        elif c["magenta"] > 0.01 * c["green"]:
            faults.append(f"{name}: the simulation's swell is off the drawn one ({c})")
    now["hull_failed"] = read()["hull_failed"]
    if now["hull_failed"] == "True":
        faults.append("the hull water switched itself off")
    return faults, now


def _around_boat(a, b):
    """Mean difference (0..255) of two pictures of the side view, only where the hull meets the water."""
    import io
    from PIL import Image
    cut = []
    for p in (a, b):
        image = Image.open(io.BytesIO(p)).convert("L")
        w, h = image.size
        cut.append(image.crop((int(0.25 * w), int(0.4 * h), int(0.62 * w), int(0.7 * h))).resize((160, 90)).tobytes())
    return round(sum(abs(x - y) for x, y in zip(*cut)) / len(cut[0]), 2)


def _bow_wave(mcp, scene, folder):
    """(faults, numbers): nothing at rest; under way the water at the hull changes at once when the waves are switched off, by more
    than it does by itself in the same time. And the frame rate with and without, in the same view."""
    read = lambda: dict(x.split("=", 1) for x in mcp.run(WAVES, timeout=20).split("|"))
    timed = lambda: dict(x.split("=", 1) for x in mcp.run(HULL, timeout=20).split("|"))
    faults, now = [], {"at_rest": read()["shown"]}
    if now["at_rest"] == "True":
        faults.append("a boat at rest makes waves")
    mcp.run(CRUISE, timeout=20, place=scene.place, eye=scene.eye, target=scene.target)
    for _ in range(15):
        mcp.run(WAIT, timeout=60, ticks=120)
        state = read()
        if state["shown"] == "True" and float(state["strength"]) == 1 or state["hull_failed"] == "True":
            break
    if state["shown"] != "True":
        return faults + ["the boat under way makes no waves"], {**now, **state}
    mcp.run(WAIT, timeout=60, ticks=600)                     # the foam behind the boat needs some seconds to gather
    wake = lambda: dict(x.split("=", 1) for x in mcp.run(WAKE, timeout=20).split("|"))
    now.update(wake())
    if float(now["wake_here"]) != 0 or float(now["wake_far"]) != 2:
        faults.append("the mod's own wake foam should be left out at this boat, and only there")
    now.update(x.split("=", 1) for x in mcp.run(WATER_TIME, timeout=60).split("|"))
    if not 0.9 < float(now["water_time"]) < 1.1: faults.append("the hull's water does not keep up with the game")
    views = (("over", (26, 27, 0), (7, 0, 0)), ("bow", (24, 3, 9), (6, 0.5, 0)), ("stern", (-26, 6, 0), (0, 0, 0)), ("top", (0, 45, 1), (0, 0, 0)), ("side", scene.eye, scene.target))
    mcp.run(FPS, fps=1000)                                   # what the machine can do
    try:
        for on in (True, False):
            for name, eye, target in views:
                mcp.run(ALONG, timeout=30, eye=eye, target=target)
                (folder / f"{name}{'' if on else '_off'}.jpg").write_bytes(mcp.picture())
            mcp.run(WAIT, timeout=90, ticks=700)             # at the side: a clean window of the timer
            cost = timed()
            now["fps_with" if on else "fps_without"] = cost["fps"]
            if on:
                if not scene.light_water: now.update(_each_level(mcp))
                now.update(step_ms=cost["fleet"]) if scene.light_water else now.update(step_ms=cost["step"], worst_half_ms=cost["worst_half"])      # light: a frame, with a step in most
                shots = [mcp.picture()]
                mcp.run(SET, timeout=20, pairs="HullWater=false")
                for _ in range(2):
                    shots.append(mcp.picture())
                    mcp.run(SET, timeout=20, pairs="HullWater=false")     # the same time between all three
    finally:
        mcp.run(FPS, fps=60)
    for name, shot in zip(("switch_on", "switch_off", "switch_off2"), shots):
        (folder / f"{name}.jpg").write_bytes(shot)
    if float(now["step_ms"]) > scene.hull_ms: faults.append(f"a step of the ship's water costs {now['step_ms']} ms, {scene.hull_ms} are allowed")
    now["wake_off"] = wake()["wake_here"]
    if float(now["wake_off"]) != 2:
        faults.append("without the ship's own foam the mod's wake foam should be back")
    now["differs"], now["by_itself"] = _around_boat(shots[0], shots[1]), _around_boat(shots[1], shots[2])
    now["hull_failed"] = read()["hull_failed"]
    if now["hull_failed"] == "True":
        faults.append("the hull water switched itself off")
    now["bow_burnt"] = _burnt((folder / "bow.jpg").read_bytes())
    if now["bow_burnt"] > 0.3:
        faults.append(f"the foam at the bow is one flat white: {now['bow_burnt']} of it at the top of the scale")
    now["hull_strip"] = max(_hull_strip(shots[1]), _hull_strip((folder / "stern.jpg").read_bytes()))
    if now["hull_strip"] > 0.02:
        faults.append(f"a nearly black strip along the hull at the waterline ({now['hull_strip']} % of the picture)")
    if now["differs"] < 1.5 * now["by_itself"]:
        faults.append(f"the waves do not show: {now['differs']} apart from the plain sea, which is {now['by_itself']} from itself")
    if scene.light_water:
        wrong, numbers = _beside_simulation(mcp, scene, folder, views)
        faults += wrong
        now.update(numbers)
    return faults, now


# Three more boats in the first one's circle: to port and ahead, to starboard and behind, and 55 m behind her in her own wake
FLEET = """
var its = (MyObjectBuilder_CubeGrid)Boat.GetObjectBuilder(); int number = 1; double speed = 10, radius = 150;
foreach (var at in new[] { new Vector2D(14, -30), new Vector2D(-30, 28), new Vector2D(-55, 0) })
{
    var copy = (MyObjectBuilder_CubeGrid)its.Clone(); MyEntities.RemapObjectBuilder(copy); copy.DisplayName = "WaterShader boat " + ++number;
    var place = MatrixD.CreateTranslation(0, 0, at.Y) * Place($place$); var there = Vector3D.Transform(new Vector3D(at.X - 8.75, -0.25, -2.5), place);
    copy.PositionAndOrientation = new MyPositionAndOrientation(there, place.Forward, place.Up);
    var grid = MyEntities.CreateFromObjectBuilderAndAdd(copy, false) as MyCubeGrid; if (grid == null) throw new Exception("the game did not make boat " + number);
    double its_radius = radius - at.Y;
    MySession.Static.RegisterComponent(new Driver { Grid = grid, Place = place, Middle = new Vector3D(8.75, 0.25, 2.5), Speed = speed * its_radius / radius, Radius = its_radius, Wild = 0, Way = at.X * its_radius / radius }, MyUpdateOrder.BeforeSimulation, 0);
    yield return null;
}
"""
# Of every boat: which water it has, and how much of the mod's own wake foam a sprite there would keep (0: left out, 2: as the mod made it)
FLEET_WATER = WAKE[:WAKE.index("var middle = Boat")] + """
Console.Write(string.Join("|", Boats.Select((b, i) => "boat" + (i + 1) + "=" + WaterOf(b) + " " + N((float)seen(b.PositionComp.WorldAABB.Center)))) + "|far=" + N((float)seen(Boat.PositionComp.WorldAABB.Center + Boat.WorldMatrix.Right * 700)) + "|failed=" + ShipWaterFailed);
"""
# The same for five seconds, a sprite at each boat in every tick: how many of them would show
FLEET_SLIPS = WAKE[:WAKE.index("var middle = Boat")] + """
int slips = 0; for (int i = 0; i < 300; i++) { slips += Boats.Count(b => seen(b.PositionComp.WorldAABB.Center) > 0); yield return null; } Console.Write("slips=" + slips);
"""
FLEET_WAYS = {"none": "HullWater=false", "one light": "HullWater=true;HullDetail=Light;OtherShips=0;HullSpray=true", "all light": "HullWater=true;HullDetail=Light;OtherShips=3;HullSpray=true",
              "all simple": "HullWater=true;HullDetail=Simple;OtherShips=3;HullSpray=true", "all light, no spray": "HullWater=true;HullDetail=Light;OtherShips=3;HullSpray=false",
              "one simulated": "HullWater=true;HullDetail=Normal;OtherShips=0;HullSpray=true", "one simulated, three light": "HullWater=true;HullDetail=Normal;OtherShips=3;HullSpray=true"}
FLEET_WANTED = {"none": "none none none none", "one light": "light none none none", "all light": "light light light light", "all simple": "light light light light",
                "one simulated": "simulated none none none", "one simulated, three light": "simulated light light light"}


# The boat as a ship of the game's own physics, 15 m/s fast, once round a circle of 300 m in two minutes. The camera goes along
FAST = """
Boat.OnConvertToDynamic(); yield return null;
var driver = new Driver { Grid = Boat, Place = Place($place$), Middle = new Vector3D(8.75, 0.25, 2.5), Speed = 15, Radius = 300, Wild = 0, Real = true, Eye = $eye$, Target = $target$ };
MySession.Static.RegisterComponent(driver, MyUpdateOrder.BeforeSimulation, 0); AppDomain.CurrentDomain.SetData("wms-driver", driver); for (int i = 0; i < 240; i++) yield return null;
"""
# The mod's own list of the wake it has made at this boat, in every tick for five seconds: how many sprites there were, and how many of them would show
MODS_WAKE = """
object its = null; foreach (var c in Boat.Components) if (c.GetType().Name == "WaterPhysicsComponentGrid") its = c;
if (its == null) throw new Exception("the mod has no water physics on the boat");
int made = 0, show = 0; float speed = 0; double slides = 0; var at = Boat.WorldMatrix.Translation;
for (int i = 0; i < 300; i++)
{
    if (i > 0) { slides = Math.Max(slides, ((Boat.WorldMatrix.Translation - at) * 60 - Boat.Physics.LinearVelocity).Length()); at = Boat.WorldMatrix.Translation; }
    var all = Get(its, "_wakes") as System.Collections.IList;
    if (all != null) lock (all) foreach (var w in all) { if (w == null) continue; made++; if (((VRageRender.MyBillboard)Get(w, "Billboard")).Color.W > 0.001f || ((Vector4)Get(w, "_initialColor")).W > 0.001f) show++; }
    speed = Math.Max(speed, Boat.Physics.LinearVelocity.Length()); yield return null;
}
Console.Write("made=" + N(made / 300f) + "|show=" + N(show / 300f) + "|speed=" + N(speed) + "|slides=" + N((float)slides) + "|water=" + WaterOf(Boat) + "|failed=" + ShipWaterFailed);
"""


def _fast_ship(mcp, scene, folder):
    """(faults, numbers): a ship so fast that the mod makes a wake by itself: its sprites show only where the sea has no foam of ours at her. Pictures of each way."""
    faults, now = [], {}
    views = (("over", (-30, 45, 50), (-22, 0, 0)), ("near", scene.eye, scene.target), ("astern", (-45, 6, 6), (0, 0, 0)),
             ("border", (-40, 12, 68), (0, 0, 0)))            # just before the distance at which a light ship loses her spray: against "simple" it shows what vanishes there
    mcp.run(FAST, timeout=40, place=scene.place, eye=views[0][1], target=views[0][2])
    for way, pairs, wanted in (("light", "HullWater=true;HullDetail=Light", "light"), ("simple", "HullWater=true;HullDetail=Simple", "light"),
                               ("simulated", "HullWater=true;HullDetail=Normal", "simulated"), ("off", "HullWater=false", "none")):
        mcp.run(SET, timeout=20, pairs=pairs)
        mcp.run(WAIT, timeout=90, ticks=600)
        state = _told(mcp, MODS_WAKE)
        now["mod's sprites, " + way] = f"{state['made']} made, {state['show']} show"
        now["speed"], now["slides"] = state["speed"], state["slides"]
        if float(state["slides"]) > 5: faults.append(f"{way}: she goes another way than her physics say, {state['slides']} m/s apart: the test is wrong")
        if state["failed"] == "True": return faults + ["the water of the ships switched itself off"], now
        if state["water"] != wanted: faults.append(f"{way}: the boat has {state['water']} water")
        if float(state["made"]) <= 0: faults.append(f"{way}: the mod made no wake at {state['speed']} m/s: nothing is tested")
        if wanted != "none" and float(state["show"]) > 0: faults.append(f"{way}: of the mod's own wake {state['show']} sprites show")
        if wanted == "none" and float(state["show"]) <= 0: faults.append("without our foam the mod's own wake does not show either")
        for view, eye, target in views:
            mcp.run(ALONG, timeout=30, eye=eye, target=target)
            (folder / f"{view}_{way}.jpg").write_bytes(mcp.picture())
    return faults, now


def _fleet(mcp, scene, folder):
    """(faults, numbers): four boats under way: each has the water the settings say, and the mod's own wake foam is left out at just those. Pictures of each way, and
    what each costs. Which looks right is judged by eye."""
    from statistics import median
    faults, now, ways = [], {}, FLEET_WAYS
    views = (("over", (-8, 52, 62), (-8, 0, 0)), ("near", scene.eye, scene.target), ("astern", (-82, 7, 6), (-30, 0, 0)))
    mcp.run(FLEET, timeout=90, place=scene.place)
    mcp.run(CRUISE, timeout=20, place=scene.place, eye=views[0][1], target=views[0][2])
    for way in ("one simulated, three light", "all light", "all simple", "one simulated", "one light", "none"):
        mcp.run(SET, timeout=20, pairs=ways[way])
        mcp.run(WAIT, timeout=120, ticks=1100)               # the shapes are read one after the other, and foam gathers
        state = _told(mcp, FLEET_WATER)
        now["water, " + way] = " ".join(state[f"boat{i}"] for i in range(1, 5))
        for i, wanted in enumerate(FLEET_WANTED[way].split(), 1):
            its, mods = state[f"boat{i}"].split()
            # Which of them the plugin takes for the first one is its own choice: only how many there are of each kind is asked
            if (its == "none") != (float(mods) == 2): faults.append(f"{way}: boat {i} has {its} water, and of the mod's own wake foam {mods} is left")
        kinds = sorted(state[f"boat{i}"].split()[0] for i in range(1, 5))
        if kinds != sorted(FLEET_WANTED[way].split()): faults.append(f"{way}: the boats have {' '.join(kinds)}")
        if float(state["far"]) != 2: faults.append("the mod's wake foam is left out far from all of them, too")
        if state["failed"] == "True": return faults + ["the water of the ships switched itself off"], now
        if way in ("all light", "one simulated, three light"):
            now["slips, " + way] = int(_told(mcp, FLEET_SLIPS)["slips"])
            if now["slips, " + way]: faults.append(f"{way}: {now['slips, ' + way]} of 1200 of the mod's sprites would show at the boats")
        if way == "all light":
            now.update(x.split("=", 1) for x in mcp.run(WATER_TIME, timeout=60).split("|"))
            if not 0.9 < float(now["water_time"]) < 1.1: faults.append("the light water does not keep up with the game")
            # Further off it takes fewer steps, and out of view fewer still, and keeps up all the same
            for name, eye, target, most in (("far", (-8, 70, 130), (-8, 0, 0), 17), ("out of view", (-8, 52, 62), (-8, 60, 200), 12)):
                mcp.run(ALONG, timeout=30, eye=eye, target=target)
                mcp.run(WAIT, timeout=30, ticks=120)
                its = dict(x.split("=", 1) for x in mcp.run(WATER_TIME, timeout=60).split("|"))
                now["steps, " + name] = f"{its['steps_a_second']} a second, water time {its['water_time']}"
                if float(its["steps_a_second"]) > most: faults.append(f"{name}: {its['steps_a_second']} steps a second, at most {most} are wanted")
                if not 0.9 < float(its["water_time"]) < 1.1: faults.append(f"{name}: the light water does not keep up with the game")
        for view, eye, target in views:
            mcp.run(ALONG, timeout=30, eye=eye, target=target)
            (folder / f"{view}_{way.replace(', ', '_').replace(' ', '_')}.jpg").write_bytes(mcp.picture())
    mcp.run(ALONG, timeout=30, eye=views[0][1], target=views[0][2])
    mcp.run(FPS, fps=1000)
    names = list(ways)
    try:
        rows = []
        for turn in range(3):                                # they take turns, each time in another order
            order = names[turn:] + names[:turn] if turn != 1 else names[::-1]
            rows += [x.split() for x in mcp.run(FLEET_COST, timeout=240, order=",".join(ways[n].replace(";", "+").replace("=", "!") for n in order)).strip("|").split("|")]
    finally:
        mcp.run(FPS, fps=60)
    for name, way in ways.items():
        its = [r for r in rows if r[0] == way.replace(";", "+").replace("=", "!")]
        each = [int(r[1]) / float(r[2]) for r in its]
        now["fps, " + name] = {"fps": round(median(each), 1), "each": [round(x, 1) for x in each], "sea_ms": round(median(float(r[3]) / max(int(r[4]), 1) for r in its), 2)}
    now["failed"] = _told(mcp, FLEET_WATER)["failed"]
    if now["failed"] == "True": faults.append("the water of the ships switched itself off")
    return faults, now


def _over_sea(mcp, scene):
    return float(mcp.run(LIES, timeout=20, place=scene.place).split("=")[1])


def _beside_simulation(mcp, scene, folder, views):
    """(faults, numbers): the boat under way with the light water and with the simulated one, from the same places, and the frame rates of both and of neither. They
    take turns, as the frame rate wanders by itself; each gets nine seconds to gather its foam first, which costs more than the waves do. Also the light water without
    its spray. Which looks right is judged by eye."""
    from statistics import median
    faults, now = [], {}
    for how, name in (("Light", "light"), ("Normal", "simulated")):
        mcp.run(SET, timeout=20, pairs=f"HullWater=true;HullDetail={how}")
        mcp.run(WAIT, timeout=90, ticks=900)
        state = _told(mcp, SHIP_WATER)
        now["water " + name] = state
        if state != {"shown": "True", "light": str(how == "Light"), "failed": "False"}: faults.append(f"HullDetail {how}: {state}")
        for view, eye, target in views:
            mcp.run(ALONG, timeout=30, eye=eye, target=target)
            (folder / f"{view}_{name}.jpg").write_bytes(mcp.picture())      # the last view is from the side: there the frame rates are taken
    mcp.run(FPS, fps=1000)
    try:
        rows, over = [], []
        for order in ("Light,Normal,off,Light-dry", "Light-dry,off,Normal,Light", "Normal,Light,Light-dry,off", "off,Light-dry,Light,Normal"):
            rows += [x.split() for x in mcp.run(SHIP_WATER_COST, timeout=180, order=order).strip("|").split("|")]
            over.append(_over_sea(mcp, scene))
    finally:
        mcp.run(SET, timeout=20, pairs="HullSpray=true")
        mcp.run(FPS, fps=60)
    for how, name in (("Light", "light"), ("Light-dry", "light without spray"), ("Normal", "simulated"), ("off", "none")):
        its = [r for r in rows if r[0] == how]
        each = [int(r[1]) / float(r[2]) for r in its]
        now["fps " + name] = {"fps": round(median(each), 1), "each": [round(x, 1) for x in each], "sea_ms": round(median(float(r[3]) / max(int(r[4]), 1) for r in its), 2)}
    now["over the calm sea"] = over
    if max(map(abs, over)) > 0.1: faults.append(f"the boat does not stay at her waterline: {over} m over it, so nothing here can be compared")
    if now["fps light"]["fps"] <= now["fps simulated"]["fps"]: faults.append(f"the light water costs no less than the simulation: {now['fps light']['fps']} and {now['fps simulated']['fps']} fps")
    return faults, now


def _burnt(picture):
    """Share of the bright pixels at the boat, seen from ahead, that are pure white. 0.64 before the fix of 2026-12-27."""
    import io
    from PIL import Image
    image = Image.open(io.BytesIO(picture)).convert("RGB")
    w, h = image.size
    least = [min(p) for p in image.crop((int(0.347 * w), int(0.45 * h), int(0.653 * w), int(0.622 * h))).getdata()]
    bright = [v for v in least if v >= 170]
    return round(sum(1 for v in bright if v >= 248) / max(len(bright), 1), 2)


def _wet(picture, top, bottom):
    """Share of the pixels that the debug view Underwater says lie behind water, between two heights (0..1) of the picture's middle fifth."""
    import io
    from PIL import Image
    image = Image.open(io.BytesIO(picture)).convert("RGB")
    w, h = image.size
    pixels = list(image.crop((2 * w // 5, int(top * h), 3 * w // 5, int(bottom * h))).getdata())
    return round(sum(1 for r, g, b in pixels if max(r, g) > 40 and b < 0.6 * max(r, g)) / len(pixels), 3)


def _black(picture, left=0.0, top=0.0, right=1.0, bottom=1.0):
    """Share of (nearly) black pixels in a part of the picture (0..1): crests above the eye that mirror nothing."""
    import io
    from PIL import Image
    image = Image.open(io.BytesIO(picture)).convert("RGB")
    w, h = image.size
    pixels = list(image.crop((int(left * w), int(top * h), int(right * w), int(bottom * h))).getdata())
    return round(sum(1 for p in pixels if max(p) < 16) / len(pixels), 4)


def _dip(picture, left, top, right, bottom):
    """(usual, worst): the darkest two pixels of a column that crosses the waterline, against the water at its foot. Worst: one column
    in fifty. In the pictures of 2026-12-27, before the fix: a dark band (0.59 usual) and black dashes (0.51 worst)."""
    import io
    from PIL import Image
    image = Image.open(io.BytesIO(picture)).convert("L")
    w, h = image.size
    found = []
    for x in range(int(left * w), int(right * w), 3):
        column = list(image.crop((x, int(top * h), x + 1, int(bottom * h))).getdata())
        water = sorted(column[-12:])[6]
        found.append(min(a + b for a, b in zip(column[:-12], column[1:-11])) / 2 / max(water, 1))
    found.sort()
    return round(found[len(found) // 2], 2), round(found[len(found) // 50], 2)


def _hull_strip(picture):
    """Share (%) of nearly black pixels that touch the water: in the shade right beside the hull, before the fix of 2026-12-27, there were 0.11 to 0.17
    in all. The seams of the boat's armour are as dark in its shade (0.09 on 2026-12-30), but only their ends lie at the water."""
    import io
    from PIL import Image, ImageChops, ImageFilter
    red, green, blue = Image.open(io.BytesIO(picture)).convert("RGB").split()
    dark = ImageChops.multiply(red.point(lambda v: 255 * (v < 20)), blue.point(lambda v: 255 * (28 < v < 60)))
    water = ImageChops.subtract(blue, red).point(lambda v: 255 * (v > 45)).filter(ImageFilter.MinFilter(3))     # not the thin blue rims of the hull
    return round(100 * ImageChops.multiply(dark, water.filter(ImageFilter.MaxFilter(13))).histogram()[255] / (red.width * red.height), 3)


def _too_blue(picture):
    """Share (%) of the water that is a blue no sky has: where the mirrored sky lost its red and green (3.4 at dusk on 2026-12-27)."""
    import io
    from PIL import Image
    image = Image.open(io.BytesIO(picture)).convert("RGB")
    pixels = list(image.crop((0, image.height // 2, image.width, image.height)).getdata())
    return round(100 * sum(1 for r, g, b in pixels if b > 70 and b > 2.2 * g) / len(pixels), 2)


def _strip(picture):
    """How bright the water just under the horizon is against the water before it: the median of 19 columns. A sea that loses
    light at grazing angles shows a dark strip there (0.66 before the fix of 2026-12-27)."""
    import io
    from PIL import Image
    image = Image.open(io.BytesIO(picture)).convert("L")
    width, height = image.size
    found = []
    for i in range(5, 96, 5):
        column = list(image.crop((width * i // 100, 0, width * i // 100 + 1, height)).getdata())
        horizon = max(range(height // 3, height * 2 // 3), key=lambda y: sum(column[y - 4:y]) - sum(column[y + 1:y + 5]))
        far, near = sorted(column[horizon + 2:horizon + 22])[4], sorted(column[horizon + 50:horizon + 110])[30]
        found.append(far / max(near, 1))
    return round(sorted(found)[9], 2)


def _eye_level(picture):
    """The darkest row at eye level against the water under it, seen from under water: the median of three parts, without the mod's depth
    in the middle. 0.3 to 0.6 with the dark strip of 2026-12-28, 0.9 and more without."""
    import io
    from PIL import Image
    image = Image.open(io.BytesIO(picture)).convert("L")
    width, height = image.size
    found = []
    for left, right in ((0.02, 0.3), (0.3, 0.44), (0.56, 0.98)):
        rows = list(image.crop((int(width * left), 0, int(width * right), height)).resize((1, height), Image.BOX).getdata())
        found.append(min(rows[int(height * 0.465):int(height * 0.503)]) / max(sum(rows[int(height * 0.54):int(height * 0.56)]) / len(rows[int(height * 0.54):int(height * 0.56)]), 1))
    return round(sorted(found)[1], 2)


def _level_line(picture):
    """The longest white line in the middle rows, where the eye looks level (pixels): brighter by 50 of 255 than two rows over and under it. 56 and
    119 where the foam of a far shore was drawn on the wave before the eye (2026-12-28), at most 32 without, in 76 pictures: glints and the
    edges of clouds on the horizon, which are there with all foam off too."""
    import io
    from PIL import Image
    image = Image.open(io.BytesIO(picture)).convert("L")
    width, middle = image.size[0], image.size[1] // 2
    rows = [list(image.crop((0, y, width, y + 1)).getdata()) for y in range(middle - 3, middle + 4)]
    longest = 0
    for y in (2, 3, 4):
        run = 0
        for x in range(width):
            run = run + 1 if rows[y][x] - max(rows[y - 2][x], rows[y + 2][x]) > 50 else 0
            longest = max(longest, run)
    return longest


def _just_over(mcp, scene, folder):
    """(faults, numbers): no light line at eye level while the eye is a few centimetres over the surface."""
    seen = []
    for i in range(6):
        height = float(mcp.run(JUST_UNDER, timeout=30, place=scene.place, depth=-0.05))
        picture = mcp.picture()
        (folder / f"over{i}.jpg").write_bytes(picture)
        if height > 0:
            seen.append([round(height, 2), _level_line(picture)])
    faults = [] if len(seen) > 2 else [f"the eye was over the surface in only {len(seen)} of 6 pictures: this proves nothing"]
    if seen and max(x[1] for x in seen) > 40:
        faults.append(f"a light line at eye level over the surface ({max(x[1] for x in seen)} pixels)")
    return faults, {"just_over": seen}


def _just_under(mcp, scene, folder):
    """(faults, numbers): no dark strip while the eye is a few centimetres under the surface, by the camera's own measure before and after."""
    seen = []
    for i in range(8):
        before = float(mcp.run(JUST_UNDER, timeout=30, place=scene.place, depth=0.04 + 0.03 * (i % 4)))
        picture = mcp.picture()
        after = float(mcp.run(HEIGHT, timeout=20))
        (folder / f"under{i}.jpg").write_bytes(picture)
        if -0.5 < before < 0 and -0.5 < after < 0:
            seen.append([round(before, 2), round(after, 2), _eye_level(picture)])
    faults = [] if len(seen) > 2 else [f"the eye was under the surface in only {len(seen)} of 8 pictures: this proves nothing"]
    if seen and min(x[2] for x in seen) < 0.8:
        faults.append(f"a dark strip at eye level under the surface ({min(x[2] for x in seen)} of the water below it)")
    return faults, {"just_under": seen}


def _waterline(mcp, folder):
    """(faults, numbers): the worst of several pictures while the waves pass the camera."""
    shares, strips = [], []
    for i in range(6):
        picture = mcp.picture()
        (folder / f"waves{i}.jpg").write_bytes(picture)
        strips.append(_strip(picture))
        shares.append(_black(picture, top=0.45, bottom=0.52))     # eye level
        mcp.run(WAIT, timeout=60, ticks=50)
    faults = [f"black pixels at the waterline ({max(shares):.2%})"] if max(shares) > 0.001 else []
    if min(strips) < 0.8:
        faults.append(f"a dark strip under the horizon ({min(strips)} of the brightness of the water before it)")
    return faults, {"black": shares, "strip": strips}


def _mirrors(mcp, scene, folder, views):
    """Pictures of what the sea mirrors: as the High preset has it, on the lowest and highest level, without, and where it is found (red)."""
    for name, eye, target in views:
        for how, settings in (("", "Reflections=Medium"), ("_low", "Reflections=Low"), ("_high", "Reflections=High"), ("_off", "Reflections=Off"),
                              ("_found", "Reflections=Medium;DebugView=Reflections")):
            mcp.run(SET, timeout=20, pairs=settings)
            mcp.run(AIM, timeout=20, place=scene.place, eye=eye, target=target)
            mcp.run(WAIT, timeout=60, ticks=60)
            (folder / f"mirror_{name}{how}.jpg").write_bytes(mcp.picture())
            mcp.run(SET, timeout=20, pairs="DebugView=None;Reflections=Medium")


LEVELS = """
// Every level of the mirror for a second, one after the other: frames, seconds, and the sea's GPU time summed over how many frames
var frame = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("VRageRender.MyCommon")).First(t => t != null).GetProperty("FrameCounter", BF);
foreach (var how in $order$.Split(','))
{
    Configure("Reflections=" + how); for (int i = 0; i < 12; i++) yield return null;
    long first = (long)frame.GetValue(null); var clock = System.Diagnostics.Stopwatch.StartNew();
    int count = (int)Static("Render.GpuTimer", "count"), frames = 0; double sum = (double)Static("Render.GpuTimer", "sum"), ms = 0;
    for (int i = 0; i < 60; i++)
    {
        yield return null; int c = (int)Static("Render.GpuTimer", "count"); double s = (double)Static("Render.GpuTimer", "sum");
        if (c >= count && s >= sum) { frames += c - count; ms += s - sum; }      // or the timer began a new window
        count = c; sum = s;
    }
    Console.Write(string.Join(" ", how, (long)frame.GetValue(null) - first, clock.Elapsed.TotalSeconds.ToString("0.0000", Inv), N(ms), frames) + "|");
}
"""


# As LEVELS: with everything, without the tint of glass under the sea, and without dry rooms (the sea stands in the hold)
# As the cost sweep does it: High without one part of the ship's water, or no longer
LEAVE_OUT = """
var high = Of("Render.WaterQualitySettings").GetMethod("ForPreset", BF).Invoke(null, new[] { Enum.Parse(Settings.GetType().GetProperty("Quality").PropertyType, "High") }); string part = $name$;
if (part != "") high.GetType().GetField(part).SetValue(high, false); Of("Render.CostSweep").GetField("Override", BF).SetValue(null, part == "" ? null : high); for (int i = 0; i < 60; i++) yield return null;
Console.Write(string.Join("|", "shown=" + Static("Render.HullFluid", "patchShown"), "spray=" + ((bool)Static("Render.HullFluid", "sprayThere") && (bool)Static("Render.HullFluid", "SprayWanted"))));
"""
LAMPS = """
foreach (var b in Boat.GetFatBlocks().OfType<Sandbox.ModAPI.IMyLightingBlock>()) b.Enabled = $on$; yield return null;
"""
# "Low-dry": the preset without the ships' water
PRESETS = LEVELS.replace('Configure("Reflections=" + how); for (int i = 0; i < 12;', 'Configure("Quality=" + how.Split(\'-\')[0] + (how.Contains("-") ? ";HullWater=false" : "")); for (int i = 0; i < $warm$;').replace("i < 60;", "i < 150;")
SHIP_WATER = """
Console.Write(string.Join("|", "shown=" + (WaterOf(Boat) != "none"), "light=" + (WaterOf(Boat) == "light"), "failed=" + ShipWaterFailed));
"""
SHIP_WATER_COST = LEVELS.replace('Configure("Reflections=" + how); for (int i = 0; i < 12;', 'Configure(how == "off" ? "HullWater=false" : "HullWater=true;HullDetail=" + how.Split(\'-\')[0] + ";HullSpray=" + (how.Contains("-") ? "false" : "true")); for (int i = 0; i < 540;').replace("i < 60;", "i < 150;")
FLEET_COST = LEVELS.replace('Configure("Reflections=" + how); for (int i = 0; i < 12;', 'Configure(how.Replace("+", ";").Replace("!", "=")); for (int i = 0; i < 540;').replace("i < 60;", "i < 150;")
# How far the middle of the boat that is driven lies over the calm sea (m); 0 as she is driven
LIES = """
var middle = Arena.PositionComp.GetPosition(); Console.Write("over=" + N((Vector3D.Transform(new Vector3D(8.75, 0.25, 2.5), Boat.WorldMatrix) - middle).Length() - (Place($place$).Translation - middle).Length()));
"""
WINDOW_COST = LEVELS.replace('Configure("Reflections=" + how); for (int i = 0; i < 12;', 'Of("Render.GlassMap").GetField("failed", BF).SetValue(null, how == "no_tint"); Configure("DryRooms=" + (how != "no_rooms" ? "true" : "false")); for (int i = 0; i < 45;')


SHADE_COST = LEVELS.replace('Configure("Reflections=" + how); for (int i = 0; i < 12;', 'Of("Render.SeabedShade").GetField("failed", BF).SetValue(null, how == "off"); for (int i = 0; i < 20;')


def _light(picture, left, top, right, bottom):
    """Mean brightness (0..255) of a part of the picture."""
    import io
    from PIL import Image, ImageStat
    image = Image.open(io.BytesIO(picture)).convert("L")
    w, h = image.size
    return ImageStat.Stat(image.crop((int(left * w), int(top * h), int(right * w), int(bottom * h)))).mean[0]


def _each_level(mcp):
    """The frame rate and the sea's GPU time in the view as it is, on each level of the mirror. The frame rate is free. By itself it
    wanders more in a minute than the levels are apart, so they take turns every second, in changing order, and each is compared with
    Off in the same round: how much longer a frame and the sea take (ms), and how sure that is (standard error)."""
    orders = ("Medium,Off,Low,High", "Off,High,Medium,Low", "Low,Medium,High,Off", "High,Low,Off,Medium")
    rounds = []
    for order in orders * 3:                                 # a minute
        rows = [x.split() for x in mcp.run(LEVELS, timeout=60, order=order).strip("|").split("|")]
        rounds.append({x[0]: (1000 * float(x[2]) / int(x[1]), float(x[3]) / max(int(x[4]), 1)) for x in rows})
    mcp.run(SET, timeout=20, pairs="Reflections=Medium")
    mean = lambda values: sum(values) / len(values)
    now = {}
    for how in ("Off", "Low", "Medium", "High"):
        now["fps_" + how.lower()] = round(1000 / mean([r[how][0] for r in rounds]), 1)
        if how != "Off":
            for what, i in (("frame", 0), ("sea", 1)):
                more = [r[how][i] - r["Off"][i] for r in rounds]
                error = (sum((x - mean(more)) ** 2 for x in more) / (len(more) - 1) / len(more)) ** 0.5
                now[f"{what}_ms_{how.lower()}"] = f"+{mean(more):.2f} ±{error:.2f}"
    return now


def _shore_mirror(mcp, scene, folder):
    """(faults, numbers): ground and trees in the sea's mirror, and the frame rate on each level."""
    _mirrors(mcp, scene, folder, (("trees", scene.eye, scene.target), ("land", (0, 3, 70), (0, 1, -20)), ("along", (-45, 3, 14), (40, 1, 0))))
    mcp.run(AIM, timeout=20, place=scene.place, eye=scene.eye, target=scene.target)
    mcp.run(FPS, fps=1000)
    try:
        now = _each_level(mcp)
    finally:
        mcp.run(FPS, fps=60)
    pictures = {}
    for how in ("Off", "Medium"):
        mcp.run(SET, timeout=20, pairs="Reflections=" + how)
        mcp.run(WAIT, timeout=60, ticks=30)
        pictures[how] = mcp.picture()
    now["mirror_differs"] = round(_difference(pictures["Medium"], pictures["Off"]), 2)
    return [], now


def _open_boat(mcp, scene, folder):
    """(faults, numbers): the sea stays out of an open boat, at rest and under way, and comes in when its rail is under.
    WMS_BOAT: a grid's file to look at instead, WMS_SEA: heights of the sea in that grid (m); then only pictures and numbers."""
    file, faults, now = os.environ.get("WMS_BOAT", ""), [], {}
    file = file and Path(file).read_text(encoding="utf-8")
    heights = [float(x) for x in os.environ.get("WMS_SEA", "1.25").split(",")] if file else [1.25]
    read = lambda: dict(x.split("=", 1) for x in mcp.run(HOLD, timeout=30).split("|"))
    mcp.run(OPEN_BOAT, timeout=90, place=scene.place, file=file, sea=heights[0])
    mcp.run(WAIT, timeout=90, ticks=600)                     # its shaders, and the hull is read

    def shot(name, eye, target):
        mcp.run(AIM, timeout=20, place=scene.place, eye=eye, target=target)
        mcp.run(WAIT, timeout=60, ticks=30)
        (folder / f"{name}.jpg").write_bytes(mcp.picture())

    for n, sea in enumerate(heights):
        tag = f"_{n}" if n else ""
        if n:
            mcp.run(SINK, timeout=60, place=scene.place, sea=sea)
        now.update({k + tag: v for k, v in read().items()})
        for on in ("true", "false"):
            mcp.run(SET, timeout=20, pairs="DryRooms=" + on)
            off = "" if on == "true" else "_off"
            shot("rest" + tag + off, scene.eye, scene.target)
            shot("into" + tag + off, (0.5, 11, 5), (0, 0, 0))
        mcp.run(SET, timeout=20, pairs="DryRooms=true")
        if not n:
            _mirrors(mcp, scene, folder, (("side", (0, 4, 20), (0, 0.5, 0)), ("close", (2, 2.2, 8), (0, 0, 0))))
    if now["dry_failed"] == "True":
        faults.append("dry rooms switched themselves off")
    if not file:
        if now["hold"] != "True": faults.append("the sea stands in an open boat whose rail is above it")
        mcp.run(SET, timeout=20, pairs="Flooding=false")     # at once, not over its rail bit by bit: that is the scene "flooding"
        mcp.run(SINK, timeout=60, place=scene.place, sea=4)
        now["hold_sunk"] = read()["hold"]
        if now["hold_sunk"] != "False": faults.append("its rail is under the sea, and it is still dry inside")
        mcp.run(SINK, timeout=60, place=scene.place, sea=heights[0])
        mcp.run(SET, timeout=20, pairs="Flooding=true")
    else:
        mcp.run(SINK, timeout=60, place=scene.place, sea=heights[0])
    mcp.run(SET, timeout=20, pairs="HullWater=true")
    speed = float(os.environ.get("WMS_SPEED", "8.65")) if file else 8.65
    ahead = 1 if speed > 0 else -1
    mcp.run(SAIL, timeout=20, place=scene.place, eye=scene.eye, target=scene.target, speed=speed)
    mcp.run(WAIT, timeout=90, ticks=900)
    for name, eye, target in (("over", (17 * ahead, 18, 0), (5 * ahead, 0, 0)), ("bow", (17 * ahead, 5, 10), (4 * ahead, 0.5, 0)), ("side", (0, 4, 17), (0, 0.5, 0)), ("stern", (-19 * ahead, 7, 7), (0, 0, 0)), ("deck", (6 * ahead, 9, 7), (0, 0.5, 0))):
        mcp.run(ALONG, timeout=30, eye=eye, target=target)
        (folder / f"sail_{name}.jpg").write_bytes(mcp.picture())
    sailing = read()
    now["hold_sailing"], now["speed_sailing"] = sailing["hold"], sailing["speed"]
    if not 0.8 < float(sailing["speed"]) / abs(speed) < 1.3: faults.append("the boat does not sail")
    if not file and now["hold_sailing"] != "True": faults.append("under way the sea stands in the open boat")
    mcp.run(FPS, fps=1000)
    try:
        for on in ("true", "false"):
            mcp.run(SET, timeout=20, pairs="DryRooms=" + on)
            mcp.run(WAIT, timeout=90, ticks=700)
            now["fps_dry" if on == "true" else "fps_plain"] = dict(x.split("=", 1) for x in mcp.run(HULL, timeout=20).split("|"))["fps"]
        now.update(_each_level(mcp))                         # as fps_plain
    finally:
        mcp.run(FPS, fps=60)
    return faults, now


def _dry_room(mcp, scene, folder):
    """(faults, numbers): no water in the room, the waterline on its window, the sea back when the door opens."""
    faults = []
    read = lambda: dict(x.split("=", 1) for x in mcp.run(DRY, timeout=20).split("|"))
    for _ in range(25):                                      # two more shaders compile first
        now = read()
        if now["camera_dry"] == "True" or now["dry_failed"] == "True":
            break
        mcp.run(WAIT, timeout=60, ticks=120)
    if now["camera_dry"] != "True":
        return ["the room was not found, or its shaders are not there"], now
    inside, wall, low = (-2.5, 0.3, 0), (-9, -1.7, 0), (-2, -1.7, 0)
    window, out, outside, above = (6, 0.3, 0), (6, -1.7, 0), (17, -2.5, 5), (15, 5, 6)

    def shot(name, eye, target, settings):
        mcp.run(SET, timeout=20, pairs=settings)
        mcp.run(AIM, timeout=20, place=scene.place, eye=eye, target=target)
        mcp.run(WAIT, timeout=60, ticks=40)
        picture = mcp.picture()
        (folder / f"{name}.jpg").write_bytes(picture)
        return picture

    marked, plain = "DebugView=Underwater;DryRooms=", "DebugView=None;DryRooms="
    mirrors = mcp.run(MIRRORS, timeout=20).strip()
    now["wall_off"] = _wet(shot("wall_marked_off", low, wall, marked + "false"), 0.1, 0.9)
    now["wall"] = _wet(shot("wall_marked", low, wall, marked + "true"), 0.1, 0.9)
    line = shot("window_marked", inside, window, marked + "true")
    now["window_top"], now["window_low"] = _wet(line, 0.2, 0.35), _wet(line, 0.63, 0.73)
    for name, eye, target in (("window", inside, window), ("window_low", low, out), ("wall", low, wall), ("outside", outside, (0, -1, 0)), ("above", above, (2, -1, 0))):
        for on in ("true", "false"):
            picture = shot(name + ("" if on == "true" else "_off"), eye, target, plain + on)
            if (name, on) == ("window", "true"):
                now["window_black"] = _black(picture, 0.4, 0.47, 0.6, 0.52)     # eye level, where the crests are
                now["window_line"] = _dip(picture, 0.38, 0.47, 0.62, 0.53)
                now["window_line_no_ssr"] = _dip(shot("window_no_ssr", eye, target, plain + "true;Reflections=Off"), 0.38, 0.47, 0.62, 0.53)
                shot("window_ssr", eye, target, f"DebugView=Reflections;DryRooms=true;Reflections={mirrors}")      # what the sea mirrors from the screen
                shot("window_shadow", eye, target, "DebugView=ShadowTerm;DryRooms=true")
                mcp.run(SET, timeout=20, pairs="Reflections=" + mirrors)
            if (name, on) == ("window_low", "true"):
                now["window_low_line"] = _dip(picture, 0.38, 0.355, 0.62, 0.43)
    for on in ("false", "true"):                             # what it costs, at the window
        mcp.run(SET, timeout=20, pairs=plain + on)
        mcp.run(AIM, timeout=20, place=scene.place, eye=low, target=out)
        mcp.run(WAIT, timeout=60, ticks=660)
        now["ms_dry" if on == "true" else "ms_off"] = _look(mcp)["ms"]
    mcp.run(SET, timeout=20, pairs="Flooding=false")         # else it fills bit by bit: that is the scene "flooding"
    now["door"] = mcp.run(DOOR, timeout=60).strip()
    now["wall_door_open"] = _wet(shot("wall_marked_door_open", low, wall, marked + "true"), 0.1, 0.9)
    now["dry_failed"] = read()["dry_failed"]
    if now["wall_off"] < 0.8: faults.append("without dry rooms the wall is not marked as under water: this scene proves nothing")
    if now["wall"] > 0.01: faults.append(f"water between the camera and the wall of a dry room ({now['wall']:.0%} of the picture)")
    if now["window_top"] > 0.01: faults.append(f"water above the waterline in the window ({now['window_top']:.0%})")
    if now["window_low"] < 0.8: faults.append(f"no water below the waterline in the window ({now['window_low']:.0%})")
    if now["window_black"] > 0.001: faults.append(f"a black line in the window ({now['window_black']:.2%})")
    for key in ("window_line", "window_low_line"):
        if now[key][0] < 0.75: faults.append(f"a dark band along the waterline in the window ({key} {now[key][0]})")
        elif now[key][1] < 0.6: faults.append(f"dark dashes on the waterline in the window ({key} {now[key][1]})")
    if now["door"] != "Open": faults.append(f"the door did not open ({now['door']})")
    elif now["wall_door_open"] < 0.8: faults.append("the door is open and the room still dry")
    if now["dry_failed"] == "True": faults.append("dry rooms switched themselves off")
    return faults, now


def _boat_windows(mcp, scene, folder):
    """(faults, numbers): water behind a boat's window for an eye over the sea, and its tint below the waterline from outside."""
    faults, now = [], {}
    now["ground"] = mcp.run(HULL_WINDOWS, timeout=90).strip()
    mcp.run(AIM, timeout=20, place="hull", eye=(-15, 8, 0), target=(6.2, -0.5, 0))      # rooms are only read near the camera
    mcp.run(WAIT, timeout=90, ticks=600)                     # its shaders, and the hull is read
    now.update(dict(x.split("=", 1) for x in mcp.run(HOLD, timeout=30).split("|")))
    if now["hold"] != "True":
        return ["the sea stands in the open boat: this scene proves nothing"], now

    def shot(name, eye, target, settings="DebugView=None"):
        mcp.run(SET, timeout=20, pairs=settings)
        mcp.run(AIM, timeout=20, place="hull", eye=eye, target=target)
        mcp.run(WAIT, timeout=60, ticks=40)
        picture = mcp.picture()
        (folder / f"{name}.jpg").write_bytes(picture)
        return picture

    over, window = (-3.5, 7, 0), (6.2, -0.5, 0)
    views = (("over", over, window), ("rail", (-15, 8, 0), window), ("just_over", (-3, 4.6, 0), window), ("hold", (-3, 0.8, 0), window),
             ("outside", (16, 3.5, 2), window), ("outside_far", (32, 6, 6), window), ("outside_low", (13, 1, 1), window), ("below", (15, -3, 3), window))
    under = (0.4, 0.5, 0.55, 0.58)                           # in "outside_low": the window below the waterline
    seen = {name: shot(name, eye, target) for name, eye, target in views}
    now["tint"] = mcp.run(TINT, timeout=20, on=False).strip()
    for name, eye, target in views[4:]:
        seen[name + "_no_tint"] = shot(name + "_no_tint", eye, target)
    now["tinted"] = round(_light(seen["outside_low"], *under) / _light(seen["outside_low_no_tint"], *under), 2)
    if now["tinted"] > 0.93: faults.append(f"the window has no tint below the waterline ({now['tinted']})")
    now["tint"] += ", " + mcp.run(TINT, timeout=20, on=True).strip()
    now["over_wet"] = _wet(shot("over_marked", over, window, "DebugView=Underwater"), 0.54, 0.6)      # behind the glass, below the waterline
    mcp.run(SET, timeout=20, pairs="DebugView=None")
    if now["over_wet"] < 0.8: faults.append(f"from over the hold no water behind the window ({now['over_wet']:.0%})")
    now["failed"] = mcp.run('Console.Write((bool)Static("Bridge.DryRooms", "Failed") || (bool)Static("Render.DryWater", "failed") || (bool)Static("Render.GlassMap", "failed"));', timeout=20).strip()
    if now["failed"] != "False": faults.append("dry rooms or the glass in water switched themselves off")
    mcp.run(FPS, fps=1000)
    try:
        mean = lambda values: sum(values) / len(values)
        for name, eye, target in (views[0], views[4]):       # they take turns, as in _each_level
            mcp.run(AIM, timeout=20, place="hull", eye=eye, target=target)
            rounds = []
            for order in ("on,no_tint,no_rooms", "no_rooms,on,no_tint", "no_tint,no_rooms,on") * 4:
                rows = [x.split() for x in mcp.run(WINDOW_COST, timeout=60, order=order).strip("|").split("|")]
                rounds.append({x[0]: (1000 * float(x[2]) / int(x[1]), float(x[3]) / max(int(x[4]), 1)) for x in rows})
            now[f"{name}_fps"] = round(1000 / mean([r["on"][0] for r in rounds]), 1)
            for how in ("no_tint", "no_rooms"):
                now[f"{name}_fps_{how}"] = round(1000 / mean([r[how][0] for r in rounds]), 1)
                for what, i in (("frame", 0), ("sea", 1)):
                    more = [r["on"][i] - r[how][i] for r in rounds]
                    error = (sum((x - mean(more)) ** 2 for x in more) / (len(more) - 1) / len(more)) ** 0.5
                    now[f"{name}_{what}_ms_over_{how}"] = f"{mean(more):+.2f} ±{error:.2f}"
    finally:
        mcp.run(FPS, fps=60)
        mcp.run(TINT, timeout=20, on=True)
    return faults, now


def _ship_shadow(mcp, scene, folder):
    """(faults, numbers): pictures of a ship's shadow over more and more water, and what the soft edge on the seabed costs: with everything (and once more
    a second later: the edge must have moved), with that edge hard, and with the surface's own shadow in the water, too."""
    faults, now = [], {}

    def shot(name, eye, target):
        mcp.run(AIM, timeout=20, place="ship", eye=eye, target=target)
        mcp.run(WAIT, timeout=60, ticks=60)
        picture = mcp.picture()
        (folder / f"{name}.jpg").write_bytes(picture)
        return picture

    mean = lambda values: sum(values) / len(values)
    over = ((-8, 24, -32), (-5, 0, -2))                      # the sun's glitter out of the way
    for name, spot, view in (("shallow", 18790, over), ("middle", 20113, over), ("low", 0, over), ("deep", -1, over), ("beside", 18790, ((-6, 13, -24), (-3, 0, -4))), ("diver", 20113, ((-14, -2.5, -18), (-2, -7, 0)))):
        now[name + "_ground"] = mcp.run(SHIP, timeout=60, spot=spot, height=-0.25 if name == "beside" else 9).strip()
        mcp.run(SETTLE, timeout=30, sun=scene.sun)
        mcp.run(AIM, timeout=20, place="ship", eye=view[0], target=view[1])
        mcp.run(WAIT, timeout=60, ticks=720)                 # until the ground there has its shape: at first it is a hill where the sea should be
        shot(name, *view)
        states = [mcp.run(SHADE, timeout=20, part=part, on=True).strip() for part in ("SeaShade", "SeabedShade")]
        if states != ["2 False"] * 2:
            faults.append(f"the shade in the water or the one on the seabed is not there ({states})")
            break
        shot(name + "_later", *view)
        mcp.run(SHADE, timeout=20, part="SeabedShade", on=False)
        shot(name + "_hard", *view)
        if name != "diver":
            mcp.run(SHADE, timeout=20, part="SeaShade", on=False)
            shot(name + "_off", *view)
            mcp.run(SHADE, timeout=20, part="SeaShade", on=True)
        mcp.run(SHADE, timeout=20, part="SeabedShade", on=True)
        if name not in ("shallow", "middle", "deep", "diver"): continue
        mcp.run(FPS, fps=1000)
        try:                                                 # they take turns, as in _each_level
            rounds = []
            for order in ("on,off", "off,on") * 8:
                rows = [x.split() for x in mcp.run(SHADE_COST, timeout=60, order=order).strip("|").split("|")]
                rounds.append({x[0]: (1000 * float(x[2]) / int(x[1]), float(x[3]) / max(int(x[4]), 1)) for x in rows})
            for how in ("on", "off"):
                now[f"{name}_fps_{how}"] = round(1000 / mean([r[how][0] for r in rounds]), 1)
            for what, i in (("frame", 0), ("sea", 1)):
                more = [r["on"][i] - r["off"][i] for r in rounds]
                error = (sum((x - mean(more)) ** 2 for x in more) / (len(more) - 1) / len(more)) ** 0.5
                now[f"{name}_{what}_ms_more"] = f"{mean(more):+.2f} ±{error:.2f}"
        finally:
            mcp.run(FPS, fps=60)
            mcp.run(SHADE, timeout=20, part="SeabedShade", on=True)
    return faults, now


def _flooding(mcp, scene, folder):
    """(faults, numbers): the room fills through its door bit by bit, drains when that is shut again, and fills to the sea when a block breaks.
    The simulation shows the water that bursts in (D22); how fast it fills is Flood.cs's either way."""
    faults, now, inside = [], {}, (-2.5, 1.2, 0)
    read = lambda: dict(x.split("=", 1) for x in mcp.run(FLOOD, timeout=20).split("|"))
    for _ in range(25):                                      # its shaders, and ten seconds until a hole counts as one
        now = read()
        if now["dry"] == "True" or now["flood_failed"] == "True":
            break
        mcp.run(WAIT, timeout=60, ticks=120)
    if now["dry"] != "True":
        return ["the room was not found, or it is not dry at first"], now
    mcp.run(WAIT, timeout=90, ticks=900)

    def shot(name, eye=inside, target=(6, -1.2, 0)):
        mcp.run(AIM, timeout=20, place=scene.place, eye=eye, target=target)
        (folder / f"{name}.jpg").write_bytes(mcp.picture())

    def follow(name, seconds, done):
        """What it holds, about once a second, until done(reading)."""
        held, bursts = [], 0
        for n in range(seconds):
            state = read()
            held.append(float(state["water"]))
            bursts += state["burst"] == "True"
            if n % 3 == 0: shot(f"{name}_{n:02}")
            if done(state): break
            mcp.run(WAIT, timeout=30, ticks=40)
        now[name] = [round(x) for x in held]
        now[name + "_burst"] = f"{bursts} of {len(held)} readings"
        if not bursts and name != "door_shut": faults.append(f"{name}: the simulation did not show the water that came in")
        return held, state

    shot("before")
    mcp.run(SHUT, timeout=20, open=True)
    held, state = follow("door_open", 12, lambda s: float(s["water"]) > 90)
    now["holds"] = state["holds"]
    if max(held) < 60: faults.append(f"the door is open under water, and only {max(held):.0f} m3 came in")
    if any(b > a + 60 for a, b in zip(held, held[1:])): faults.append("it filled at a stroke")
    shot("stands", inside, (-1, -4, -3))
    shot("into", (0, 2.5, 3), (2, -4, -3))
    shot("under", (-2.5, float(state["level"]) - 5 - 0.6, 0), (6, 0, 0))
    mcp.run(SHUT, timeout=20, open=False)
    mcp.run(WAIT, timeout=30, ticks=120)
    held, state = follow("door_shut", 40, lambda s: s["dry"] == "True")
    if any(b > a + 1 for a, b in zip(held[1:], held[2:])): faults.append("it goes on filling with the door shut")
    if state["dry"] != "True": faults.append(f"it did not drain ({held[-1]:.0f} m3 left)")
    shot("drained")
    if mcp.run(HOLE, timeout=30, at=scene.hole).strip() != "True": faults.append("the block did not break")
    # All the sea's (a ceiling under water: no room any more), or a room that stands as high as the sea, which its swell moves on. dry: not
    # noticed yet. Not by what the room holds: it reaches up over the sea
    up = lambda s: s["dry"] != "True" and s["burst"] != "True" and (s["rooms"] == "0" or float(s["level"]) > float(s["sea"]) - 0.3)
    held, state = follow("hole", 60, up)
    if sum(x > 0 for x in held) < 5: faults.append("through the hole it filled at a stroke")
    now["hole_level"], now["hole_sea"] = state["level"], state["sea"]
    if not up(state): faults.append("with a hole in it, it did not fill up to the sea")
    shot("full")
    shot("full_outside", (-17, 3, 8), (0, -2, 0))
    now["flood_failed"] = read()["flood_failed"]
    if now["flood_failed"] == "True": faults.append("the flooding switched itself off")
    mcp.run(FPS, fps=1000)
    try:                                                     # the frame rate at the window once it is over
        mcp.run(AIM, timeout=20, place=scene.place, eye=inside, target=(6, -1.2, 0))
        mcp.run(WAIT, timeout=90, ticks=700)
        now["fps_full"] = dict(x.split("=", 1) for x in mcp.run(HULL, timeout=20).split("|"))["fps"]
    finally:
        mcp.run(FPS, fps=60)
    return faults, now


def _water_hole(mcp, scene, folder):
    """(faults, numbers): a block breaks across the waterline. Pictures from inside and outside while the sea runs in and after that; whether there is
    a gap between the two is judged by eye. Fails when no water bursts in, or the drawing knows of no hole in the wall."""
    faults, now = [], {}
    read = lambda: dict(x.split("=", 1) for x in mcp.run(FLOOD, timeout=20).split("|"))
    for _ in range(25):                                      # as in _flooding
        now = read()
        if now["dry"] == "True" or now["flood_failed"] == "True":
            break
        mcp.run(WAIT, timeout=60, ticks=120)
    if now["dry"] != "True":
        return ["the room was not found, or it is not dry at first"], now
    mcp.run(WAIT, timeout=90, ticks=900)
    views = {"in": (scene.eye, scene.target), "out": ((-14, 2.6, 4.5), (-5, -0.3, 0)), "near": ((-10, 1.9, -2.2), (-4.5, -0.8, 0))}

    def shot(name):
        for view, (eye, target) in views.items():
            mcp.run(AIM, timeout=20, place=scene.place, eye=eye, target=target)
            (folder / f"{name}_{view}.jpg").write_bytes(mcp.picture())

    shot("before")
    if mcp.run(HOLE, timeout=30, at=scene.hole).strip() != "True":
        return ["the block did not break"], now
    seen, bursts, holes = [], 0, 0
    for n in range(24):
        state = read()
        seen.append(f"{float(state['level']):.2f}/{float(state['sea']):.2f}")
        bursts += state["burst"] == "True"
        holes = max(holes, int(state["holes"]))
        shot(f"{n:02}_{'burst' if state['burst'] == 'True' else 'calm'}")
        if state["flood_failed"] == "True":
            break
        mcp.run(WAIT, timeout=30, ticks=60)
    now = {**state, "level_and_sea": seen, "bursts": f"{bursts} of {len(seen)} readings", "holes": holes}
    if state["flood_failed"] == "True": faults.append("the flooding switched itself off")
    if not bursts: faults.append("the simulation did not show the water that came in")
    if not holes: faults.append("the room's hole was not found: nothing joins its water to the sea's")
    return faults, now


def _looks_dry(folder, name):
    """The picture from in the hold, its lower half: water leaves 4 to 12 times as much blue as red, the bare steel 1.3 to 1.9 times."""
    from PIL import Image, ImageStat
    red, _, blue = ImageStat.Stat(Image.open(next(folder.glob(name + "*_in.jpg"))).convert("RGB").crop((0, 450, 1440, 900))).mean
    return blue < 2.5 * max(red, 1)


def _white(picture):
    """How much of its lower part is as bright as foam (%). The sun's glitter counts, too."""
    from PIL import Image
    grey = Image.open(picture).convert("RGB").crop((0, 330, 1440, 900)).getchannel("R")
    return 100 * sum(grey.histogram()[130:]) / (grey.size[0] * grey.size[1])


def _told(mcp, script):
    return dict(x.split("=", 1) for x in mcp.run(script, timeout=20).split("|"))


def _afloat(mcp, off=2):
    """(faults, how she lies): waits until the ship floats by herself, her holds dry and sealed. off: m her middle may lie over or under the sea."""
    for _ in range(25):                                      # as in _flooding
        state, at = _told(mcp, FLOOD), _told(mcp, FERRY_LIES)
        if state["dry"] == "True" and at["sealed"] == "True,True" or state["flood_failed"] == "True":
            break
        mcp.run(WAIT, timeout=60, ticks=120)
    if state["dry"] != "True" or at["sealed"] != "True,True":
        return [f"its holds are not dry and sealed at first ({state}, {at})"], at
    mcp.run(WAIT, timeout=90, ticks=600)
    at = _told(mcp, FERRY_LIES)
    return [f"it does not float with its middle near the waterline ({at})"] if abs(float(at["height"])) > off or abs(float(at["bow"])) > 10 else [], at


def _hole(mcp, blast, hold):
    """Breaks the block at the waterline of this hold, or lets an explosion do it."""
    x = 8 if hold == "fore" else 5 if blast else 3
    y = int(mcp.run(AT_SEA, timeout=20, x=8 if hold == "fore" else 3, low=1, high=3).split()[0])
    if blast:
        return mcp.run(BLAST, timeout=30, at=(x, y, 0 if hold == "fore" else 2), radius=4 if hold == "fore" else 9, damage=8000 if hold == "fore" else 200000)
    return mcp.run(HOLE, timeout=30, at=(x, y, 0))


UNDER_AFTER = 2           # s: a room's burst that still runs calms down first (1.3 s)
WATCHED = False        # run.py --watch: the films' camera, but no film


def _film(mcp, scene, folder):
    """(faults, numbers): the ship of `sinking` or `blast` goes down in one shot, tests/out/<scene>/<scene>.mp4 at the game's speed. Judges nothing but that she went under."""
    wrong, at = _afloat(mcp)
    if wrong: return wrong, {"afloat": at}
    frames = folder / "frames"
    frames.mkdir()
    mcp.run(FILMER, timeout=20, folder="" if WATCHED else str(frames), dives=scene.film == "dives", diver=scene.film == "diver", size=(0, 0, 0), spot=0)
    try:
        mcp.run(WAIT, timeout=30, ticks=120)
        _hole(mcp, scene.blast, "fore")
        for _ in range(90):
            mcp.run(WAIT, timeout=30, ticks=30)
            if float((at := _told(mcp, FERRY_LIES))["fore"]) > (0.25 if scene.blast else 0.9): break
        _hole(mcp, scene.blast, "aft")
        for n in range(120):
            mcp.run(WAIT, timeout=30, ticks=30)
            at = _told(mcp, FERRY_LIES)
            # From above until the foam she leaves is gone, too
            if float(at["height"]) < -34 if scene.film == "dives" else float(at["height"]) < -20 and float(mcp.run(FOAM, timeout=20)) < 0.07: break
    finally:
        taken = int(mcp.run(FILMED, timeout=30))
    seconds = 0 if WATCHED else _video(frames, folder / f"{scene.name}.mp4")
    now = {"pictures": taken, "seconds": seconds, "sank": at["height"]}
    return ([] if float(at["height"]) < -20 else [f"she did not go under ({at['height']} m)"]), now


def _film_liner(mcp, scene, folder):
    """(faults, numbers): the ship of 200 m, holed ahead and then aft, goes down in one film, tests/out/<scene>/<scene>.mp4. Judges that she floods and sinks, and that the sea closes over her in simulated water."""
    wrong, at = _afloat(mcp, 6)
    if wrong: return wrong, {"afloat": at}
    now, way, faults, bursts, sinks, left = {"afloat": at}, [], [], 0, 0, 1
    frames = folder / "frames"
    frames.mkdir()
    mcp.run(FILMER, timeout=20, folder="" if WATCHED else str(frames), dives=False, diver=False, size=(200, 17.5, 20), spot=161)
    began, holed = time.monotonic(), []
    try:
        mcp.run(WAIT, timeout=30, ticks=120)
        for hold, x in (("fore", 62), ("aft", 28)):
            y = int(mcp.run(AT_SEA, timeout=20, x=x + 2, low=3, high=5).split()[0])
            holed.append(f"{hold}: {mcp.run(RAZE, timeout=30, **{'from': (x, y - 1, 0), 'to': (x + 5, y, 0)}).strip()} blocks at row {y}")
            for n in range(80 if hold == "fore" else 160):
                mcp.run(WAIT, timeout=60, ticks=60)
                state, at = _told(mcp, FLOOD), _told(mcp, FERRY_LIES)
                bursts, sinks = bursts + (state["burst"] == "True"), sinks + (state["sinks"] == "True")
                way.append(f"{time.monotonic() - began:.0f} s: {float(at['height']):.1f} m, top {float(at['top']):.0f}, bow {float(at['bow']):.0f}, heel {float(at['heel']):.0f}, {float(at['speed']):.1f} m/s, fore {float(at['fore']) * 100:.0f} %, aft {float(at['aft']) * 100:.0f} %, "
                           + ("burst" if state["burst"] == "True" else "under" if state["sinks"] == "True" else "-"))
                if state["flood_failed"] == "True": faults.append("the flooding switched itself off"); break
                if hold == "fore" and float(at["fore"]) > 0.9: break
                if float(at["top"]) < -3 and (left := float(mcp.run(FOAM, timeout=20))) < 0.07: break
            if faults or float(at["top"]) < -3: break
    finally:
        taken = int(mcp.run(FILMED, timeout=30))
    seconds = 0 if WATCHED else _video(frames, folder / f"{scene.name}.mp4")
    now.update({"holes": holed, "way": way, "bursts": f"{bursts} readings", "goes under": f"{sinks} readings", "foam left": left, "pictures": taken, "seconds": seconds, "sank": at["height"]})
    if float(at["top"]) > -3: faults.append(f"she did not go under (her highest corner is at {at['top']} m)")
    if not sinks: faults.append("the simulation did not show the sea closing over her")
    return faults, now


def _under_in_time(text):
    """(faults, seconds): from the log, how long after the sea began to close over a ship the water around all of it was simulated. Once per ship."""
    at = lambda line: sum(float(x) * s for x, s in zip(re.search(r" (\d+):(\d+):([\d.]+) - ", line).groups(), (3600, 60, 1)))
    began, waits, faults = None, [], []
    for line in text.splitlines():
        if "] Hull water: the sea closes over '" in line:
            if began is not None: waits.append(None)
            began = at(line)
        elif "] Hull water: a ship goes under; box" in line:
            if began is None: faults.append("the water around a sinking ship began anew half way")
            else: waits.append(round(at(line) - began, 1))
            began = None
    if began is not None: waits.append(None)
    late = [x for x in waits if x is None or x > UNDER_AFTER]
    if late: faults.append(f"the water around a sinking ship came late or not at all (after {', '.join('never' if x is None else f'{x} s' for x in late)}; {UNDER_AFTER} s are allowed)")
    if not waits: faults.append("the sea closed over no ship")
    return faults, waits


# What the test takes out of the sea in no time the Water Mod takes for something that leaves it, and it makes its puffs there: at each block of a ship that
# falls at more than 5 m/s when it next looks. So it is held up in the air for so long first; a ship close over the waves, as the mod looks at her blocks
# only while her middle is no further from the sea than her corners are from her middle
HELD = 240                # ticks
FALL_AFTER = 0.3          # s: from when the plugin sees her fall until she touches (Fall.Lead)


def _falls_in_time(text):
    """(faults, seconds): from the log, how long after a ship was seen to fall into the sea the water around her was simulated."""
    at = lambda line: sum(float(x) * s for x, s in zip(re.search(r" (\d+):(\d+):([\d.]+) - ", line).groups(), (3600, 60, 1)))
    began, waits = None, []
    for line in text.splitlines():
        if "] Hull water: '" in line and "falls into the sea" in line:
            if began is not None: waits.append(None)
            began = at(line)
        elif "] Hull water: a ship falls into the sea; box" in line and began is not None:
            waits.append(round(at(line) - began, 2))
            began = None
    if began is not None: waits.append(None)
    late = [x for x in waits if x is None or x > FALL_AFTER]
    return [f"the water around a falling ship came late or not at all (after {', '.join('never' if x is None else f'{x} s' for x in late)}; {FALL_AFTER} s are allowed)"] if late else [], waits


def _ship_fall(mcp, scene, folder, log):
    """(faults, numbers): a ship that floats by herself is lifted and dropped, level and bow first; a film of each, and the frame rate at rest and while she falls in."""
    wrong, at = _afloat(mcp)
    if wrong: return wrong, {"afloat": at}
    faults, now = [], {"afloat": at}
    rate = lambda ticks: float(_told(mcp, RATE.replace("$ticks$", str(ticks)))["fps"])
    for name, eye, target, height, bow in (("level", scene.eye, scene.target, 12, 3), ("bowfirst", scene.eye, scene.target, 12, -25), ("near", (4, 1.8, -20), (0, 2.5, 0), 12, 3), ("below", (0, -5, -24), (0, -2, 0), 12, 3)):
        frames, start = folder / "frames" / name, log.stat().st_size
        frames.mkdir(parents=True)
        mcp.run(AIM, timeout=20, place=scene.place, eye=eye, target=target)
        mcp.run(WAIT, timeout=60, ticks=240)
        mcp.run(DROP_SHIP, timeout=30, place=scene.place, height=height, bow=bow, hold=HELD)
        mcp.run(SHOOT, timeout=20, folder=str(frames), eyes=False)
        mcp.run(DROP_SHIP, timeout=20, place=scene.place, height=height, bow=bow, hold=0)
        lies = []
        for _ in range(16):
            mcp.run(WAIT, timeout=60, ticks=45)
            lies.append(_told(mcp, FERRY_LIES)["height"])
        seen, state = _told(mcp, SHOT), _told(mcp, FLOOD)
        _video(frames, folder / f"{name}.mp4")
        wrong, waits = _falls_in_time(log.read_bytes()[start:].decode("utf-8", "replace"))
        now[name] = {"pictures": seen["taken"], "puffs": seen["puffs"], "simulated after": waits, "her middle": ", ".join(lies)}
        faults += [f"{name}: {x}" for x in wrong]
        if len(waits) != 1: faults.append(f"{name}: she fell once, the plugin saw {len(waits)} falls")
        if seen["puffs"] != "0": faults.append(f"{name}: the mod's puffs show too, as if she left the sea")
        if state["flood_failed"] == "True": faults.append(f"{name}: hull water switched itself off"); break
        mcp.run(WAIT, timeout=60, ticks=600)
    # What it costs, with no pictures taken: at rest, then from just before she touches
    mcp.run(AIM, timeout=20, place=scene.place, eye=scene.eye, target=scene.target)
    mcp.run(FPS, fps=1000)
    try:
        mcp.run(WAIT, timeout=60, ticks=240)
        now["fps at rest"] = rate(240)
        mcp.run(DROP_SHIP, timeout=30, place=scene.place, height=12, bow=3, hold=HELD)
        mcp.run(WAIT, timeout=60, ticks=80)
        now["fps while she falls in"] = [rate(60) for _ in range(5)]
    finally:
        mcp.run(FPS, fps=60)
    return faults, now


def _film_drops(mcp, scene, folder, faults, now, name, eye, target, drops, eyes=False, settings="Splashes=true", ours=True):
    """A film of things that fall into the sea one after the other: each must make a splash of the plugin's and no puff of the mod's."""
    frames = folder / "frames" / name
    frames.mkdir(parents=True)
    mcp.run(SWEEP, timeout=20)
    mcp.run(SET, timeout=20, pairs=settings)
    mcp.run(AIM, timeout=20, place=scene.place, eye=eye, target=target)
    mcp.run(WAIT, timeout=60, ticks=420)                 # what fell before is over
    if drops[0][0] == "person": mcp.run(DROP, timeout=30, kind="person", at=drops[0][1], height=drops[0][2], hold=HELD)
    before = _told(mcp, SPLASHES)
    mcp.run(SHOOT, timeout=20, folder=str(frames), eyes=eyes)
    for kind, at, height in drops:
        mcp.run(DROP, timeout=30, kind=kind, at=at, height=height, hold=2)
        mcp.run(WAIT, timeout=60, ticks=270)
    seen, after = _told(mcp, SHOT), _told(mcp, SPLASHES)
    made = int(after["made"]) - int(before["made"])
    _video(frames, folder / f"{name}.mp4")
    now[name] = {"made": made, "drawn": seen["drawn"], "puffs": seen["puffs"], "pictures": seen["taken"]}
    if after["failed"] == "True": faults.append(f"{name}: splashes switched themselves off")
    if ours and (made < len(drops) or int(seen["drawn"]) < 1): faults.append(f"{name}: {len(drops)} things fell in, {made} splashes were made, at most {seen['drawn']} drawn at once")
    if ours and seen["puffs"] != "0": faults.append(f"{name}: the mod's puff shows too")
    if not ours and int(seen["drawn"]) > 0: faults.append(f"{name}: splashes although they are off")


def _splash(mcp, scene, folder):
    """(faults, numbers): what falls into the sea makes a splash of the plugin's and no puff of the mod's; a film of each, and the frame rate with many."""
    faults, now = [], {}
    film = lambda *a, **more: _film_drops(mcp, scene, folder, faults, now, *a, **more)
    if (state := _splashes_ready(mcp))["state"] != "2": return [f"the shaders for splashes are not there ({state})"], state
    eye, target = scene.eye, scene.target
    film("above", eye, target, [("person", (10, 0, 0), 8), ("rock", (12, 0, 0), 12), ("block", (18, 0, 0), 16)])
    film("below", (0, -2.5, 0), (8, -1, 0), [("person", (5, 0, 0), 8), ("rock", (6, 0, 0), 12), ("block", (10, 0, 0), 16)])
    film("eyes", eye, target, [("person", (12, 0, 0), 9)], eyes=True)
    film("before", eye, target, [("person", (10, 0, 0), 8), ("rock", (12, 0, 0), 12)], settings="Splashes=false", ours=False)
    mcp.run(SET, timeout=20, pairs="Splashes=true")
    mcp.run(SWEEP, timeout=20)
    mcp.run(AIM, timeout=20, place=scene.place, eye=eye, target=target)
    mcp.run(WAIT, timeout=60, ticks=480)
    mcp.run(FPS, fps=1000)
    try:
        now["none"] = _told(mcp, RATE.replace("$ticks$", "240"))
        mcp.run(DROP, timeout=30, kind="hail", at=(18, 0, 0), height=8, hold=0)
        mcp.run(WAIT, timeout=60, ticks=90)
        now["hail"] = _told(mcp, RATE.replace("$ticks$", "150"))
        (folder / "hail.jpg").write_bytes(mcp.picture())
    finally:
        mcp.run(FPS, fps=60)
        mcp.run(SWEEP, timeout=20)
    if int(now["hail"]["splashes"]) < 12: faults.append(f"24 rocks fell in, at most {now['hail']['splashes']} splashes were drawn")
    return faults, now


def _splashes_ready(mcp):
    for _ in range(40):
        if (state := _told(mcp, SPLASHES))["state"] in "23": break
        mcp.run(WAIT, timeout=60, ticks=60)
    return state


def _splash_night(mcp, scene, folder):
    """(faults, numbers): the same at night, ahead of a boat in the light of its lamps, seen from beside, against the lamps and from under water; then behind it,
    where no lamp shines. What a splash adds to the picture: much in the light, next to nothing in the dark."""
    faults, now = [], {}
    if (state := _splashes_ready(mcp))["state"] != "2": return [f"the shaders for splashes are not there ({state})"], state
    ahead, behind = [("person", (23, 0, 2), 8), ("rock", (26, 0, -2), 12), ("block", (31, 0, 1), 16)], [("person", (-32, 0, -4), 8), ("rock", (-30, 0, -6), 12)]
    # Where to look for it: against the lamps only over the horizon, where their glitter on the waves is not
    where = {"beside": (0.35, 0.25, 0.8, 0.6), "against": (0.3, 0.1, 0.85, 0.455), "below": (0.3, 0.3, 0.75, 0.75), "dark": (0.3, 0.25, 0.62, 0.6)}
    for name, eye, target, drops in (("beside", scene.eye, scene.target, ahead), ("against", (42, 2.5, 6), (24, 1, 0), ahead), ("below", (25, -3, 11), (26, -1, 0), ahead), ("dark", (-44, 3, 8), (-31, 1, -5), behind)):
        _film_drops(mcp, scene, folder, faults, now, name, eye, target, drops)
        now[name]["adds"] = _adds(folder / "frames" / name, where[name])
    mcp.run(SWEEP, timeout=20)
    if now["beside"]["adds"] < 8: faults.append(f"a splash in the light of lamps does not show ({now['beside']['adds']} of 255)")
    if now["against"]["adds"] < 40: faults.append(f"a splash against the lamps does not glow ({now['against']['adds']} of 255)")
    if now["dark"]["adds"] > now["beside"]["adds"] / 3: faults.append(f"a splash in the dark glows ({now['dark']['adds']} of 255, {now['beside']['adds']} in the light of lamps)")
    return faults, now


def _adds(frames, box):
    """How much brighter the brightest 360 of 36000 points of the picture get than they were at first, at most (0..255). box: the part to look at, in shares."""
    from PIL import Image, ImageChops
    box = [int(b * (240, 150)[i % 2]) for i, b in enumerate(box)]
    shots = [Image.open(f).convert("L").resize((240, 150), Image.BOX).crop(box) for f in sorted(frames.glob("*.jpg"), key=lambda f: int(f.stem))[::3]]
    most = 0
    for shot in shots[1:]:
        more = sorted(ImageChops.subtract(shot, shots[0]).getdata())[-360:]
        most = max(most, sum(more) / len(more))
    return round(most, 1)


def _from_above(mcp, scene, folder):
    """(faults, numbers): what is under the water after a splash and behind a boat, from under water and at once from close above. A person looks at the pictures;
    what must hold is that each thing makes its splash and that its foam shows from above."""
    from PIL import Image
    faults, now = [], {}
    if (state := _splashes_ready(mcp))["state"] != "2": return [f"the shaders for splashes are not there ({state})"], state
    views = {"below": ((20, -2.5, 3), (26, -1.5, 0)), "above": (scene.eye, scene.target)}

    def shot(name, view):
        mcp.run(AIM, timeout=20, place=scene.place, eye=views[view][0], target=views[view][1])
        picture = mcp.picture()
        (folder / f"{name}_{view}.jpg").write_bytes(picture)
        return Image.open(io.BytesIO(picture)).convert("L").resize((96, 60), Image.BOX).crop((24, 12, 72, 54))

    for kind, height, falls in (("person", 8, 77), ("rock", 12, 94), ("block", 16, 108)):
        mcp.run(SWEEP, timeout=20)
        mcp.run(WAIT, timeout=60, ticks=420)
        plain = shot(kind + "_0", "above")
        before = int(_told(mcp, SPLASHES)["made"])
        mcp.run(DROP, timeout=30, kind=kind, at=(26, 0, 0), height=height, hold=HELD if kind == "person" else 2)
        mcp.run(WAIT, timeout=60, ticks=falls + 30)
        for n in (1, 2, 3):
            shot(f"{kind}_{n}", "below")
            foam = shot(f"{kind}_{n}", "above")
            if n == 1:
                adds = sorted(b - a for a, b in zip(plain.getdata(), foam.getdata()))[-40:]
                now[kind] = {"made": int(_told(mcp, SPLASHES)["made"]) - before, "foam adds": round(sum(adds) / len(adds), 1)}
            mcp.run(WAIT, timeout=60, ticks=45)
        if now[kind]["made"] < 1: faults.append(f"{kind}: no splash was made")
        if now[kind]["foam adds"] < 8: faults.append(f"{kind}: from above its foam does not show ({now[kind]['foam adds']} of 255)")
    mcp.run(SWEEP, timeout=20)
    mcp.run(CRUISE, timeout=20, place=scene.place, eye=(-14, 7, 5), target=(-20, -1, 0))
    mcp.run(WAIT, timeout=60, ticks=900)
    for name, eye, target in (("wake_below", (-13, -3, 7), (-20, -1, 0)), ("wake_above", (-14, 7, 5), (-20, -1, 0)), ("side_below", (6, -3, 10), (2, -1, 2)), ("side_above", (6, 6, 9), (2, -1, 2)), ("wake_far", (-30, 12, 0), (-12, 0, 0))):
        mcp.run(ALONG, timeout=30, eye=eye, target=target)
        mcp.run(WAIT, timeout=30, ticks=20)
        (folder / f"{name}.jpg").write_bytes(mcp.picture())
    now["water"] = _told(mcp, WAVES)["shown"]
    if now["water"] != "True": faults.append("the boat under way makes no waves")
    if _told(mcp, SPLASHES)["failed"] == "True": faults.append("splashes or bubbles switched themselves off")
    return faults, now


def _shallow_low(mcp, scene, folder):
    """(faults, numbers): Low's sea over shallow ground with the shade in the water, without it and with it again. A ship's shadow gets soft, and the rest stays
    as light as it was: once the looks for it went on below the ground, and all shallow water got darker."""
    from PIL import Image
    faults, now = [], {}

    def turns(name):
        states = []
        shots = []
        for how in ("on", "off", "again"):
            states.append(mcp.run(SHADE, timeout=20, part="SeaShade", on=how != "off").strip())
            mcp.run(WAIT, timeout=60, ticks=60)
            picture = mcp.picture()
            (folder / f"{name}_{how}.jpg").write_bytes(picture)
            shots.append(list(Image.open(io.BytesIO(picture)).convert("L").resize((48, 30), Image.BOX).crop((0, 12, 48, 30)).getdata()))
        middle = lambda a, b: sorted(x - y for x, y in zip(a, b))[len(a) // 2]
        now[name] = {"darker by": middle(shots[1], shots[0]), "by itself": middle(shots[2], shots[0])}
        if states != ["2 False", "2 True", "2 False"]: faults.append(f"{name}: the shade in the water is not there ({states})")
        if now[name]["darker by"] > 2: faults.append(f"{name}: the shade makes all of the sea darker, by {now[name]['darker by']} of 255")

    mcp.run(WAIT, timeout=60, ticks=300)
    turns("beach")
    for name, spot in (("5m", 18790), ("8m", 20113)):
        now[name + " ground"] = mcp.run(SHIP, timeout=60, spot=spot, height=9).strip()
        mcp.run(SETTLE, timeout=30, sun=scene.sun)
        mcp.run(AIM, timeout=20, place="ship", eye=(-8, 24, -32), target=(-5, 0, -2))
        mcp.run(WAIT, timeout=60, ticks=720)                 # until the ground there has its shape
        turns(name)
    return faults, now


def _presets(mcp, scene, folder):
    """(faults, numbers): the frame rate and the sea's GPU time on each preset, on the open sea, there in the light of the boat's lamps, and beside her under way
    without them. The frame rate is free, and as it wanders by itself the presets take turns; the middle one counts, as the first use of a preset stands still for
    up to two seconds. High and Ultra simulate the ship's water, Low and Medium have the light one; what that costs them is measured, too."""
    orders, names = ("Low,Medium,High,Ultra", "Ultra,High,Medium,Low", "Medium,Ultra,Low,High", "High,Low,Ultra,Medium"), ("Low", "Medium", "High", "Ultra")
    from statistics import median
    faults, now = [], {}

    def turns(what, warm, rounds, orders=orders, names=names):
        rows = [x.split() for order in orders[:rounds] for x in mcp.run(PRESETS, timeout=120, order=order, warm=warm).strip("|").split("|")]
        for how in names:
            its = [r for r in rows if r[0] == how]
            each = [int(r[1]) / float(r[2]) for r in its]
            now[f"{what} {how}"] = {"fps": round(median(each), 1), "each": [round(x, 1) for x in each], "sea_ms": round(median(float(r[3]) / max(int(r[4]), 1) for r in its), 2)}

    mcp.run(AIM, timeout=20, place=scene.place, eye=(0, 12, 30), target=(0, 0, 90))          # the boat lies behind the camera
    mcp.run(FPS, fps=1000)
    try:
        turns("lamps", 45, 3)
        mcp.run(LAMPS, timeout=20, on=False)
        turns("sea", 45, 3)
        mcp.run(CRUISE, timeout=20, place=scene.place, eye=scene.eye, target=scene.target)
        for how in names:
            mcp.run(SET, timeout=20, pairs="Quality=" + how)
            mcp.run(WAIT, timeout=60, ticks=480)
            state = _told(mcp, SHIP_WATER)
            (folder / f"{how.lower()}.jpg").write_bytes(mcp.picture())
            if state["failed"] == "True": faults.append(f"{how}: the ship's water switched itself off")
            elif state["shown"] != "True": faults.append(f"{how}: the ship has no water of ours")
            elif (state["light"] == "True") != (how in ("Low", "Medium")): faults.append(f"{how}: the ship's water is {'light' if state['light'] == 'True' else 'simulated'}")
        turns("ship", 300, 3, ("Low,Low-dry,Medium,Medium-dry,High,Ultra", "Ultra,High,Medium-dry,Medium,Low-dry,Low", "Medium,Low-dry,Ultra,Low,High,Medium-dry"), names + ("Low-dry", "Medium-dry"))
        now["over the calm sea"] = over = _over_sea(mcp, scene)
        if abs(over) > 0.1: faults.append(f"the boat does not stay at her waterline: {over} m over it")
        mcp.run(SET, timeout=20, pairs="Quality=High")
        mcp.run(WAIT, timeout=60, ticks=300)
        try:
            for part, wanted in (("", ("True", "True")), ("HullSpray", ("True", "False")), ("HullWater", ("False", "False"))):
                state = _told(mcp, LEAVE_OUT.replace("$name$", f'"{part}"'))
                now["sweep without " + (part or "nothing")] = state
                if (state["shown"], state["spray"]) != wanted: faults.append(f"the cost sweep without {part or 'nothing'}: water {state['shown']}, spray {state['spray']}")
        finally:
            mcp.run(LEAVE_OUT.replace("$name$", '""'), timeout=30)
    finally:
        mcp.run(FPS, fps=60)
    return faults, now


def _video(frames, out):
    """Pictures named by the game's tick, as a film at the game's speed. Its length (s)."""
    import subprocess
    ticks = sorted(int(f.stem) for f in frames.glob("*.jpg"))
    rows = [f"file '{a}.jpg'\nduration {min(b - a, 20) / 60:.4f}\n" for a, b in zip(ticks, ticks[1:] + [ticks[-1] + 6])]
    (frames / "list.txt").write_text("".join(rows) + f"file '{ticks[-1]}.jpg'\n")
    subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-f", "concat", "-safe", "0", "-i", str(frames / "list.txt"), "-vf", "fps=30,scale=trunc(iw/2)*2:trunc(ih/2)*2",
                    "-c:v", "libx264", "-crf", "22", "-pix_fmt", "yuv420p", "-movflags", "+faststart", str(out)], check=True)
    return round((ticks[-1] - ticks[0]) / 60, 1)


def _sinking(mcp, scene, folder):
    """(faults, numbers): a ship that floats by itself, holed at the waterline ahead, then aft: it floods, goes down by the bow and sinks. The mod leaves out
    the water in it, the test adds that (Flooder). With scene.blast explosions make the holes: one beside the bow hold, then a larger one amidships that may break
    her in two. Pictures from outside, from near the hole and from in the hold; how they look is judged by eye."""
    faults, now, dry, wrecks, sinks = [], {}, [], 0, 0
    flood, lies = lambda: _told(mcp, FLOOD), lambda: _told(mcp, FERRY_LIES)
    wrong, now["afloat"] = _afloat(mcp)
    if wrong: return wrong, now

    def shot(name, x, within=True):
        """x: of the hole, m from the ship's middle"""
        for view, inside, eye, target in (("out", False, (-4, 8, -27), (1, -1, 0)), ("near", False, (x + 6, 2.6, -13), (x, -0.4, -4)), ("in", True, (x + 9.5, 8.2, 8.2), (x + 12.5, 4, 0))):
            if inside and not within: continue
            mcp.run(FOLLOW, timeout=20, inside=inside, eye=eye, target=target)
            (folder / f"{name}_{view}.jpg").write_bytes(mcp.picture())

    shot("before", 7.5)
    for hold, x, most in (("fore", 8, 45), ("aft", 3, 45)):
        y, off = mcp.run(AT_SEA, timeout=20, x=x, low=1, high=3).split()
        hole = f"row {y}, {off} m off the calm sea"
        if scene.blast:
            if hold == "aft": x = 5
            lost, parts = map(int, mcp.run(BLAST, timeout=30, at=(x, int(y), 0 if hold == "fore" else 2), radius=4 if hold == "fore" else 9, damage=8000 if hold == "fore" else 200000).split())
            hole += f", {lost} blocks gone, {parts} parts broke off"
            if lost < 4: return faults + [f"{hold}: the explosion took {lost} blocks only"], now
        elif mcp.run(HOLE, timeout=30, at=(x, int(y), 0)).strip() != "True":
            return faults + [f"{hold}: the block did not break"], now
        way, bursts, wet = [], 0, []
        for n in range(most):
            state, at = flood(), lies()
            way.append(f"{float(at['height']):.1f} m, bow {float(at['bow']):.0f}, heel {float(at['heel']):.0f}, {float(at['speed']):.1f} m/s, {float(at[hold]) * 100:.0f} %")
            wet.append(float(at[hold]))
            bursts += state["burst"] == "True"
            wrecks += state["wreck"] == "True"
            under = state["sinks"] == "True"
            sinks += under
            # An eye in a hold that fills has the simulation there: that would stop the one around her (D26)
            shot(f"{hold}_{n:02}_{'burst' if state['burst'] == 'True' else 'under' if under else 'wreck' if state['wreck'] == 'True' else 'calm'}", (x - 5) * 2.5, not under or wet[-1] > 0.98)
            # The larger explosion leaves no hold to look around in
            if not (scene.blast and hold == "aft") and wet[-1] > 0.98 and _looks_dry(folder, f"{hold}_{n:02}_"): dry.append(f"{hold}_{n:02}")
            if state["flood_failed"] == "True" or float(at["height"]) < -20 or wet[-1] > 0.98 and n > 5 and wet[-4] > 0.98:
                break
            if scene.blast and hold == "fore" and (wet[-1] > 0.25 or n > 3): break      # the second one while she still fills
            mcp.run(WAIT, timeout=30, ticks=45)
        now[hold] = {"hole": hole, "way": way, "bursts": f"{bursts} of {len(way)} readings"}
        if not bursts and not sinks and not (scene.blast and hold == "aft"): faults.append(f"{hold}: the simulation did not show the water that came in")
        if max(wet) < (0.05 if scene.blast and hold == "fore" else 0.5): faults.append(f"{hold}: it did not flood ({max(wet) * 100:.0f} %)")
        if state["flood_failed"] == "True": faults.append("the flooding switched itself off"); break
        if float(at["height"]) < -20: break
    now["runs out"], now["goes under"] = f"{wrecks} readings", f"{sinks} readings"
    if not sinks: faults.append("the simulation did not show the sea closing over her")
    if scene.blast:
        # The sea has closed over her: the white it leaves has to go, too
        left, white = [], []
        for n in range(14):
            left.append(float(mcp.run(FOAM, timeout=20)))
            shot(f"fade_{n:02}", 5)
            white.append(_white(folder / f"fade_{n:02}_near.jpg"))
            if left[-1] < 0.07: break                        # HULL_FOAM_LEAST: it covers nothing
            mcp.run(WAIT, timeout=30, ticks=90)
        now["foam"] = ", ".join(f"{a:.2f} ({b:.0f} % white)" for a, b in zip(left, white))
        if left[-1] >= 0.07: faults.append(f"the foam over the wreck does not fade ({left[-1]:.2f} is left)")
    if dry: faults.append("a full hold looks dry from inside: " + ", ".join(dry))
    now["flood_failed"], now["sank"] = state["flood_failed"], at["height"]
    if float(at["height"]) > float(now["afloat"]["height"]) - 1: faults.append("with its holds holed it does not go down")
    return faults, now


def run(mcp, scene, log):
    """(faults, numbers). Leaves tests/out/<scene>/."""
    folder = OUT / scene.name
    folder.mkdir(parents=True, exist_ok=True)
    for old in folder.iterdir():
        shutil.rmtree(old) if old.is_dir() else old.unlink()
    size, faults = log.stat().st_size, []
    try:
        mcp.run(SETUP, timeout=30, place=scene.place, eye=scene.eye, target=scene.target, sun=scene.sun, settings=scene.settings)
        if scene.boat:
            mcp.run(BOAT, timeout=60, place=scene.place, pointed=scene.hull_view or scene.bow_wave or scene.fleet or scene.fast)
        if scene.sinking:
            mcp.run(LINER if scene.liner else FERRY, timeout=90, place=scene.place)
        if scene.dry_room or scene.flooding or scene.water_hole:
            mcp.run(ROOM, timeout=60, place=scene.place)
        # the shaders come when the sea is first drawn, beside the game (13 s when none are shipped); the timer reports every 5 s
        began, slowest = time.monotonic(), 0
        for _ in range(40):
            before = time.monotonic()
            mcp.run(WAIT, timeout=120, ticks=60)
            slowest = max(slowest, time.monotonic() - before)       # a second, unless the game stood still
            now = _look(mcp)
            if now["failed"] == "True" or now["ready"] == "True" and int(now["patches"]) > 0 and float(now["ms"]) > 0:
                break
        waited = {"sea_after_s": round(time.monotonic() - began, 1), "slowest_second_s": round(slowest, 1)}
        mcp.run(WAIT, timeout=60, ticks=330)
        now = {**_look(mcp), **waited}
        with_it = mcp.picture()
        (folder / "on.jpg").write_bytes(with_it)
        if now["failed"] == "True":
            faults.append("the renderer switched itself off")
        elif scene.draws and (now["handled"] == "0" or now["patches"] == "0"):
            faults.append(f"the plugin draws no sea here (seas {now['handled']}, patches {now['patches']})")
        if now["compiled"] != "0" and any((OUT.parents[1] / "ClientPlugin/Shaders/Compiled").glob("*.bin")):
            faults.append(f"the shipped shaders do not fit ({now['shaders']}): run tools/compile_shaders.py")
        if _dark(with_it):
            faults.append("the picture is one plain colour")
        if scene.most_ms and float(now["ms"]) > scene.most_ms:
            faults.append(f"the sea costs {now['ms']} ms, {scene.most_ms} are allowed")
        if scene.differs:
            mcp.run(SWITCH, timeout=60, on=False)
            without = mcp.picture()
            (folder / "off.jpg").write_bytes(without)
            now["differs"] = round(_difference(with_it, without), 2)
            if now["differs"] < scene.differs:
                faults.append(f"looks the same with the plugin off (difference {now['differs']}, at least {scene.differs})")
        if scene.sea_waves:
            now["sea_waves"] = mcp.run('Console.Write(Static("Render.SeaWaves", "Shown"));', timeout=20).strip()
            if now["sea_waves"] != "True":
                faults.append("the FFT waves are not there")
            now["air"] = mcp.run('Console.Write(Static("Render.SeaAir", "State"));', timeout=20).strip()
            if now["air"] != "1":
                faults.append(f"the map of the mirrored air is not there ({now['air']})")
            now["too_blue"] = _too_blue(with_it)
            if now["too_blue"] > 0.3:
                faults.append(f"patches of a blue that no sky has ({now['too_blue']} % of the water)")
            mcp.run(SWITCH, timeout=60, on=True)
            mcp.run(SET, timeout=20, pairs="SeaWaves=false")
            mcp.run(WAIT, timeout=60, ticks=660)
            now["ms_simple_waves"] = _look(mcp)["ms"]
            (folder / "simple_waves.jpg").write_bytes(mcp.picture())
            mcp.run(SET, timeout=20, pairs="SeaWaves=true")
        if scene.toggles:
            for on in (False, True, False, True):
                mcp.run(SWITCH, timeout=60, on=on)
                there = _look(mcp)
                if (there["handled"] != "0") != on:
                    faults.append(f"switched {'on' if on else 'off'}, but it has {there['handled']} seas")
        if scene.no_black:
            for wrong, numbers in (_waterline(mcp, folder), _just_over(mcp, scene, folder), _just_under(mcp, scene, folder)):
                faults += wrong
                now.update(numbers)
        if scene.bow_wave:
            wrong, numbers = _bow_wave(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.fast:
            wrong, numbers = _fast_ship(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.fleet:
            wrong, numbers = _fleet(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.dry_room:
            wrong, numbers = _dry_room(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.boat_windows:
            wrong, numbers = _boat_windows(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.ship_shadow:
            wrong, numbers = _ship_shadow(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.flooding:
            wrong, numbers = _flooding(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.water_hole:
            wrong, numbers = _water_hole(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.ship_fall:
            wrong, numbers = _ship_fall(mcp, scene, folder, log)
            faults += wrong
            now.update(numbers)
        elif scene.sinking:
            wrong, numbers = (_film_liner if scene.liner else _film if scene.film else _sinking)(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.splash:
            wrong, numbers = (_splash_night if scene.boat else _splash)(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.from_above:
            wrong, numbers = _from_above(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.shallow_low:
            wrong, numbers = _shallow_low(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.presets:
            wrong, numbers = _presets(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.open_boat:
            wrong, numbers = _open_boat(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.mirrors:
            wrong, numbers = _shore_mirror(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        if scene.hull_view:
            wrong, numbers = _hull_view(mcp, scene, folder)
            faults += wrong
            now.update(numbers)
        text = log.read_bytes()[size:].decode("utf-8", "replace")
        if scene.blast: now["parts with rooms"] = text.count("broke off '")
        if scene.sinking and (scene.blast or scene.film):        # the other one looks into the holds: the simulation is there then
            wrong, now["boxes under her"] = _under_in_time(text)
            faults += wrong
        if scene.parity:
            errors = [float(x) for x in re.findall(r"(?:near|wide|\+1e6|live API) max ([0-9.]+) mm", text)]
            now["parity_mm"] = max(errors, default=None)
            if not errors:
                faults.append("the parity probe wrote nothing into the log")
            elif max(errors) > 10:
                faults.append(f"the drawn waves are {max(errors)} mm off the mod's, 10 are allowed")
        if scene.presets and (n := text.count("falls into the sea at")): faults.append(f"the boat sails, but {n} times she was taken for one that falls into the sea")
        faults += ["log: " + x.split("[WaterModShader]")[1].strip()[:200] for x in text.splitlines() if "[WaterModShader] ERROR" in x or "[WaterModShader] WARNING" in x][:5]
        faults += [f"a black patch in {p.name}" for p in sorted(folder.glob("*.jpg")) if _black_patch(p) > 0.7]
        (folder / "result.json").write_text(json.dumps(dict(now, faults=faults), indent=1))
        return faults, now
    finally:
        try:
            mcp.run(BACK, timeout=30)
            if scene.sinking: mcp.run(NO_OXYGEN, timeout=20)
        except GameError as e:
            print(f"(settings not put back: {e})")
