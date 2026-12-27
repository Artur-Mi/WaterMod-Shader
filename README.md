# WaterModShader (working name)

A Space Engineers 1 client plugin (Pulsar) that replaces how the [Water Mod](https://steamcommunity.com/sharedfiles/filedetails/?id=2200451495) draws its sea. The mod draws flat billboard quads lit on the CPU; this plugin draws a real GPU water surface in the game's HDR pipeline, reusing the game's sun, shadows, image-based lighting and fog, with waves that match the mod's physics. The mod's splashes, bubbles and physics stay as they are.

Current state: **M0–M7 built**: a lit, see-through, reflective sea with waves that match the mod's physics, foam and caustics, quality presets, a view from under the water, and ship, station and character lights on and under the water. Next is M8, water that ships push aside, then M9, hardening and release. MSAA, volumetric water and non-water textures (lava, cheese...) stay with the mod's own renderer. See [PLAN.md](PLAN.md) for the milestones and [docs/](docs/README.md) for the design and everything else.

## Build

Prerequisites: Space Engineers, Pulsar, the .NET 10 SDK and the .NET Framework 4.8.1 Developer Pack.

1. Put the game's `Bin64` path in `Directory.Build.props.user` (not committed), for example
   `<Bin64>D:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64</Bin64>`.
2. Build:

   ```powershell
   dotnet build WaterModShader.sln -c Release
   ```

3. After changing a shader, check that every permutation compiles (needs Python and the game's `Content/Shaders`):

   ```powershell
   python tools/compile_shaders.py
   ```

4. All checks without the game, shaders and build included: `python3 tests/run.py`. Tests in the game:
   [docs/testing.md](docs/testing.md).

## Load it in Pulsar dev mode

1. Start Pulsar with the `-sources` argument and click **Sources**.
2. Under Plugins click **Add Development Folder**, pick this repository's folder and, when asked, select `WaterModShader.xml`.
3. Enable **Water Mod Shader** in the plugin list (Debug or Release in its settings) and start the game.
4. Settings are in the plugin's config dialog in Pulsar: `Enabled` (off gives the sea back to the mod at once), a `Quality` preset (Low, Medium, High, Ultra, Custom), the transparency, underwater and light options, and debug tools. They are saved to `%APPDATA%\SpaceEngineers\Storage\WaterModShader\WaterModShader.cfg`.

Shaders ship in `ClientPlugin/Shaders` (the Pulsar asset folder) and are also embedded in the DLL; the flattened copies the game compiles are written to `%APPDATA%\SpaceEngineers\Storage\WaterModShader\Shaders`. Log lines start with `[WaterModShader]` in `%APPDATA%\SpaceEngineers\SpaceEngineers_*.log`. [docs/debugging.md](docs/debugging.md) explains the log lines, debug views and debug settings.

## For contributors and agents

[AGENTS.md](AGENTS.md) has the rules and commands; [docs/README.md](docs/README.md) is the map of the docs.
