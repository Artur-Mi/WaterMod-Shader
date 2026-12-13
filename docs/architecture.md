# Architecture (as built)

Where things are in the code today and how they connect. The reasons behind them are in [design.md](design.md) and
[decisions.md](decisions.md). When you add a file, a hook or a GPU slot, update this page in the same commit.

## In one paragraph

On the game thread, the plugin reads each water planet from the Water Mod (its API plus a little reflection), decides
which planets it draws, and hides the mod's sea on those. On the render side, Harmony hooks in the game's renderer draw
the sea as a GPU mesh into the HDR light buffer and depth buffer right before the atmosphere, and draw an underwater
volume pass right after it. The two sides share only immutable snapshots. Any error switches the renderer off for the
session and gives the sea back to the mod.

## Frame order

```
Render thread: MyRender11.DrawGameScene
 ├─ MyRenderScheduler.Init ............... prefix: LocalLightSplit.BeginFrame (M7: borrow and clear the copy if wanted)
 ├─ culling: MyShadowCascades.PrepareQueries ... prefix/finalizer: ShadowCascadeSkipPatch (M7: no usage-based
 │     cascade skip while the sea is drawn)
 ├─ jobs, recorded on deferred contexts:
 │   ├─ G-buffer: terrain, grids, characters (opaque)
 │   ├─ Lighting → LBuffer (HDR)
 │   │    ├─ point lights, spot lights
 │   │    ├─ ★ prefix on MyLightsRendering.RenderDirectionalEnvironmentLight:
 │   │    │     LocalLightSplit.Capture (M7: the copy holds only point and spot light)
 │   │    └─ sun + cascaded shadows, sky light (IBL), emissive, fog
 │   └─ MyTransparentRendering.Render
 │        ├─ ★ prefix on MyAtmosphereRenderer.RenderGBuffer: WaterRenderer.Draw
 │        │     M8: DynamicWaves.Update first (contacts in, simulation steps, display maps; compute stage),
 │        │     quadtree, light list (b10), scene copies (t20, t21), surface pass into LBuffer + depth,
 │        │     GlareDimming.Set; returns false when every pixel is under water (atmosphere and clouds skipped)
 │        ├─ Atmosphere: reads depth, so it hazes the sea like terrain
 │        ├─ ★ postfix on the same method: WaterRenderer.DrawVolume (M6: underwater volume pass)
 │        ├─ Clouds
 │        ├─ Billboards and particles: the mod's splashes and bubbles; glare dimmed by FlarePatch (M7)
 │        └─ GPU particles, glass, transparency resolve
 ├─ MyTransparentRendering.ConsumeWork ... postfix: GpuTimer.Collect, LocalLightSplit.EndFrame
 └─ Eye adaptation → bloom → tone mapping → FXAA   (the sea is in HDR, so all of this just works)
```

The game's light beams (`ReflectorCone*` billboards) are added on the game thread from the render components' `Draw`;
`BeamPatches` tints and dims them there (M7).

## Threads and hand-off

| Where it runs | What runs there | May touch |
|---|---|---|
| Game thread, every simulation tick | `Plugin.Update` → `WaterModBridge.Update`, `WaterTakeover.Update`, `WaterContacts.Update` (M8), `WaterDebugDraw.Draw`, `WaveParityProbe.Update`; the prefix on the mod's `WaterRenderComponent.Draw`; `UnderwaterFogPatch` (postfix on `MySectorWeatherComponent.ApplyCurrentWeather`); `BeamPatches` | Mod and game objects |
| Render thread | `LocalLightSplit.BeginFrame` / `EndFrame`, `GpuTimer.Collect`, `ShadowCascadeSkipPatch` | Render objects; the immediate context |
| Render jobs (worker threads, deferred contexts) | Lighting job: `LocalLightSplit.Capture`. Transparent job: `WaterRenderer.Draw` (with `DynamicWaves.Update`, `OceanQuadtree`, `WaterLights.Select`, `GlareDimming.Set`), `WaterRenderer.DrawVolume`, `FlarePatch` | `WaterSnapshot`, render objects, the context passed in. Never mod objects. No allocation, LINQ or locks per frame |

The hand-off is by immutable objects published with a reference swap:

- `WaterModBridge.Current`: a `WaterFrame` holding one `WaterSnapshot` per water planet, rebuilt every tick.
- `WaterRenderer.PublishHandled(WaterSnapshot[])`: the planets the plugin draws, set by `WaterTakeover`.
- `WaterContacts.Current` (M8): a `ContactFrame` with this tick's water contacts (grids, characters, objects,
  explosions), rebuilt every tick on the handled planets.
- `Config.Current`: plain fields, read on both sides; the renderer turns them into a `WaterQualitySettings` per frame.

The wave clock is extrapolated on the render side from the snapshot's `WaveTimer` and ticks per second, so waves move
smoothly at any frame rate and stop on pause (M2).

## Code map

```
ClientPlugin/
  Plugin.cs                  IPlugin entry: Init (Harmony PatchAll, bridge, takeover), Update (game thread),
                             LoadAssets (Pulsar's asset folder), OpenConfigDialog
  Preloader.cs               Pulsar preloader hook from the template (no namespace, on purpose)
  Config.cs                  every setting with its dialog text, the quality presets (ApplyPreset, SetDriven),
                             the WaterDebugView enum
  Log.cs                     log lines prefixed [WaterModShader]
  Bridge/
    WaterModBridge.cs        the mod's API (message 50271) plus reflection for what it lacks; builds the WaterFrame
    WaterSnapshot.cs         immutable per-planet data for the render side
    WaterContacts.cs         M8, game thread: the contacts that push the dynamic waves (entity query, grid cells,
                             surface height and rise rate, explosions), the CPU cost log
    ModSurfaceSuppression.cs hides the mod's sea on handled planets: prefix on the mod's Draw (patched by name per
                             session), or a filter on MyTransparentGeometry.AddBillboards if that fails
    ModWakeHiding.cs         M8: postfix on the mod's AnimatedBillboard constructor (patched by name per session)
                             that hides its wake sprites while the dynamic waves draw the wakes (HideModWakes)
  Render/
    WaterTakeover.cs         game thread: which planets the plugin draws, the fog-cancel flag, the HUD failure notice
    WaterRenderer.cs         render side: per-frame state, camera above/below, scene copies, surface and volume
                             passes, constants b8 and b9, binding and unbinding, the fail-safe
    OceanQuadtree.cs         CDLOD node selection on the cube-sphere, camera-relative in double
    WaveNoiseMirror.cs       C# float mirror of WaveNoise.hlsli, and the double-precision lattice split
    ShaderSet.cs             finds, flattens and compiles the shaders; the permutation index
    WaterQualitySettings.cs  the frame's quality settings: the config, or the CostSweep override
    WaterOptics.cs           the sea's optics, shared by the shader constants, GlareDimming and BeamTint
    DynamicWaves.cs          M8: dynamic-wave textures, the map and its anchor, the cascades' windows, contact routing,
                             the compute dispatches, the b8 constants and binding t5–t7; five simulations: each cascade's own
                             layer, and for cascades 1 and 2 an inherited layer of the finer contacts' copies
    WaterLights.cs           M7: the frame's light list (b10), spot shadow maps and reflector masks
    LocalLightSplit.cs       M7: the LBuffer copy taken before the game's sun and sky pass
    GlareDimming.cs          M7: light glare dimmed and tinted by the water between the camera and the light
    BeamTint.cs              M7: light beams tinted and dimmed under water
    GpuTimer.cs              D3D11 timestamp queries, the GpuTiming log, the CostSweep
  Patches/
    AtmosphereRendererPatch.cs  the surface pass (prefix), the volume pass (postfix), and the ConsumeWork postfix
    LocalLightSplitPatches.cs   frame start, and the prefix on RenderDirectionalEnvironmentLight
    UnderwaterFogPatch.cs       cancels the mod's underwater fog and sun dimming while the plugin draws that sea
    FlarePatch.cs               glare dimming
    BeamPatches.cs              beam tint
    ShadowCascadeSkipPatch.cs   keeps the sun shadow cascades updated while the sea is drawn
  DebugView/
    WaterDebugDraw.cs        DebugDraw: grid on each water sphere, markers at the mod's surface points
    WaveParityProbe.cs       ParityProbe: the GPU wave function against the mod's own
  Settings/                  the template's settings dialog generator (attributes → Pulsar dialog), ConfigStorage
  Tools/                     template helpers: the publicize list, IgnoresAccessChecksTo, preloader and transpiler
                             helpers, hashing
  Shaders/                   the Pulsar asset folder; also embedded in the DLL
    WaterCommon.hlsli        b8 globals, b9 patches, shared helpers (above/below test, water-to-air Fresnel)
    WaveNoise.hlsli          FastNoiseLite 3D Perlin port with the lattice split and the analytic gradient
    WaterLights.hlsli        M7: the b10 layout and the local-light functions
    DynamicWaves.hlsli       M8: sampling the dynamic-wave cascades (t5–t7): height, slope and foam at a point
    WaterVS.hlsl             surface vertex shader: SV_VertexID grid, CDLOD morph, swell and tide
    WaterPS.hlsl             pixel shader in three sets (opaque, WATER_REFRACTION, WATER_VOLUME) and the debug views
    UnderwaterVS.hlsl        full-screen triangle for the volume pass
    DynWavesCS.hlsl          M8: dynamic-wave compute shader (cs_5_0), modes STEP, DISPLAY, REMAP
tools/compile_shaders.py     offline compile check of every permutation (d3dcompiler_47)
WaterModShader.xml           PluginHub manifest; AssetFolder = ClientPlugin/Shaders
Directory.Build.props        build settings; reads Bin64 from Directory.Build.props.user (local, not committed)
```

## Shaders and permutations

- Entry points are `__vertex_shader` (vs_5_0) and `__pixel_shader` (ps_5_0), the names the game's compiler uses.
- `ShaderSet` flattens includes (the plugin's folder first for quoted includes, then the game's `Content/Shaders`, each
  file once) and compiles through `MyVertexShaders.Create` / `MyPixelShaders.Create`, which cache the bytecode and
  recompile after device resets.
- Pixel shader permutations: 3 sets (opaque; `WATER_REFRACTION`; `WATER_VOLUME`) × 4 shadow variants (`NO_SHADOWS`,
  and the game's LOW, NORMAL and HIGH gathers). `ShaderSet.Variant` picks one. Vertex shaders: `WaterVS`,
  `UnderwaterVS`. Compute (M8): `DynWavesCS` in three modes (`DYN_MODE_STEP`, `DYN_MODE_DISPLAY`, `DYN_MODE_REMAP`).
  17 in all; `tools/compile_shaders.py` compiles the same list.
- Everything else (refraction strength, reflections, caustics, local lights, debug views) is a constant, not a
  permutation. With a feature off its loop runs zero times.
- `ShaderSet.Files` lists the files extracted from the DLL when Pulsar gives no asset folder: a new shader file must be
  added there. M8 added `DynamicWaves.hlsli` and `DynWavesCS.hlsl`.

## GPU resources and slots

| Slot | Contents | Set by | Passes |
|---|---|---|---|
| b0 | the game's frame constants | `BindLighting` | all |
| b4 | `CascadeConstantBuffer`; restored to `CascadeConstantBufferOld` on all stages afterwards | `BindLighting`, with shadows | all |
| b8 | `WaterGlobals` (vertex and pixel shader): the `Globals` struct, the detail vectors, then 10 M8 vectors (`DynParams` .. `DynCascadeB[2]`, `FoamPast`); size `WaterRenderer.GlobalsSize` | `WriteGlobals` | all |
| b9 | `WaterInstances`: per patch 7 `float4` (face axes with the corner's cube coordinates and grid step; then the frame's anchor, the same for every patch: sphere point, direction, noise cell and offset) | per draw | surface |
| b10 | `WaterLights`: header + 32 × `WaterLightData` (160 bytes each) | `WaterLights.Bind` | surface, volume |
| b11, t0, t1, t2, u0, u1 (compute stage) | M8: `DynSim` constants (24 736 bytes: 10 header float4, 512 contacts per layer x 3 float4), the state read, the inherited layer's state (display mode only), the foam's momentum read (t2) and written (u1) by the step and remap modes (M8 step F0), and the texture written by `DynWavesCS` | `DynamicWaves.Update`, unbound after each dispatch | dynamic waves |
| t0–t4 | the G-buffer, for emissive | `DrawVolume`, only with the local-light split | volume |
| t5–t7 | M8: dynamic-wave cascades 0–2 (height, slope, foam); nulls while the dynamic waves are off | `DynamicWaves.Bind` in `Begin` (vertex and pixel) and `DrawVolume` (pixel); `DynamicWaves.Unbind` | surface (vertex and pixel), volume |
| t10 | skybox | `BindLighting` | all |
| t11, t17 | close and far environment probes | `BindLighting` | all |
| t15 | ambient BRDF lookup | `BindLighting` | all |
| t16 | cascaded shadow map array | `BindLighting`, with shadows | all |
| t20 | scene colour copy (LBuffer before the sea) | `Begin` and `DrawVolume`, with refraction or under water | surface, volume |
| t21 | scene depth copy (before the sea) | same | surface, volume |
| t22 | the main depth, with the sea in it | `DrawVolume` | volume |
| t23–t26 | spotlight shadow maps, up to 4 | `WaterLights.Bind` | surface, volume |
| t27–t30 | spotlight reflector masks, up to 4 | `WaterLights.Bind` | surface, volume |
| t31 | `WaterLocalLight`: the LBuffer copy taken before the sun and sky pass | `DrawVolume` | volume |
| s0–s5 | the game's standard samplers | `BindLighting` | all |
| s3 (vertex stage) | M8: the game's wrap sampler, for the dynamic-wave cascades in `WaterVS` | `DynamicWaves.Bind` | surface |
| s15 | shadow comparison sampler | `BindLighting` (with shadows) and `WaterLights.Bind` | all |

`BindLighting` is shared by both passes. Rules that come with this table (more in [conventions.md](conventions.md#gpu-state)):

- b8, b9 and b10 are set straight on the device context: the game's stage caches only cover b0–b7.
- `MyRenderContext.GetObjectCB(size)` returns one buffer per size, so b8, b9 and b10 must have different sizes
  (`WaterLights` checks and pads b10 at start-up), and b10 is mapped again in the volume pass because the atmosphere
  pass in between may have used a buffer of that size.
- Everything bound is unbound afterwards (`WaterRenderer.UnbindCommon`). b0, the samplers and s15 are left as the
  transparent stage expects them.
- The scene copies are borrowed from `MyManagers.RwTexturesPool` each frame, shared by both passes, and released
  after the volume pass.

## Settings flow

`Config.Current` is loaded and saved by `ConfigStorage` (`WaterModShader.cfg`). Each frame the renderer reads a
`WaterQualitySettings`: normally `FromConfig`, or `ForPreset` while the CostSweep runs, so the sweep never changes the
saved settings. `Quality` drives Refraction, Reflections, Caustics, Ripples, Glow, MeshDetail, LocalLights,
LocalLightCount and LocalLightShadows through `ApplyPreset`; changing one of those by hand (`SetDriven`) switches
`Quality` to Custom.

## A planet is drawn by the plugin only when

`WaterTakeover` checks, on the game thread, every tick: `Enabled` is on; the renderer has not failed and its shaders
compiled; MSAA is off; the mod's sea can be hidden; the planet's water is not `Volumetric`; its texture is one of the
mod's water materials (`JWater`, `JWater2`, `JWaterDark`, `JWaterFull`, `JWaterFullLight`, `JWaterLight`,
`JWaterOld`, `JOcean`). Every other planet keeps the mod's billboards. Each change is logged as `Sea renderer: ...`.

## Fail-safe paths

| What fails | What happens |
|---|---|
| Anything in `WaterRenderer.Draw` or `DrawVolume`, or a shader compile | The renderer is off for the session; the handled set empties at the next tick, so the mod's sea returns; logged and shown on the HUD |
| `Plugin.Update` | The plugin is off until restart; the handled set is emptied and the mod's sea restored |
| A reflected member of the mod is missing | Only the feature that needs it is off; logged once |
| The mod's `Draw` cannot be patched | Falls back to filtering the sea billboards in `AddBillboards` |
| `LocalLightSplit` | Only the split is off for the session (M6 look under water) |
| `GpuTimer` | Only the timing is off |
| `DynamicWaves` (M8), or its compute shaders do not compile | Only the dynamic waves are off for the session; the sea stays (flat dynamic maps) |
| `WaterContacts` (M8) | The dynamic waves get no objects for the session; the simulation keeps running |

## Files written at run time

All under `%APPDATA%\SpaceEngineers\`:

- `Storage\WaterModShader\WaterModShader.cfg`: the settings.
- `Storage\WaterModShader\Shaders\*.flat.hlsl`: the flattened shaders the game compiled. Read these when a compile
  error's line number does not match the source.
- `Storage\WaterModShader\ShaderSources\`: the embedded shaders, extracted when Pulsar gave no asset folder.
- `SpaceEngineers_*.log`: the game log, with the plugin's `[WaterModShader]` lines.
