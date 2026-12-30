"""Where the game is, and Windows programs on Linux: through the Wine that comes with Steam's Proton, with DXVK, in a prefix of its own in build/wine.
The prototype (tools/fluidbox) and the shader check need the real d3dcompiler_47.dll, which the game ships."""
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
WINDOWS = os.name == "nt"
FLUIDBOX = ROOT / "tools/fluidbox/bin/Release/net48/FluidBox.exe"


def libraries():
    """Steam's library folders."""
    out = []
    for steam in (Path.home() / ".local/share/Steam", Path.home() / ".steam/steam", Path("C:/Program Files (x86)/Steam")):
        vdf = steam / "steamapps/libraryfolders.vdf"
        if vdf.exists():
            out += [steam] + [Path(p.replace("\\\\", "\\")) for p in re.findall(r'"path"\s+"([^"]+)"', vdf.read_text(encoding="utf-8", errors="replace"))]
    return list(dict.fromkeys(out))


def bin64():
    """The game's Bin64: from Directory.Build.props.user when that folder is there, else from Steam."""
    props = ROOT / "Directory.Build.props.user"
    if props.exists():
        for path in re.findall(r"<Bin64[^>]*>([^<]+)</Bin64>", props.read_text(encoding="utf-8-sig")):
            if Path(path.strip()).is_dir():
                return Path(path.strip())
    for library in libraries():
        if (library / "steamapps/common/SpaceEngineers/Bin64").is_dir():
            return library / "steamapps/common/SpaceEngineers/Bin64"
    sys.exit("The game's Bin64 was not found: set <Bin64> in Directory.Build.props.user")


def _proton():
    found = [p for library in libraries() for p in library.glob("steamapps/common/Proton*/files/bin/wine")]
    if not found:
        sys.exit("No Proton in Steam's libraries: install Proton Experimental, its Wine runs the shader compiler and the prototype")
    return max(found, key=lambda p: p.stat().st_mtime).parents[1]


def windows_command(exe, *args):
    """(command, environment) to run a Windows program here."""
    if WINDOWS:
        return [str(exe), *args], dict(os.environ)
    proton, prefix = _proton(), ROOT / "build/wine"
    env = dict(os.environ, WINEPREFIX=str(prefix), WINEDEBUG="-all", MONO_GC_PARAMS=os.environ.get("MONO_GC_PARAMS", "nursery-size=256m"), WINEDLLOVERRIDES="d3d11,dxgi,d3d10core,d3dcompiler_47=n", DXVK_LOG_LEVEL="none", DXVK_LOG_PATH="none")
    system = prefix / "drive_c/windows/system32"
    if not (system / "wms-ready").exists():
        prefix.mkdir(parents=True, exist_ok=True)
        subprocess.run([str(proton / "bin/wine"), "wineboot", "-i"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=True)
        for name in ("d3d11", "dxgi", "d3d10core"):
            shutil.copy(proton / f"lib/wine/dxvk/x86_64-windows/{name}.dll", system)
        shutil.copy(bin64() / "d3dcompiler_47.dll", system)
        (system / "wms-ready").touch()
    return [str(proton / "bin/wine"), str(exe), *args], env


def build_fluidbox():
    done = subprocess.run(["dotnet", "build", str(ROOT / "tools/fluidbox/FluidBox.csproj"), "-c", "Release", "-v", "q", "--nologo", f"-p:Bin64={bin64()}"], capture_output=True, text=True)
    if done.returncode:
        sys.exit("\n".join(sorted({x.split(" [")[0] for x in done.stdout.splitlines() if "error" in x})) or done.stdout[-800:])


if __name__ == "__main__":
    # python tools/env.py follow --speed 10 ...: builds the prototype when its sources are newer, and runs it
    plugin = [ROOT / "ClientPlugin" / p for p in ("Bridge/HullField.cs", "Bridge/DryShape.cs", "Bridge/DryVolume.cs", "Bridge/Flood.cs", "Bridge/Burst.cs", "Bridge/Splash.cs", "Render/FloodLay.cs", "Bridge/WaterSnapshot.cs", "Render/HullBox.cs", "Render/ShaderText.cs", "Render/SeaSpectrum.cs", "Render/SpraySprite.cs", "Render/WaveNoiseMirror.cs", "Render/OceanQuadtree.cs", "Render/CausticNoise.cs", "Render/SeaParts.cs")]      # compiled in
    newest = max(p.stat().st_mtime for p in [*(ROOT / "tools/fluidbox").glob("*.cs"), *plugin])
    if not FLUIDBOX.exists() or FLUIDBOX.stat().st_mtime < newest:
        build_fluidbox()
    arguments = sys.argv[1:] or ["info"]
    if arguments[0] == "surface":       # the plugin's own shader with the game's headers
        arguments += ["--game", os.path.normpath(os.path.join(bin64(), "..", "Content", "Shaders"))]
    command, environment = windows_command(FLUIDBOX, *arguments)
    run = subprocess.Popen(command, env=environment, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
    for line in run.stdout:
        if "ntsync" not in line and "OpenXR" not in line:
            print(line.rstrip(), flush=True)
    sys.exit(run.wait())
