# M0: Scaffold and water data bridge

Status: done 2026-12-03 (verified in game).

**Deliverable:** Scaffold from CometWorks/client-plugin-template; loads in Pulsar dev mode; logging, settings; water data bridge and snapshot; debug drawing of each water sphere and of the mod's physics surface points.

**Done when:** The log lists each water planet with radius, wave and tide values that match the mod's commands; the debug spheres line up with the mod's sea.

`PLAN x.y` and "section x" below are section numbers of the old single-file PLAN.md, which code comments also cite; [PLAN.md](../../PLAN.md#where-the-old-sections-went) says where each one is now.

## Progress log

- Scaffolded from CometWorks/client-plugin-template (`setup.py`, name WaterModShader); example patches removed. `Directory.Build.props.user` holds the local Bin64 path (not committed).
- `ClientPlugin/Log.cs`: `[WaterModShader]` log prefix. `Config.cs`: `Enabled`, `DebugDraw`, saved to `Storage/WaterModShader/WaterModShader.cfg`.
- `Bridge/WaterModBridge.cs`: registers on 50271 from `MySession.OnLoading` (raised in `LoadDataComponents`, before any `BeforeStart`), unregisters on `MySession.OnUnloading`. The mod's script assembly is found from the `HasWater` delegate's declaring type, so stale assemblies from earlier sessions are never used. Reflection: `WaterComponent.WaveTimer`, `Settings.Volumetric/Texture/EnableFoam`, `WaterUtils.GetWaveModifier`; each missing member is logged once. `WaterComponent` is read with `planet.Components.TryGet(Type, ...)`.
- `Bridge/WaterSnapshot.cs`: immutable `WaterSnapshot` per planet inside a `WaterFrame`, rebuilt each tick and published by volatile swap (`WaterModBridge.Current`).
- `DebugView/WaterDebugDraw.cs` (namespace `ClientPlugin.DebugView`): line/point billboards with the `Square` material. Cyan grid on the sphere at the radius, red markers at the mod's `GetClosestSurfacePoint`, yellow links between them.
- In-game result (live Workshop mod): the API was received with 35 entries; all reflection lookups were found (assembly `2200451495.sbm_Water`); one planet was logged with radius 59289 m, wave 1/0.04/3, tide 2/0.05, texture `JWaterOld`, not volumetric. The grid and markers line up with the mod's sea.
