"""Starts the game when it is not running, and opens the test world: the game's empty world with only the Water Mod, and in it an earth-like planet
with a sea. The world is made here, loaded fresh for every run and never saved. Another world that is open is never touched. After the misterbot repo."""
import os
import subprocess
import threading
import time
from pathlib import Path

from .semcp import DATA, GameError, NoAnswer, SeMcp

NAME = "watermodshader-tests"
PULSAR = Path(os.environ.get("PULSAR_DIR", Path.home() / "Pulsar"))
SINK = "watermodshader_tests"

STATE = """
var s = MySession.Static;
Console.WriteLine(s == null ? (MyScreenManager.Screens.Any(x => x.GetType().Name.Contains("MainMenu")) ? "menu" : "busy")
  : s.Ready && s.LocalCharacter != null ? "open " + Path.GetFileName(s.CurrentPath.TrimEnd('/', '\\\\')) : "busy");
"""

# Whether the running game has the plugin, and in which state its renderer is
PLUGIN = """
if (PluginAssembly == null) { Console.Write("missing"); yield break; }
Console.Write(((bool)Static("Render.WaterRenderer", "Failed") ? "failed" : "there") + " " + Of("Plugin").Assembly.GetName().Name);
"""

CREATE = r"""
var target = Path.Combine(MyFileSystem.SavesPath, $name$);
if (Directory.Exists(target)) yield break;
var source = Path.Combine(MyFileSystem.ContentPath, "CustomWorlds", "Empty World");
Directory.CreateDirectory(target);
foreach (var f in Directory.GetFiles(source)) File.Copy(f, Path.Combine(target, Path.GetFileName(f)));
var values = new Dictionary<string, string> { { "SessionName", $name$ }, { "GameMode", "Creative" }, { "EnableSpectator", "true" }, { "EnableSunRotation", "false" }, { "CargoShipsEnabled", "false" },
  { "EnableEncounters", "false" }, { "EnableDrones", "false" }, { "EnableWolfs", "false" }, { "EnableSpiders", "false" }, { "AutoSaveInMinutes", "0" }, { "EnableResearch", "false" }, { "WeatherSystem", "false" },
  { "OnlineMode", "OFFLINE" }, { "ExperimentalMode", "true" } };
foreach (var name in new[] { "Sandbox.sbc", "Sandbox_config.sbc" }) {
  var file = Path.Combine(target, name); if (!File.Exists(file)) continue;
  var text = File.ReadAllText(file);
  foreach (var v in values) text = new Regex("<" + v.Key + ">[^<]*</" + v.Key + ">").Replace(text, "<" + v.Key + ">" + v.Value + "</" + v.Key + ">", 1);
  var mods = "<Mods><ModItem FriendlyName=\"Water Mod\"><Name>2200451495.sbm</Name><PublishedFileId>2200451495</PublishedFileId><PublishedServiceName>Steam</PublishedServiceName></ModItem></Mods>";
  text = new Regex(@"<Mods\s*/>|<Mods>.*?</Mods>", RegexOptions.Singleline).Replace(text, mods, 1);
  if (!text.Contains(mods)) text = new Regex(@"</MyObjectBuilder_(Checkpoint|WorldConfiguration)>").Replace(text, m => mods + m.Value, 1);
  File.WriteAllText(file, text); }
foreach (var f in Directory.GetFiles(target, "*B5")) File.Delete(f);   // binary copies, which the game would read instead
"""

# The planet with its sea, the same every time: waves of a fixed height, no tide, no current
ARENA = """
foreach (var which in new[] { "sea", "shore" }) AppDomain.CurrentDomain.SetData("wms-" + which, null);
var def = MyDefinitionManager.Static.GetDefinition<MyPlanetGeneratorDefinition>(MyStringHash.GetOrCompute("EarthLike"));
// decoding the height map takes longer than a script may hold a frame, so it runs beside the game first
var maps = System.Threading.Tasks.Task.Run(() => { var p = new MyPlanetTextureMapProvider(); p.Init(0, def, def.MapProvider); p.GetHeightmap(); p.GetMaps(def.PlanetMaps.ToSet()); });
while (!maps.IsCompleted) yield return null;
const float diameter = 60000;
var half = new Vector3D(MyVoxelCoordSystems.FindBestOctreeSize(diameter * (1 + def.HillParams.Max)).X * 0.5);
var planet = MyWorldGenerator.AddPlanet(ArenaName + DateTime.UtcNow.Ticks, ArenaName, "EarthLike", new Vector3D(0, 400000, 0) - half, 0, diameter, false, entityId: MyEntityIdentifier.AllocateId(), addGPS: false, userCreated: true);
if (planet == null) throw new Exception("the game did not create the planet");
planet.Save = false; yield return null;
MySession.Static.AdminSettings |= AdminSettingsEnum.Invulnerable;
if (Sea == null) { Call(WaterApi, "CreateWater", planet); yield return null; }
if (Sea == null) throw new Exception("the Water Mod made no sea on the planet");
var settings = Get(Sea, "Settings");
// The mod puts a new sea at the planet's lowest ground, 54 m under the deepest valley here: 2.7 % higher, about a third of the planet is sea
foreach (var v in new Dictionary<string, object> { { "Radius", 1.027f }, { "WaveHeight", 1f }, { "TideHeight", 0f }, { "TideSpeed", 0f }, { "CurrentSpeed", 0f }, { "EnableFish", false }, { "EnableSeagulls", false } }) Set(settings, v.Key, v.Value);
for (int i = 0; i < 30; i++) yield return null;
"""

# Two places on it, found by going over the planet in a fixed order: open sea at least 150 m deep, and a flat beach
PLACES = """
var c = Arena.PositionComp.GetPosition(); double radius = (double)Get(Sea, "Radius"); int seen = 0;
for (int i = 0; i < 4000; i++) {
  double y = 1 - 2 * (i + 0.5) / 4000, r = Math.Sqrt(1 - y * y), a = i * 2.399963229728653; if (Math.Abs(y) > 0.6) continue;       // no ice
  var dir = new Vector3D(Math.Cos(a) * r, y, Math.Sin(a) * r); var here = Ground(dir); var side = Vector3D.Normalize(Vector3D.CalculatePerpendicularVector(dir)); var across = Vector3D.Cross(dir, side);
  if (AppDomain.CurrentDomain.GetData("wms-sea") == null && here < -150) {
    bool deep = true; for (int k = 0; k < 8; k++) deep &= Ground(Vector3D.Normalize(dir * radius + (side * Math.Cos(k * 0.785) + across * Math.Sin(k * 0.785)) * 1500)) < -100;
    if (deep) AppDomain.CurrentDomain.SetData("wms-sea", MatrixD.CreateWorld(c + dir * radius, across, dir)); }
  if (AppDomain.CurrentDomain.GetData("wms-shore") == null && Math.Abs(here) < 60)
    for (int k = 0; k < 16; k++) {                                                    // from land to sea over 120 m, without a cliff
      var to = side * Math.Cos(k * 0.3927) + across * Math.Sin(k * 0.3927); Func<double, double> at = d => Ground(Vector3D.Normalize(dir * radius + to * d));
      double low = 0, high = 1500; if (at(low) < 0 || at(high) > -5) continue;
      while (high - low > 1) { var middle = (low + high) / 2; if (at(middle) > 0) low = middle; else high = middle; }
      if (at(low + 40) > -1 || at(low + 40) < -12 || at(low + 200) > -4 || at(low - 35) < 1 || at(low - 35) > 5 || at(low - 20) > 5) continue;   // the camera is 8 m up at -35
      var up = Vector3D.Normalize(dir * radius + to * low); AppDomain.CurrentDomain.SetData("wms-shore", MatrixD.CreateWorld(c + up * radius, -Vector3D.Normalize(Vector3D.Reject(to, up)), up)); break; }
  if (AppDomain.CurrentDomain.GetData("wms-sea") != null && AppDomain.CurrentDomain.GetData("wms-shore") != null) break;
  if (++seen % 20 == 0) yield return null; }
foreach (var which in new[] { "sea", "shore" }) if (AppDomain.CurrentDomain.GetData("wms-" + which) == null) throw new Exception("no place for '" + which + "' on the test planet");
"""

# The world that these tests made, never another
DELETE = """
if (MySession.Static != null) throw new Exception("a world is open");
var target = Path.Combine(MyFileSystem.SavesPath, $name$); if (Directory.Exists(target)) Directory.Delete(target, true);
"""

# Notes that only have an OK button, such as the one about the old file format of a world that was just made
CONFIRM = """
var box = MyScreenManager.Screens.OfType<MyGuiScreenMessageBox>().FirstOrDefault(x => x.State == MyGuiScreenState.OPENED); if (box == null) yield break;
var bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
if (box.GetType().GetField("m_noButton", bf).GetValue(box) == null) { Console.Write("answered OK: " + box.MessageText); box.GetType().GetMethod("OnClick", bf).Invoke(box, new object[] { MyGuiScreenMessageBox.ResultEnum.YES }); }
"""

# In the running game only, nothing is saved
QUIET = """
var a = VRage.Audio.MyAudio.Static; if (a != null) { a.VolumeGame = 0; a.VolumeHud = 0; a.VolumeMusic = 0; }
VRageRender.MyRenderProxy.RenderThread.TargetFrameRate = $fps$;
"""

LOUD = """
var a = VRage.Audio.MyAudio.Static; var c = MySandboxGame.Config; if (a != null) { a.VolumeGame = c.GameVolume; a.VolumeHud = c.GameVolume; a.VolumeMusic = c.MusicVolume; }
VRageRender.MyRenderProxy.RenderThread.TargetFrameRate = Sandbox.Game.MyPerGameSettings.MaxFrameRate;
"""


class Busy(Exception):
    """Somebody is using the game."""


def running():
    if os.name == "nt":
        out = subprocess.run(["tasklist", "/fo", "csv", "/nh"], capture_output=True, text=True).stdout
        return [int(line.split('","')[1]) for line in out.splitlines() if line.startswith(('"SpaceEngineers.exe', '"Interim.exe', '"Legacy.exe'))]
    return [int(p) for p in subprocess.run(["pgrep", "-f", "Pulsar/Interim.bin"], capture_output=True, text=True).stdout.split()]


def state(mcp):
    try:
        return mcp.run(STATE, timeout=10, helpers=False)
    except (NoAnswer, GameError):
        return "busy"                 # it does not answer while the loading screen runs


def plugin(mcp):
    """'there', 'failed' or 'missing'."""
    return mcp.run(PLUGIN, timeout=20).split()[0]


def wait(mcp, wanted, limit, what, confirm=False):
    end = time.time() + limit
    while time.time() < end:
        if state(mcp) == wanted:
            return
        if confirm:
            try:
                note = mcp.run(CONFIRM, timeout=10, helpers=False)
                if note:
                    print(note, flush=True)
            except (NoAnswer, GameError):
                pass
        time.sleep(0.5)
    raise GameError(f"{what} took more than {limit} s")


class Behind(threading.Thread):
    """While the game starts: its window goes below all others, and focus back to what had it."""

    def __init__(self):
        super().__init__(daemon=True)
        self.done = threading.Event()

    def run(self):
        try:
            from . import xwin
            windows = xwin.Windows()
            before, pushed = windows.active(), set()
            while not self.done.wait(0.3):
                game = windows.of_pids(running())
                for g in set(game) - pushed:
                    windows.push_back(g)
                    pushed.add(g)
                if windows.active() in game and before not in game:
                    windows.push_back(windows.active())
                    windows.activate(before)
        except Exception as e:
            print(f"(the game's window cannot be kept behind: {e})")


def start():
    """The game through Pulsar, without its question about an update of its own, which would wait for a click. Returns a client once the main menu is there."""
    launcher = PULSAR / ("Interim.exe" if os.name == "nt" else "Interim.bin")
    if not launcher.exists():
        raise GameError(f"no Pulsar at {launcher}: set PULSAR_DIR")
    subprocess.Popen([str(launcher), "-sources", "-noUpdate"], cwd=PULSAR, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
    end = time.time() + 400
    while time.time() < end:
        time.sleep(3)
        try:
            mcp = SeMcp()
        except (NoAnswer, GameError):
            continue
        wait(mcp, "menu", 300, "starting the game")
        return mcp
    raise GameError("the game did not start within 400 s")


def quit_game(mcp):
    """Only ever called on a game that the tests started."""
    try:
        mcp.run("MySandboxGame.ExitThreadSafe();", timeout=20, helpers=False)
    except (NoAnswer, GameError):
        pass
    end = time.time() + 90
    while running() and time.time() < end:
        time.sleep(1)


def leave(mcp):
    """The test world to the main menu without saving. Raises Busy when another world is open."""
    now = state(mcp)
    if now == "menu":
        return
    if now != "open " + NAME:
        raise Busy(f"the game has another world open ({now})")
    try:
        mcp.run('MySandboxGame.Static.Invoke(() => MySessionLoader.UnloadAndExitToMenu(), "tests");', timeout=20, helpers=False)
    except (NoAnswer, GameError):
        pass                          # the script is cut when its world goes away
    wait(mcp, "menu", 90, "going to the main menu")


def hand_back(mcp):
    """Leaves the test world and gives the game its sound, its frame rate and its place among the windows again."""
    leave(mcp)
    mcp.run(LOUD, timeout=20, helpers=False)
    if os.name != "nt":
        try:
            from . import xwin
            windows = xwin.Windows()
            for g in windows.of_pids(running()):
                windows.let_go(g)               # Behind has put it below all others for good
            windows.close()
        except Exception as e:
            print(f"(the game's window stays behind the others: {e})")


def open_fresh(mcp):
    """The test world, made anew."""
    leave(mcp)
    mcp.run(QUIET, helpers=False, fps=20)       # loading is when it works hardest
    mcp.run(DELETE, helpers=False, name=NAME)
    mcp.run(CREATE, helpers=False, name=NAME)
    mcp.run("MySessionLoader.LoadSingleplayerSession(Path.Combine(MyFileSystem.SavesPath, $name$));", helpers=False, name=NAME)
    wait(mcp, "open " + NAME, 240, "loading the test world", confirm=True)
    mcp.run(QUIET, helpers=False, fps=60)       # costs are measured at the speed that players see
    mcp.run(ARENA, timeout=120)
    mcp.run(PLACES, timeout=120)


def newest_log():
    return max(DATA.glob("SpaceEngineers_*.log"), key=lambda p: p.stat().st_mtime)
