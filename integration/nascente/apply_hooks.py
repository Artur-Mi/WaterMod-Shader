"""Adds the render API hooks to Nascente.cs (Nascente render API v1, see README.md in this folder).

Usage:
    python apply_hooks.py <path to Data/Scripts/Nascente/Nascente.cs>

Makes the seven small edits listed in README.md, each found by its exact text. If any anchor is missing or found twice
(the mod changed), it stops before writing anything: make that edit by hand from README.md. Copy NascenteRenderApi.cs
next to Nascente.cs as well. Checked against Nascente as of 2026-12-05 (commit 901be9a plus that day's local work),
compiled with the mod's other scripts at C# 6 against the game's assemblies.
"""
import sys

if len(sys.argv) != 2:
    sys.exit(__doc__)
path = sys.argv[1]
src = open(path, encoding="utf-8-sig", newline="").read()
nl = "\r\n" if "\r\n" in src else "\n"
edits = [
 # 1. EnviarApi: add the render API to the dictionary Nascente already sends on 2026112801.
 ("            MyAPIGateway.Utilities.SendModMessage(ApiId, new Dictionary<string, Delegate>\n            {\n                { \"Altura\", new Func<Vector3D, double>(AlturaNaAgua) },\n            });\n",
  "            var api = new Dictionary<string, Delegate>\n            {\n                { \"Altura\", new Func<Vector3D, double>(AlturaNaAgua) },\n            };\n            AddRenderApi(api);\n            MyAPIGateway.Utilities.SendModMessage(ApiId, api);\n"),
 # 2. DesenharTudo: which layers the plugin draws this frame.
 ("                var cp = cam.Position;\n                Vector3 sol = Vector3.Up;\n",
  "                var cp = cam.Position;\n                int ext = ExternalLayersNow();   // layers the Water Mod Shader plugin draws instead (render API)\n                Vector3 sol = Vector3.Up;\n"),
 # 3. Still water (lakes and resting chunks): neither rebuilt nor drawn while the plugin draws the sheets.
 ("                    if (refazer)\n",
  "                    if (refazer && (ext & ExternalSheets) == 0)\n"),
 # 4. ... and its cached billboards are not handed to the game.
 ("                    _desenho.AddRange(s.CacheLago);\n",
  "                    if ((ext & ExternalSheets) == 0) _desenho.AddRange(s.CacheLago);\n"),
 # 5. Moving water: the cache update above still runs (the cascades need it); its sheets are skipped.
 ("                        if (refazerMov)\n",
  "                        if ((ext & ExternalSheets) != 0) { }   // surface drawn by the plugin; the cache above still feeds the cascades\n                        else if (refazerMov)\n"),
 # 6. Water in tunnels and caves (a later plugin milestone takes this layer).
 ("                    DesenharCaverna(s, cp, sol, anda);\n",
  "                    if ((ext & ExternalCaves) == 0) DesenharCaverna(s, cp, sol, anda);\n"),
 # 7. The underwater overlay (a later plugin milestone takes this layer).
 ("                Mergulho(cp, cam);\n",
  "                if ((ext & ExternalUnderwater) == 0) Mergulho(cp, cam);\n"),
]
for old, new in edits:
    o = old.replace("\n", nl)
    n = new.replace("\n", nl)
    count = src.count(o)
    if count != 1:
        sys.exit(f"Anchor found {count} times, nothing written. Make the edits by hand (README.md). Anchor: {old.strip()[:80]!r}")
    src = src.replace(o, n)
open(path, "w", encoding="utf-8", newline="").write(src)
print("Render API hooks added to", path)
