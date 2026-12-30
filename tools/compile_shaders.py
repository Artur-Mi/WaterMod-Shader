"""Offline compile check for the plugin's shaders (d3dcompiler_47; on Linux the game's own copy, through Proton's Wine and tools/fluidbox).

Flattens includes exactly like Render/ShaderSet.cs (the plugin's own folder first for quoted includes, then the game's
Content/Shaders; each file once) and compiles every permutation the plugin creates in game:
WaterVS and UnderwaterVS (vs_5_0), and WaterPS (ps_5_0) x 3 sets (opaque, WATER_REFRACTION, WATER_VOLUME) x 4 shadow
variants, the last set once more for the water before glass (WATER_GLASS). Prints compiler errors and exits with 1 if any permutation fails.

Through tools/fluidbox it also writes the compiled shaders that ship with the plugin (Render/ShippedShaders.cs) to
ClientPlugin/Shaders/Compiled, and removes those that no longer fit.

Usage (from the repository root):
    python tools/compile_shaders.py [game Content/Shaders folder]
Without an argument the game folder is <Bin64>/../Content/Shaders, with Bin64 read from Directory.Build.props.user.
"""
import ctypes
import gzip
import hashlib
import os
import re
import subprocess
import sys

import fluid

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "ClientPlugin", "Shaders")
SHIP = os.path.join(SRC, "Compiled")          # ShippedShaders.cs; not in git until the release
INCLUDE = re.compile(r'^\s*#\s*include\s+(?:<([^>]+)>|"([^"]+)")\s*$')

# Same defines as ShaderSet.PixelMacros (the game's main-view shadow gather).
SHADOW_VARIANTS = [
    [("NO_SHADOWS", None)],
    [("ENABLE_PCF", None), ("PoissonSamplesNum", "8")],
    [("ENABLE_PCF", None), ("PoissonSamplesNum", "12"), ("HIGHER_CASCADE_PREFERENCE", None), ("ENABLE_CASCADE_BLEND", None)],
    [("ENABLE_PCF", None), ("PoissonSamplesNum", "16"), ("HIGHER_CASCADE_PREFERENCE", None), ("ENABLE_DISTORTION", None),
     ("ENABLE_CASCADE_BLEND", None)],
]


def game_shader_dir():
    if len(sys.argv) > 1:
        return sys.argv[1]
    return os.path.normpath(os.path.join(fluid.bin64(), "..", "Content", "Shaders"))


def flatten(path, game, seen):
    out = []
    folder = os.path.dirname(path)
    for line in open(path, encoding="utf-8-sig"):
        m = INCLUDE.match(line)
        if not m:
            out.append(line)
            continue
        name = m.group(1) or m.group(2)
        resolved = None
        if m.group(2) and os.path.exists(os.path.join(folder, name)):
            resolved = os.path.abspath(os.path.join(folder, name))
        elif os.path.exists(os.path.join(game, name)):
            resolved = os.path.abspath(os.path.join(game, name))
        if resolved is None:
            out.append(line)
            continue
        if resolved.lower() in seen:
            continue
        seen.add(resolved.lower())
        out.append(flatten(resolved, game, seen))
    return "".join(out)


class Macro(ctypes.Structure):
    _fields_ = [("name", ctypes.c_char_p), ("definition", ctypes.c_char_p)]


def compile_one(dll, game, file, profile, macros):
    source = flatten(os.path.join(SRC, file), game, set()).encode()
    array = (Macro * (len(macros) + 1))(*[Macro(k.encode(), (v or "").encode()) for k, v in macros], Macro(None, None))
    entry = entry_of(profile).encode()
    code = ctypes.c_void_p()
    errors = ctypes.c_void_p()
    hr = dll.D3DCompile(source, len(source), file.encode(), array, None, entry, profile.encode(), 0, 0,
                        ctypes.byref(code), ctypes.byref(errors))
    message = ""
    if errors.value:
        vtable = ctypes.cast(ctypes.cast(errors, ctypes.POINTER(ctypes.c_void_p))[0], ctypes.POINTER(ctypes.c_void_p))
        pointer = ctypes.CFUNCTYPE(ctypes.c_void_p, ctypes.c_void_p)(vtable[3])(errors)
        size = ctypes.CFUNCTYPE(ctypes.c_size_t, ctypes.c_void_p)(vtable[4])(errors)
        message = ctypes.string_at(pointer, size).decode(errors="replace")
    ok = hr == 0
    label = " ".join(k if v is None else f"{k}={v}" for k, v in macros) or "-"
    print(f"{'OK  ' if ok else 'FAIL'} {file} {profile} [{label}]")
    if not ok or "error" in message:
        print(message[:4000])
    return ok


# HullFluid.Macros, in the same order (M8)
HULL_KERNELS = ["K_FILL PFMT=48", "K_SOLID", "K_SORTCOUNT PFMT=48", "K_SCAN1", "K_SCAN2", "K_SCAN3", "K_SCATTER PFMT=48", "K_SORTTOTAL",
                "K_MARKTAIL PFMT=48", "K_DEEPADVECT", "K_P2G_TILE PFMT=48 APRON=1", "K_P2G PFMT=48 LOOSE", "K_FLUIDMARK ROOF",
                "K_NORMALIZE BAND", "K_DIVERGENCE PACKED SURFQ", "K_SORP PARITY=0", "K_SORP PARITY=1", "K_GRADIENT SURFQ", "K_EXTRAP",
                "K_G2P PFMT=48", "K_SEED PFMT=48", "K_WHITEPHI", "K_WHITENORMAL", "K_DIFFUSE", "K_WHITEEMIT", "K_SWELL",
                "K_TOP", "K_PSPLAT PFMT=48", "K_PATCH", "K_PSMOOTH", "K_PSMOOTH FILL=1", "K_PSLOPE", "K_PBLEND", "K_FOAMSPLAT", "K_FOAM", "K_SPRAYLIST SOURCE=0", "K_SPRAYLIST SOURCE=1", "K_SPRAYLIST SOURCE=2",
                "K_ROOMSPLAT PFMT=48", "K_ROOMFIELD", "K_ROOMSMOOTH", "K_ROOMBLEND",
                "K_FILL PFMT=48 AROUND", "K_CARRY PFMT=48", "K_CARRY WHITE", "K_CARRYPATCH", "K_PSMOOTH STEEP", "K_RING"]
# Those of HullFluidLight.cs, after them in the same list
LIGHT_KERNELS = ["K_LDRAFT", "K_LPUSH", "K_LSOURCE", "K_LROWS", "K_LCOLUMNS", "K_LROWS BACK", "K_LPATCH", "K_LTHROW", "K_LDROPS"]


# SeaParts (Render/SeaParts.cs), in the order of ShaderSet.MacrosOf: plain, a ship's water, lamps, both, the second and fourth with what falls into
# the sea, all with the debug views
SEA_PARTS = [["NO_DEBUG", "NO_SHIP", "NO_LAMPS"], ["NO_DEBUG", "NO_FALLS", "NO_LAMPS"], ["NO_DEBUG", "NO_SHIP"], ["NO_DEBUG", "NO_FALLS"],
             ["NO_DEBUG", "NO_LAMPS"], ["NO_DEBUG"], []]


def entry_of(profile):
    return {"vs": "__vertex_shader", "ps": "__pixel_shader", "cs": "__compute_shader"}[profile[:2]]


def permutations():
    yield "WaterVS.hlsl", "vs_5_0", []
    yield "UnderwaterVS.hlsl", "vs_5_0", []
    yield "RoomLightVS.hlsl", "vs_5_0", []
    yield "HullSprayVS.hlsl", "vs_5_0", []                                                # HullSpray.Kinds
    yield "HullSprayVS.hlsl", "vs_5_0", [("NO_SHADOWS", None)]
    yield "HullSprayPS.hlsl", "ps_5_0", []
    yield "HullSprayVS.hlsl", "vs_5_0", [("SPLASH", "1")]                                 # Splashes.DropKinds
    yield "HullSprayVS.hlsl", "vs_5_0", [("SPLASH", "1"), ("NO_SHADOWS", None)]
    yield "HullSprayPS.hlsl", "ps_5_0", [("SPLASH", "1")]
    for macros in [("SPLASH", "1")], [("SPLASH", "1"), ("SINGLE", "1")]:
        yield "HullBubblesVS.hlsl", "vs_5_0", macros
        yield "HullBubblesVS.hlsl", "vs_5_0", macros + [("NO_SHADOWS", None)]
    for macros in [], [("SINGLE", "1")]:                  # HullBubbles.Kinds
        yield "HullBubblesVS.hlsl", "vs_5_0", macros
        yield "HullBubblesVS.hlsl", "vs_5_0", macros + [("NO_SHADOWS", None)]
        yield "HullBubblesPS.hlsl", "ps_5_0", macros
    for rooms in [], [("DRY_ROOMS", None)]:
        yield "WaterPS.hlsl", "ps_5_0", [("NO_SHADOWS", None), ("WATER_BUBBLES", None)] + rooms        # ShaderSet.Bubbles
    yield "FloodVS.hlsl", "vs_5_0", []                                                   # FloodSurfaces
    yield "FloodPS.hlsl", "ps_5_0", []
    yield "BurstVS.hlsl", "vs_5_0", []                                                   # BurstSurface
    yield "BurstPS.hlsl", "ps_5_0", []
    yield "PaneTintPS.hlsl", "ps_5_0", []                                                # GlassMap.Tint
    yield "SeaShadePS.hlsl", "ps_5_0", []                                                # SeaShade
    yield "SeaShadePS.hlsl", "ps_5_0", [("SEA_BEHIND", "1")]
    yield "SeabedShadePS.hlsl", "ps_5_0", []                                             # SeabedShade
    yield "SeabedShadePS.hlsl", "ps_5_0", [("SEABED_EDGES", "1")]
    yield "SeaPlacePS.hlsl", "ps_5_0", []                                                # ShaderSet.Place
    yield "SeaPlacePS.hlsl", "ps_5_0", [("DRY_ROOMS", None)]
    for shadow in SHADOW_VARIANTS:
        yield "WaterPS.hlsl", "ps_5_0", list(shadow) + [("WATER_SPRAY", None)]           # ShaderSet.SpraySet
    for shader_set in range(3):  # 0 opaque, 1 WATER_REFRACTION, 2 WATER_VOLUME (ShaderSet.VolumeSet)
        for shadow in SHADOW_VARIANTS:
            macros = list(shadow)
            if shader_set >= 1:
                macros.append(("WATER_REFRACTION", None))
            if shader_set == 2:
                macros.append(("WATER_VOLUME", None))
            for parts in SEA_PARTS if shader_set < 2 else [[]]:
                named = macros + [(p, None) for p in parts]
                yield "WaterPS.hlsl", "ps_5_0", named
                yield "WaterPS.hlsl", "ps_5_0", named + [("DRY_ROOMS", None)]  # the second half of ShaderSet.pixelShaders (M8 step 4); SeaParts.Flood
                if parts:
                    yield "WaterPS.hlsl", "ps_5_0", named + [("DRY_ROOMS", None), ("NO_FLOOD", None)]
    for rooms in ([], [("DRY_ROOMS", None)]):                                              # ShaderSet.BeforeGlass
        yield "WaterPS.hlsl", "ps_5_0", list(SHADOW_VARIANTS[0]) + [("WATER_REFRACTION", None), ("WATER_VOLUME", None), ("WATER_GLASS", None)] + rooms
    for kernel in ("K_ROWS", "K_COLUMNS"):          # SeaWaves.Macros
        yield "SeaWavesCS.hlsl", "cs_5_0", [(kernel, "1")]
    yield "SeaAirCS.hlsl", "cs_5_0", []
    yield "SeaMirrorCS.hlsl", "cs_5_0", []
    for kernel in HULL_KERNELS:
        yield "HullFluidCS.hlsl", "cs_5_0", [(m.split("=")[0], m.split("=")[1] if "=" in m else "1") for m in ["HULL_FIELD"] + kernel.split()]
    for kernel in LIGHT_KERNELS:
        yield "HullLightCS.hlsl", "cs_5_0", [(m, "1") for m in ["HULL_FIELD"] + kernel.split()]


def compile_all_wine(game):
    """All permutations at once in one Windows program: a line each in jobs.txt, tab-separated."""
    folder = os.path.join(ROOT, "build", "shaders")
    os.makedirs(folder, exist_ok=True)
    # The same source, defines and compiler give the same answer: only what changed since it last compiled runs again.
    done_file = os.path.join(folder, "compiled.txt")
    known = dict(x.split() for x in open(done_file).read().splitlines() if x.count(" ") == 1) if os.path.exists(done_file) else {}
    os.makedirs(SHIP, exist_ok=True)
    shipped = []            # the files that belong there now
    compiler = os.stat(os.path.join(fluid.bin64(), "d3dcompiler_47.dll")) if os.path.exists(os.path.join(fluid.bin64(), "d3dcompiler_47.dll")) else None
    version = f"{compiler.st_size} {compiler.st_mtime}" if compiler else ""
    jobs, keys = [], []
    for file, profile, macros in permutations():
        source = flatten(os.path.join(SRC, file), game, set())
        with open(os.path.join(folder, file), "w", encoding="utf-8") as f:
            f.write(source)
        job = "\t".join([file, profile, entry_of(profile)] + [k if v is None else f"{k}={v}" for k, v in macros])
        key = hashlib.sha256("\0".join([version, job, source]).encode()).hexdigest()
        if version and key in known and os.path.exists(os.path.join(SHIP, known[key] + ".bin")):
            shipped.append(known[key])
            print("OK   " + " ".join(job.split("\t")[:2]) + " [" + " ".join(job.split("\t")[3:]) + "] unchanged")
            continue
        jobs.append(job)
        keys.append(key)
    if not jobs:
        return tidy(shipped, len(shipped))
    with open(os.path.join(folder, "jobs.txt"), "w") as f:
        f.write("\n".join(jobs))
    fluid.build_fluidbox()
    command, env = fluid.windows_command(fluid.FLUIDBOX, "compile", "build/shaders/jobs.txt", "ClientPlugin/Shaders", game, "ClientPlugin/Shaders/Compiled")
    done = subprocess.run(command, env=env, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
    print("\n".join(x for x in done.stdout.splitlines() if x.startswith(("OK", "FAIL", " ")) or "rror" in x))
    ok = done.returncode == 0 and done.stdout.count("OK  ") == len(jobs)
    if ok:
        with open(done_file, "a") as f:
            names = re.findall(r"^OK  .* ships as (\w+)$", done.stdout, re.M)      # in the order of the jobs
            ok = len(names) == len(keys)
            f.write("".join(f"{k} {n}\n" for k, n in zip(keys, names)))
        ok = ok and tidy(shipped + names, len(shipped) + len(jobs))
    return ok


def tidy(names, expected):
    """Only what the plugin can ask for today ships: the rest of our own folder goes."""
    for file in os.listdir(SHIP):
        if file.endswith(".bin") and file[:-4] not in names:
            os.remove(os.path.join(SHIP, file))
    for name in names:
        # Machine code and its inputs and outputs, nothing else: no source text and no names out of the game's own headers.
        code = gzip.open(os.path.join(SHIP, name + ".bin")).read()
        count = int.from_bytes(code[28:32], "little")
        parts = {code[o:o + 4] for o in (int.from_bytes(code[32 + 4 * i:36 + 4 * i], "little") for i in range(count))}
        if code[:4] != b"DXBC" or not parts <= {b"ISGN", b"OSGN", b"SHEX"}:
            print(f"FAIL {name}.bin holds more than its code: {parts}")
            return False
    size = sum(os.path.getsize(os.path.join(SHIP, n + ".bin")) for n in names)
    print(f"{len(names)} compiled shaders to ship, {size // 1024} KB, in {os.path.relpath(SHIP, ROOT)}")
    return len(set(names)) == expected


def main():
    game = game_shader_dir()
    if not os.path.isdir(game):
        sys.exit(f"Game shader folder not found: {game}")
    if fluid.WINDOWS:
        dll = ctypes.WinDLL("d3dcompiler_47")
        ok = all([compile_one(dll, game, *one) for one in permutations()])
    else:
        ok = compile_all_wine(game)
    print("All permutations compiled" if ok else "Some permutations FAILED")
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
