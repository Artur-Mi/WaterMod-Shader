#!/usr/bin/env python3
"""Tests of the plugin and of the fluid prototype. Guide: docs/testing.md

    python3 tests/run.py                    without the game, about a minute: shaders, build, scripts, docs, still water, light water
    python3 tests/run.py doctor             what the tests in the game would find here. Changes nothing
    python3 tests/run.py setup              adds this folder to Pulsar's plugins (game closed; keeps copies of its files)
    .venv/bin/python tests/run.py game      a quick look in the running game, or in one it starts: 5 scenes
    .venv/bin/python tests/run.py game surface night      groups and scenes
    .venv/bin/python tests/run.py game all  every scene but the films
    python3 tests/run.py list               the groups and their scenes

It never touches a world of yours: while one is open it stops, or waits for you to leave it with --wait MINUTES.
"""
import argparse
import re
import shutil
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
sys.path[:0] = [str(REPO / "tests"), str(REPO / "tools")]
import fluid                                                         # noqa: E402
from wms import compile, game, world                                 # noqa: E402
from wms.scenes import GROUPS, SCENES                                # noqa: E402
from wms.semcp import GameError, NoAnswer, SeMcp                     # noqa: E402

PLUGIN_ID = re.search(r"<Id>([^<]+)</Id>", (REPO / "WaterModShader.xml").read_text(encoding="utf-8-sig")).group(1)


# ---- without the game: each returns what is wrong

def shaders():
    # The next shader a thread makes takes the file offered last: two offers in a row give the first shader the second's code
    wrong = [f"{f.name}:{n + 1}: a shader is offered, and the next line does not make it"
             for f in sorted((REPO / "ClientPlugin/Render").glob("*.cs"))
             for lines in [f.read_text(encoding="utf-8-sig").splitlines()]
             for n, line in enumerate(lines) if "ShippedShaders.Offer(" in line and "Shaders.Create(" not in "".join(lines[n + 1:n + 2])]
    if wrong:
        return wrong
    done = subprocess.run([sys.executable, str(REPO / "tools/compile_shaders.py")], cwd=REPO, capture_output=True, text=True)
    return [] if done.returncode == 0 else [x for x in (done.stdout + done.stderr).splitlines() if not x.startswith("OK")]


def build():
    done = subprocess.run(["dotnet", "build", str(REPO / "WaterModShader.sln"), "-c", "Release", "-v", "q", "--nologo", f"-p:Bin64={fluid.bin64()}"], capture_output=True, text=True)
    return [] if done.returncode == 0 else sorted({x.split(" [")[0] for x in done.stdout.splitlines() if "error" in x}) or [done.stdout[-500:]]


def scripts():
    return compile.check(fluid.bin64())


def docs():
    """Links in the docs lead somewhere."""
    wrong = []
    for page in [REPO / "AGENTS.md", REPO / "PLAN.md", REPO / "README.md", REPO / "tools/fluidbox/README.md", *sorted((REPO / "docs").rglob("*.md"))]:
        for link in re.findall(r"\]\(([^)#\s]+)(?:#[^)]*)?\)", page.read_text(encoding="utf-8")):
            if "://" not in link and page.name != "TEMPLATE.md" and not (page.parent / link).exists():
                wrong.append(f"{page.relative_to(REPO)}: {link} is not there")
    return wrong


def water():
    """The prototype's water at rest stays at rest: P2's bar, 1 cm and 1 %."""
    command, env = fluid.windows_command(fluid.FLUIDBOX, "still", "--seconds", "5")
    text = subprocess.run(command, env=env, cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace").stdout
    return judge_water(text)


def hulls():
    """The code that puts a real ship into the simulation, against plain arithmetic (tools/fluidbox/FieldCheck.cs)."""
    command, env = fluid.windows_command(fluid.FLUIDBOX, "field")
    text = subprocess.run(command, env=env, cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace").stdout
    return [] if "field: ok" in text else [x[5:] for x in text.splitlines() if x.startswith("FAIL")] or ["it did not run to its end: " + text.strip()[-400:]]


def light():
    """A ship's waves and foam without the simulation (tools/fluidbox/LightWater.cs): the boat at 10 m/s has a bow wave, a trough, foam and drops in the air of about the simulation's size, at rest nothing."""
    wrong = []
    for speed, least, most, high, low, fly in (("10", 330, 650, (0.3, 0.6), (-1.0, -0.5), (2500, 9000)), ("0", 0, 1, (0, 0.01), (-0.01, 0), (0, 0))):
        command, env = fluid.windows_command(fluid.FLUIDBOX, "follow", "--boat", "boat", "--speed", speed, "--seconds", "6", "--light", "1", "--look", "top", "--draw", "game", "--width", "160", "--height", "90", "--tag", "test")
        text = subprocess.run(command, env=env, cwd=REPO, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace").stdout
        foam, heights = re.search(r"foam on the sea: (\d+) m2", text), re.search(r"heights drawn: (-?[0-9.]+) to (-?[0-9.]+) m", text)
        drops = re.search(r"drops: (\d+) alive of (\d+), (\d+) in the air", text)
        if not foam or not heights or not drops:
            return ["the light water did not run to its end: " + text.strip()[-400:]]
        area, down, up = int(foam[1]), float(heights[1]), float(heights[2])
        if not (least <= area <= most and high[0] <= up <= high[1] and low[0] <= down <= low[1] and fly[0] <= int(drops[3]) <= fly[1]):
            wrong.append(f"light water at {speed} m/s: {area} m2 of foam, heights {down} to {up} m, {drops[3]} drops in the air")
    return wrong


def judge_water(text):
    rows = [(float(a), float(b), float(c)) for a, b, c in re.findall(r"t=\s*([0-9.]+) s\s+surface\s+([0-9.]+) mm\s+volume\s+([+-]?[0-9.]+) %", text)]
    if not rows or rows[-1][0] < 5:
        return ["the prototype did not run to its end: " + text.strip()[-400:]]
    return [f"still water at {t:.0f} s: moved {mm} mm, volume {part} %" for t, mm, part in rows if mm > 10 or abs(part) > 1][:3]


def offline(verbose):
    fluid.build_fluidbox()                    # before the others: three of them use it
    if not fluid.WINDOWS:
        fluid.windows_command(fluid.FLUIDBOX)
    checks = {"shaders": shaders, "build": build, "scripts of the game tests": scripts, "links in the docs": docs, "still water": water, "hull shapes": hulls, "light water": light}

    def timed(check):
        begin = time.time()
        return check(), time.time() - begin
    bad = 0
    with ThreadPoolExecutor(len(checks)) as pool:
        for name, job in {n: pool.submit(timed, c) for n, c in checks.items()}.items():
            wrong, seconds = job.result()
            bad += bool(wrong)
            if wrong or verbose:
                print(f"{'WRONG' if wrong else 'ok   '} {name} ({seconds:.0f} s)")
            print("".join(f"      {w}\n" for w in wrong), end="")
    print("FAILED" if bad else "ok: " + ", ".join(checks))
    return 1 if bad else 0


# ---- Pulsar

def pulsar_files():
    """(sources.xml, the profile in use) of the Pulsar that starts the game."""
    for folder in (world.PULSAR / "Interim", world.PULSAR / "Legacy"):
        if (folder / "Sources/sources.xml").exists():
            return folder / "Sources/sources.xml", folder / "Profiles/Current.xml"
    return None, None


def added():
    """(the folder is a source, the plugin is switched on)."""
    sources, profile = pulsar_files()
    if not sources:
        return False, False
    folders = [Path(f.text or "").resolve() for f in ET.parse(sources).iter("Folder")]
    return REPO in folders, PLUGIN_ID in profile.read_text(encoding="utf-8")


def setup():
    if world.running():
        sys.exit("The game is running: Pulsar would write over this when it closes. Close it first")
    sources, profile = pulsar_files()
    if not sources:
        sys.exit(f"No Pulsar settings under {world.PULSAR}: start Pulsar once, or set PULSAR_DIR")
    source, on = added()
    for file, there, before, text in (
            (sources, source, "</LocalPluginSources>", f"  <LocalPlugin>\n      <Name>WaterMod-Shader</Name>\n      <Folder>{REPO}</Folder>\n      <File>WaterModShader.xml</File>\n      <Enabled>true</Enabled>\n    </LocalPlugin>\n  "),
            (profile, on, "</DevFolder>", f"  <LocalFolderConfig>\n      <Id>{PLUGIN_ID}</Id>\n      <DebugBuild>false</DebugBuild>\n    </LocalFolderConfig>\n  ")):
        if there:
            print(f"already in {file}")
            continue
        old = file.read_text(encoding="utf-8")
        tag = before.replace("/", "").rstrip(">")
        old = re.sub(re.escape(tag) + r"\s*/>", tag + ">\n  " + before, old)
        if old.count(before) != 1:
            sys.exit(f"{file} looks different from what this knows: add the folder in Pulsar (Sources, Add Development Folder)")
        shutil.copy(file, file.with_suffix(".before-wms"))
        file.write_text(old.replace(before, text + before), encoding="utf-8")
        print(f"added to {file} (the old one: {file.with_suffix('.before-wms').name})")
    return 0


def doctor():
    source, on = added()
    print(f"game folder   {fluid.bin64()}")
    print(f"Pulsar        {pulsar_files()[0] or 'not found'}")
    print(f"this plugin   {'in' if source else 'NOT in'} Pulsar's sources, {'switched on' if on else 'NOT switched on'}" + ("" if source and on else ": tests/run.py setup, with the game closed"))
    if not world.running():
        print("the game      not running: the tests would start it")
        return 0 if source and on else 1
    try:
        mcp = SeMcp()
        print(f"SeMcp         answers; the game is at: {world.state(mcp)}")
        there = world.plugin(mcp)
        print(f"in the game   the plugin is {there}" + (": start the game again after setup" if there == "missing" else ""))
        return 0 if there == "there" else 1
    except (NoAnswer, GameError) as e:
        print(f"SeMcp         does not answer: {e}")
        return 1


# ---- in the game

def chosen(names):
    if "all" in names:
        return [s for s in SCENES if not s.film]
    names = names or ["quick"]
    if unknown := [n for n in names if n not in GROUPS and n not in {s.name for s in SCENES}]:
        sys.exit("no scene or group called " + ", ".join(unknown))
    return [s for s in SCENES if s.name in names or set(s.groups) & set(names)]


def connect(wait):
    """(client, started here). Starts the game when none runs."""
    end, quiet = time.time() + wait * 60, None
    while world.running():
        now = "busy"
        try:
            mcp = SeMcp()
            now = world.state(mcp)
            quiet = (quiet or time.time()) if now == "menu" else None
            # After waiting: somebody at the main menu may only be changing worlds
            if now == "open " + world.NAME or now == "menu" and (not wait or time.time() - quiet > 120):
                return mcp, False
        except (NoAnswer, GameError):
            pass
        if time.time() > end:
            raise world.Busy(f"the game is in use ({now}): not touched. Leave your world, or run with --wait MINUTES")
        time.sleep(10)
    if added() != (True, True):
        raise GameError("the plugin is not in Pulsar: tests/run.py setup")
    print("starting the game ...", flush=True)
    return world.start(), True


def in_game(a):
    try:
        import PIL                                                  # noqa: F401
    except ImportError:
        sys.exit("needs Pillow: uv venv .venv && uv pip install -p .venv pillow, then .venv/bin/python tests/run.py game")
    scenes, bad = chosen(a.scenes), 0
    game.WATCHED = a.watch
    behind = None if a.visible or a.watch or fluid.WINDOWS else world.Behind()
    if behind and not world.running():
        behind.start()
    mcp, started = connect(a.wait)
    try:
        if world.plugin(mcp) == "missing":
            raise GameError("the running game does not have the plugin: tests/run.py doctor")
        world.open_fresh(mcp)
        log = world.newest_log()
        for scene in scenes:
            if world.state(mcp) != "open " + world.NAME:
                raise world.Busy("the test world was left during the run")
            begin = time.time()
            try:
                faults, numbers = game.run(mcp, scene, log)
            except GameError as e:
                faults, numbers = [str(e)], {}
            bad += bool(faults)
            print(f"{'FAIL' if faults else 'ok  '}  {scene.name:8} {scene.about}  ({time.time() - begin:.0f} s)  tests/out/{scene.name}/", flush=True)
            for f in faults:
                print("        " + f)
            if faults or a.verbose:
                print("        " + ", ".join(f"{k} {v}" for k, v in numbers.items()))
    finally:
        if behind:
            behind.done.set()
        if not a.keep:
            try:
                world.hand_back(mcp)
                if started:
                    world.quit_game(mcp)
            except (world.Busy, NoAnswer, GameError) as e:
                print(f"left as it is: {e}")
    print(f"\n{len(scenes) - bad} ok, {bad} failed")
    return 1 if bad else 0


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("what", nargs="?", default="offline", choices=("offline", "doctor", "setup", "game", "list"))
    p.add_argument("scenes", nargs="*", help="scenes or groups; quick without any, all for every one")
    p.add_argument("--wait", type=float, default=0, metavar="MINUTES", help="wait this long for you to leave your world")
    p.add_argument("--keep", action="store_true", help="leave the test world open to look around")
    p.add_argument("--visible", action="store_true", help="do not start the game behind the other windows")
    p.add_argument("--watch", action="store_true", help="for the scenes of the group film: play them in view, without a film")
    p.add_argument("-v", "--verbose", action="store_true", help="also what is well, and the numbers of scenes that pass")
    a = p.parse_args()
    if a.what == "list":
        for group in GROUPS:
            print(group + "".join(f"\n    {s.name:8} {s.about}" for s in SCENES if group in s.groups))
        return 0
    if a.what in ("doctor", "setup"):
        return {"doctor": doctor, "setup": setup}[a.what]()
    if a.what == "offline":
        return offline(a.verbose)
    try:
        return in_game(a)
    except (world.Busy, NoAnswer, GameError) as e:
        sys.exit(f"stopped: {e}")


if __name__ == "__main__":
    sys.exit(main())
