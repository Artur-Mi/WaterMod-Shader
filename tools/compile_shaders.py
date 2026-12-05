"""Offline compile check for the plugin's shaders (Windows, d3dcompiler_47).

Flattens includes exactly like Render/ShaderSet.cs (the plugin's own folder first for quoted includes, then the game's
Content/Shaders; each file once) and compiles every permutation the plugin creates in game:
WaterVS and UnderwaterVS (vs_5_0), and WaterPS (ps_5_0) x 3 sets (opaque, WATER_REFRACTION, WATER_VOLUME) x 4 shadow
variants, plus the half-resolution glow pass (WATER_VOLUME + WATER_GLOW, NO_SHADOWS). Prints compiler errors and exits with 1 if any permutation fails.

Usage (from the repository root):
    python tools/compile_shaders.py [game Content/Shaders folder]
Without an argument the game folder is <Bin64>/../Content/Shaders, with Bin64 read from Directory.Build.props.user.
"""
import ctypes
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "ClientPlugin", "Shaders")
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
    props = os.path.join(ROOT, "Directory.Build.props.user")
    m = re.search(r"<Bin64>([^<]+)</Bin64>", open(props, encoding="utf-8-sig").read())
    if not m:
        sys.exit("No <Bin64> in Directory.Build.props.user; pass the game's Content/Shaders folder as an argument")
    return os.path.normpath(os.path.join(m.group(1).strip(), "..", "Content", "Shaders"))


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
    entry = b"__vertex_shader" if profile.startswith("vs") else b"__pixel_shader"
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


def main():
    game = game_shader_dir()
    if not os.path.isdir(game):
        sys.exit(f"Game shader folder not found: {game}")
    dll = ctypes.WinDLL("d3dcompiler_47")
    ok = compile_one(dll, game, "WaterVS.hlsl", "vs_5_0", [])
    ok &= compile_one(dll, game, "UnderwaterVS.hlsl", "vs_5_0", [])
    for shader_set in range(3):  # 0 opaque, 1 WATER_REFRACTION, 2 WATER_VOLUME (ShaderSet.VolumeSet)
        for shadow in SHADOW_VARIANTS:
            macros = list(shadow)
            if shader_set >= 1:
                macros.append(("WATER_REFRACTION", None))
            if shader_set == 2:
                macros.append(("WATER_VOLUME", None))
            ok &= compile_one(dll, game, "WaterPS.hlsl", "ps_5_0", macros)
    # M7: the half-resolution glow pass under water (ShaderSet.GlowPixelShader).
    ok &= compile_one(dll, game, "WaterPS.hlsl", "ps_5_0",
                      [("NO_SHADOWS", None), ("WATER_REFRACTION", None), ("WATER_VOLUME", None), ("WATER_GLOW", None)])
    print("All permutations compiled" if ok else "Some permutations FAILED")
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
