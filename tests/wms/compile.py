"""Compiles every script the tests send into the game, so that a typo or a changed game shows without starting it."""
import ast
import re
import subprocess

from . import game, world
from .semcp import HELPERS, USINGS

REPO = HELPERS.resolve().parents[2]
EXAMPLES = {"radius": "6", "bow": "-25", "hold": "2", "damage": "5000", "name": '"x"', "place": '"sea"', "settings": '""', "ticks": "1", "warm": "45", "on": "true", "open": "true", "fps": "60", "pointed": "true", "pairs": '""', "order": '""', "file": '""', "sea": "1.0", "speed": "8.0", "depth": "0.1", "height": "9.0", "spot": "1", "part": '"SeaShade"', "inside": "true", "x": "8", "folder": "\"x\"", "dives": "true", "diver": "true", "low": "1", "kind": "\"rock\"", "eyes": "true", "high": "3"}      # the others are points


def calls():
    """What the tests hand to the scripts, where it stands there as a plain value: of the kind the script was compiled with above, and nothing left out."""
    kind = lambda text: "text" if text.startswith('"') else "yes or no" if text in ("true", "false") else "a number"
    wrong = []
    for call in ast.walk(ast.parse((REPO / "tests/wms/game.py").read_text(encoding="utf-8"))):
        if not (isinstance(call, ast.Call) and isinstance(call.func, ast.Attribute) and call.func.attr == "run" and call.args and isinstance(call.args[0], ast.Name)):
            continue
        code, given = getattr(game, call.args[0].id, None), {k.arg: k.value for k in call.keywords if k.arg}
        if not isinstance(code, str):
            continue
        where = f"game.py({call.lineno}): {call.args[0].id}"
        if not any(k.arg is None for k in call.keywords):
            wrong += [f"{where} is not given {name}" for name in sorted(set(re.findall(r"\$(\w+)\$", code)) - set(given))]
        for name, value in given.items():
            if name in EXAMPLES and isinstance(value, ast.Constant):
                has = "text" if isinstance(value.value, str) else "yes or no" if isinstance(value.value, bool) else "a number"
                if has != kind(EXAMPLES[name]):
                    wrong.append(f"{where} wants {kind(EXAMPLES[name])} for {name}, not {has}")
    return wrong


def check(bin64):
    """The compiler's complaints, none when all is well."""
    parts = ["using System;", "using Sandbox;", "using Sandbox.ModAPI;"] + [f"using {u};" for u in USINGS] + ["class Scripts {", HELPERS.read_text(encoding="utf-8")]
    for module in (world, game):
        for name, code in vars(module).items():
            if name.isupper() and isinstance(code, str) and ";" in code:
                code = re.sub(r"\$(\w+)\$", lambda m: EXAMPLES.get(m.group(1), "new Vector3D(0, 0, 0)"), code)
                parts.append(f"IEnumerator {name}_script() {{ {code} yield break; }}")
    folder = REPO / "build/test_scripts"
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "Scripts.cs").write_text("\n".join(parts + ["}"]), encoding="utf-8")
    done = subprocess.run(["dotnet", "build", "-v", "q", "--nologo", f"-p:GameBin={bin64}", str(REPO / "tests/compile")], capture_output=True, text=True)
    return calls() + sorted({line.split(" [")[0].replace("\\", "/").split("/")[-1] for line in done.stdout.splitlines() if "error" in line}) or ([] if done.returncode == 0 else [done.stdout[-500:]])
