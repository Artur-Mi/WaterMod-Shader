# WaterModShader (working name)

A Space Engineers 1 client plugin (Pulsar) that will replace how the [Water Mod](https://steamcommunity.com/sharedfiles/filedetails/?id=2200451495) draws its sea. The mod draws flat billboard quads lit on the CPU; this plugin will draw a real GPU water surface in the game's HDR pipeline, reusing the game's sun, shadows, image-based lighting and fog, with waves that match the mod's physics. The mod's splashes, bubbles and physics stay as they are. See [PLAN.md](PLAN.md) for the design and milestones. Current state: **M0** (data bridge, snapshot, debug drawing; no rendering yet).

## Build

Prerequisites: Space Engineers, Pulsar, the .NET 10 SDK and the .NET Framework 4.8.1 Developer Pack.

1. Put the game's `Bin64` path in `Directory.Build.props.user` (not committed), for example
   `<Bin64>D:\SteamLibrary\steamapps\common\SpaceEngineers\Bin64</Bin64>`.
2. Build:

   ```powershell
   dotnet build WaterModShader.sln -c Release
   ```

## Load it in Pulsar dev mode

1. Start Pulsar with the `-sources` argument and click **Sources**.
2. Under Plugins click **Add Development Folder**, pick this repository's folder and, when asked, select `WaterModShader.xml`.
3. Enable **Water Mod Shader** in the plugin list (Debug or Release in its settings) and start the game.
4. Settings (`Enabled`, `DebugDraw`) are in the plugin's config dialog in Pulsar, saved to `%APPDATA%\SpaceEngineers\Storage\WaterModShader\WaterModShader.cfg`.

Log lines start with `[WaterModShader]` in `%APPDATA%\SpaceEngineers\SpaceEngineers_*.log`.
