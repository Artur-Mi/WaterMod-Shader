"""Plays one scene in the test world: sets camera, sun and settings, waits for the plugin to draw, measures and takes pictures."""
import json
import re
from pathlib import Path

from .semcp import GameError

OUT = Path(__file__).resolve().parents[1] / "out"

# Remembers the settings once, so that every scene starts from what the player has
SETUP = """
if (AppDomain.CurrentDomain.GetData("wms-settings") == null) AppDomain.CurrentDomain.SetData("wms-settings", Configured());
Configure((string)AppDomain.CurrentDomain.GetData("wms-settings")); Configure("Enabled=true;DebugView=None;CostSweep=false;DebugDraw=false;GpuTiming=true"); Configure($settings$);
if (Boat != null) { Boat.Close(); yield return null; }
Look($place$, $eye$, $target$); Sun($place$, $sun$);
MySession.Static.LocalCharacter.PositionComp.SetPosition(At($place$, $eye$ + new Vector3D(0, 400, 0)));       // out of the picture
MyHud.MinimalHud = true;
"""

BOAT = """
var grid = (MyObjectBuilder_CubeGrid)MyObjectBuilderSerializer.CreateNewObject(typeof(MyObjectBuilder_CubeGrid));
grid.GridSizeEnum = MyCubeSize.Large; grid.IsStatic = true; grid.DisplayName = "WaterShader boat"; grid.PersistentFlags = MyPersistentEntityFlags2.InScene;
for (int x = 0; x < 8; x++) for (int y = 0; y < 2; y++) for (int z = 0; z < 3; z++) if (y == 0 || z != 1 || x == 0 || x == 7) grid.CubeBlocks.Add(Block("CubeBlock", "LargeBlockArmorBlock", x, y, z));
grid.CubeBlocks.Add(Block("BatteryBlock", "LargeBlockBatteryBlock", 3, 1, 1)); ((MyObjectBuilder_BatteryBlock)grid.CubeBlocks.Last()).CurrentStoredPower = 1;
for (int z = 0; z < 3; z += 2) grid.CubeBlocks.Add(Block("ReflectorLight", "LargeBlockFrontLight", 8, 1, z, Base6Directions.Direction.Right));
var place = Place($place$); grid.PositionAndOrientation = new MyPositionAndOrientation(At($place$, new Vector3D(-8.75, -0.25, -2.5)), place.Forward, place.Up);
if (MyEntities.CreateFromObjectBuilderAndAdd(grid, false) == null) throw new Exception("the game did not make the boat");
for (int i = 0; i < 60; i++) yield return null;
"""

WAIT = """
for (int i = 0; i < $ticks$; i++) yield return null;
"""

SWITCH = """
Configure("Enabled=" + ($on$ ? "true" : "false")); for (int i = 0; i < 90; i++) yield return null;
"""

LOOK = """
Console.Write(string.Join("|", "failed=" + Static("Render.WaterRenderer", "Failed"), "ready=" + Static("Render.WaterRenderer", "ShadersReady"), "patches=" + Static("Render.WaterRenderer", "LastPatchCount"),
  "ms=" + N((float)Static("Render.GpuTimer", "LastAverageMs")), "handled=" + ((Array)Static("Render.WaterRenderer", "handled")).Length, "enabled=" + Get(Settings, "Enabled")));
"""

BACK = """
var kept = (string)AppDomain.CurrentDomain.GetData("wms-settings"); if (kept != null) Configure(kept); if (Boat != null) Boat.Close();
"""


def _look(mcp):
    return dict(x.split("=", 1) for x in mcp.run(LOOK, timeout=20).split("|"))


def _difference(a, b):
    """Mean difference of two PNG pictures, 0..255."""
    import io
    from PIL import Image, ImageChops, ImageStat
    one, two = (Image.open(io.BytesIO(x)).convert("RGB") for x in (a, b))
    return sum(ImageStat.Stat(ImageChops.difference(one, two)).mean) / 3 if one.size == two.size else 255.0


def _dark(a):
    import io
    from PIL import Image, ImageStat
    return max(ImageStat.Stat(Image.open(io.BytesIO(a)).convert("RGB")).stddev) < 1


def run(mcp, scene, log):
    """(faults, numbers). Leaves tests/out/<scene>/."""
    folder = OUT / scene.name
    folder.mkdir(parents=True, exist_ok=True)
    for old in folder.iterdir():
        old.unlink()
    size, faults = log.stat().st_size, []
    try:
        mcp.run(SETUP, timeout=30, place=scene.place, eye=scene.eye, target=scene.target, sun=scene.sun, settings=scene.settings)
        if scene.boat:
            mcp.run(BOAT, timeout=60, place=scene.place)
        # the shaders compile when the sea is first drawn; the timer reports every 5 s
        for _ in range(12):
            mcp.run(WAIT, timeout=60, ticks=60)
            now = _look(mcp)
            if now["failed"] == "True" or now["ready"] == "True" and int(now["patches"]) > 0 and float(now["ms"]) > 0:
                break
        mcp.run(WAIT, timeout=60, ticks=330)
        now = _look(mcp)
        with_it = mcp.picture()
        (folder / "on.png").write_bytes(with_it)
        if now["failed"] == "True":
            faults.append("the renderer switched itself off")
        elif scene.draws and (now["handled"] == "0" or now["patches"] == "0"):
            faults.append(f"the plugin draws no sea here (seas {now['handled']}, patches {now['patches']})")
        if _dark(with_it):
            faults.append("the picture is one plain colour")
        if scene.most_ms and float(now["ms"]) > scene.most_ms:
            faults.append(f"the sea costs {now['ms']} ms, {scene.most_ms} are allowed")
        if scene.differs:
            mcp.run(SWITCH, timeout=60, on=False)
            without = mcp.picture()
            (folder / "off.png").write_bytes(without)
            now["differs"] = round(_difference(with_it, without), 2)
            if now["differs"] < scene.differs:
                faults.append(f"looks the same with the plugin off (difference {now['differs']}, at least {scene.differs})")
        if scene.toggles:
            for on in (False, True, False, True):
                mcp.run(SWITCH, timeout=60, on=on)
                there = _look(mcp)
                if (there["handled"] != "0") != on:
                    faults.append(f"switched {'on' if on else 'off'}, but it has {there['handled']} seas")
        text = log.read_bytes()[size:].decode("utf-8", "replace")
        if scene.parity:
            errors = [float(x) for x in re.findall(r"(?:near|wide|\+1e6|live API) max ([0-9.]+) mm", text)]
            now["parity_mm"] = max(errors, default=None)
            if not errors:
                faults.append("the parity probe wrote nothing into the log")
            elif max(errors) > 10:
                faults.append(f"the drawn waves are {max(errors)} mm off the mod's, 10 are allowed")
        faults += ["log: " + x.split("[WaterModShader]")[1].strip()[:200] for x in text.splitlines() if "[WaterModShader] ERROR" in x or "[WaterModShader] WARNING" in x][:5]
        (folder / "result.json").write_text(json.dumps(dict(now, faults=faults), indent=1))
        return faults, now
    finally:
        try:
            mcp.run(BACK, timeout=30)
        except GameError as e:
            print(f"(settings not put back: {e})")
