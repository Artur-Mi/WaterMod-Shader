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
 │        │     quadtree, light list (b10), hull water and FFT waves (compute), scene copies (t20, t21), the sea: first where it is (depth), then its light (LBuffer),
 │        │     GlareDimming.Set; returns false when every pixel is under water (atmosphere and clouds skipped)
 │        ├─ Atmosphere: reads depth, so it hazes the sea like terrain; then that planet's clouds
 │        ├─ ★ postfix on the same method: WaterRenderer.DrawVolume (M6: underwater volume pass), DrawSpray (M8 step 7)
 │        ├─ Clouds that belong to no atmosphere
 │        ├─ Billboards and particles: the mod's splashes and bubbles, but not its puff where one of ours plays (M8, D27); glare dimmed by FlarePatch (M7)
 │        ├─ GPU particles, glass
 │        ├─ ★ prefix on MyTransparentRendering.ResolveOIT: WaterRenderer.DrawBeforeGlass (M8, D23: the water between the eye and the glass, once both of the game's glass renderers have drawn)
 │        └─ transparency resolve
 ├─ MyTransparentRendering.ConsumeWork ... postfix: GpuTimer.Collect, LocalLightSplit.EndFrame
 └─ Eye adaptation → bloom → tone mapping → FXAA   (the sea is in HDR, so all of this just works)
```

The game's light beams (`ReflectorCone*` billboards) are added on the game thread from the render components' `Draw`;
`BeamPatches` tints and dims them there (M7).

## Threads and hand-off

| Where it runs | What runs there | May touch |
|---|---|---|
| Game thread, every simulation tick | `Plugin.Update` → `WaterModBridge.Update`, `WaterTakeover.Update`, `WaterDebugDraw.Draw`, `WaveParityProbe.Update`; the prefix on the mod's `WaterRenderComponent.Draw`; `UnderwaterFogPatch` (postfix on `MySectorWeatherComponent.ApplyCurrentWeather`); `BeamPatches` | Mod and game objects |
| Render thread | `LocalLightSplit.BeginFrame` / `EndFrame`, `GpuTimer.Collect`, `ShadowCascadeSkipPatch` | Render objects; the immediate context |
| Render jobs (worker threads, deferred contexts) | Lighting job: `LocalLightSplit.Capture`. Transparent job: `WaterRenderer.Draw` (with `OceanQuadtree`, `WaterLights.Select`, `GlareDimming.Set`), `WaterRenderer.DrawVolume`, `FlarePatch` | `WaterSnapshot`, render objects, the context passed in. Never mod objects. No allocation, LINQ or locks per frame |

The hand-off is by immutable objects published with a reference swap:

- `WaterModBridge.Current`: a `WaterFrame` holding one `WaterSnapshot` per water planet, rebuilt every tick.
- `WaterRenderer.PublishHandled(WaterSnapshot[])`: the planets the plugin draws, set by `WaterTakeover`.
- `HullShape.Current` (M8): the `HullState` of the ship whose water is simulated: its shape, velocity and matrix of this
  tick, or null. Where the ship is drawn in the frame comes from the renderer's own object of the grid
  (`MyIDTracker<MyActor>`, by the id in the state), because the game thread may be a tick ahead of the picture.
- `HullShape.Others` (contact step 3): the same for the other ships that make waves near the camera, at most as many as the setting `OtherShips` says. Set before
  `Current`, so that a ship that stops being the first one is never in neither.
- `DryRooms.Current` (M8 step 4): the nearest grids with airtight rooms or a dry hold, as of this tick. Placed the same way.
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
    DryRooms.cs              M8 step 4, game thread: finds the grids near the camera that keep the sea out and reads them again every
                             0.5 s on another thread: airtight rules, the blocks' real shapes, how the grid lies in the sea. A part that breaks
                             off a grid takes its rooms along
    DryShape.cs              M8 step 4: what holds water back in a grid, as numbers; triangles to cells
    DryVolume.cs             M8 step 4: pours the sea over a DryShape: its dry cells, and the walk of a ray through them. Numbers only: the prototype
                             checks it
    Flood.cs                 M8 step 7b: the rooms of a DryVolume that have a hole: their volume, their openings, how high the water stands in each.
                             Numbers only: the prototype checks it
    Burst.cs                 M8 step 7b: the largest of those rooms for the simulation: its walls as volumes of distances, when it starts and ends.
                             Numbers only: the prototype checks it
    HullShape.cs             M8, game thread: picks the ship and the others that make waves, publishes a HullState of each every tick
    FollowedShip.cs          one of those ships: how it moves, which way it points, its blocks as a volume. One shape is read at a time
    Plunge.cs                M8 step 7c: when the sea closes over that ship, and how much of that water shows. Numbers only: the prototype checks it
    Fall.cs                  M8 step 7e: when that ship falls into the sea, from just before it touches until it lies calm. Numbers only: the prototype
                             checks it
    SplashWatch.cs           M8 step 7d, game thread: the small things near the camera that go through the sea's surface, each a splash; leaves the
                             mod's puff out there: a prefix on the game's MyParticlesManager.TryCreateParticleEffect, put on at the start
    Splash.cs                M8 step 7d: one such splash, and how all of them go to the shaders. Numbers only: the prototype checks it
    HullField.cs             M8: a hull as a volume of distances, built on a thread of its own; the immutable HullState.
                             Numbers only: the prototype checks it
    ModWakeHiding.cs         M8: leaves the mod's wake sprites out at every ship with water of ours, simulated or light: a postfix on the mod's
                             AnimatedBillboard constructor, patched by name per session
    ModSurfaceSuppression.cs hides the mod's sea on handled planets: prefix on the mod's Draw (patched by name per
                             session), or a filter on MyTransparentGeometry.AddBillboards if that fails
  Render/
    WaterTakeover.cs         game thread: which planets the plugin draws, the fog-cancel flag, the HUD failure notice
    WaterRenderer.cs         render side: per-frame state, camera above/below, scene copies, surface and volume
                             passes, constants b8 and b9, binding and unbinding, the fail-safe
    OceanQuadtree.cs         CDLOD node selection on the cube-sphere, camera-relative in double
    WaveNoiseMirror.cs       C# float mirror of WaveNoise.hlsli, and the double-precision lattice split
    ShaderSet.cs             finds the shaders and creates the permutations in use, on threads of its own; the index
    ShaderText.cs            a shader's whole source and the name its compiled form ships under; the prototype uses it too
    ShippedShaders.cs        hands the game shipped compiled shaders when its shader cache has none
    WaterQualitySettings.cs  the frame's quality settings: the config, or the CostSweep override
    WaterOptics.cs           the sea's optics, shared by the shader constants, GlareDimming and BeamTint
    WaterLights.cs           M7: the frame's light list (b10), spot shadow maps and reflector masks
    LocalLightSplit.cs       M7: the LBuffer copy taken before the game's sun and sky pass
    GlareDimming.cs          M7: light glare dimmed and tinted by the water between the camera and the light
    BeamTint.cs              M7: light beams tinted and dimmed under water
    HullFluid.cs             M8: the hull water simulation, a half step per frame, compute only, and the height
                             patch the sea is drawn with (step 5). Runs with the setting HullWater while a ship moves, and for
                             the debug view HullWater.
                             Its kernels compile on a thread of their own
    Fleet.cs                 contact step 3: the ships with light water: which there are, when each of them steps, and the two stacks of pictures
                             the sea reads their waves and foam from. Fails apart from the simulation
    LightShip.cs             the water of one of them: waves, foam and drops without the simulation, by some of its kernels
    LightLay.cs              where the light water's grid of waves lies and how the ship moves through it; only arithmetic, the prototype compiles the same file
    HullSpray.cs             M8 step 7: draws the spray, quads at half size and then one full-screen pass. Fails alone
    Splashes.cs              M8 step 7d: the splashes of small things, for the sea's shader, the spray and the bubbles. Fails alone
    HullBubbles.cs           M8 step 6: draws the bubbles in a ship's water for an eye in it: haze at a quarter, single bubbles at half size, then one full-screen pass. Fails alone
    SpraySprite.cs           M8 step 7: the pictures of drops and mist, worked out; the prototype uses the same
    SeaWaves.cs              the FFT waves of the open sea: the map of their slopes, every frame, compute only. Fails alone
    SeaAir.cs                the air over the whole sky for the sea to mirror, by the game's atmosphere shader. Fails alone
    SeaMirrorMap.cs          the small copy of what stands above the water, for the sea to mirror; what each level of it costs. Fails alone
    MipMap.cs                a map a compute shader writes, with mip levels: for these three
    SeaSpectrum.cs           which waves those are, and where their tiles lie on the planet; the prototype uses the same
    DryWater.cs              M8 step 4: the dry rooms of this frame for the shaders (b11, t7) and for the light glare
    FloodSurfaces.cs         M8 step 7b: the level water in rooms that fill or drain, drawn in the sea's first step. Fails alone
    BurstSurface.cs          M8 step 7b: the simulated water in a room, drawn in the sea's first step after FloodSurfaces. Fails alone
    GlassMap.cs              M8 step 7b: where the game's glass is on the screen, as a depth map. Fails alone
    SeaShade.cs              the shade in the water, a small map drawn between the sea's two steps. Fails alone
    SeabedShade.cs           softens the sun's shadows on the seabed, in the game's mask of them, before the game lights the scene. Fails alone
    FloodLay.cs              M8 step 7b: how the square for it lies in a room, and its holes. Arithmetic only
    SeaParts.cs              marks tiles of the screen and cuts it into rectangles by what code the sea needs there: a ship's water (and whether anything falls into the sea), lamps, neither. Arithmetic only
    CausticNoise.cs          the noise of the light on the seabed, worked out; CausticMap.cs puts it on the card. Fails alone
    FoamPattern.cs           the pattern of a ship's foam, worked out; FoamPatternMap.cs puts it on the card. Without it foam is smooth
    HullBox.cs               M8: where the simulation's box lies around the ship and the constants of HullField.hlsli.
                             Arithmetic only: the prototype checks it
    GpuTimer.cs              D3D11 timestamp queries, the GpuTiming log, the CostSweep
  Patches/
    AtmosphereRendererPatch.cs  the surface pass (prefix), the volume pass, the bubbles and the spray (postfix), the water before glass, and the ConsumeWork postfix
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
    WaterVS.hlsl             surface vertex shader: SV_VertexID grid, CDLOD morph, swell and tide
    SeaPlacePS.hlsl          the sea's first step: how far off it is and its swell, for each pixel that shows it
    PaneTintPS.hlsl          M8, D23: between the two steps, dark glass under the sea into the scene copies
    SeaShadePS.hlsl          between the two steps, too: how much sun gets into the water under each 8 x 8 pixels
    SeabedShadePS.hlsl       in the game's light pass: the game's mask of the sun's shadows, with soft, swaying edges under the sea
    SunBeside.hlsli          one look at the sun's shadow maps some metres beside a place, for it and for the seabed
    WaterPS.hlsl             the light, from those: pixel shader in four sets (opaque, WATER_REFRACTION, WATER_VOLUME, WATER_SPRAY), once more with WATER_BUBBLES, and the debug views
    UnderwaterVS.hlsl        full-screen triangle, for the sea's second step and the volume pass
    RoomLightVS.hlsl         the same triangle on frames with watertight rooms: brings along how much sun gets into the flooded room nearest the eye (M8, D24)
    SeaWavesCS.hlsl          the FFT waves: rows, then columns (cs_5_0)
    SeaWaves.hlsli           reads their map, and what light does on rough water: mirrored sky, sun and lamps
    SeaMirrorCS.hlsl         the small copy of the screen: only what stands above the water, does not face up and is near enough (cs_5_0)
    SeaMirror.hlsli          ships and shores mirrored in the sea, from that copy; the prototype compiles the same files
    SeaAirCS.hlsl            the map of the air: the game's atmosphere, once per direction (cs_5_0)
    SeaAir.hlsli             where a direction lies in it, and reading it
    HullFluidCS.hlsl         M8: the hull water kernels (cs_5_0), one per define; the prototype compiles the same file
    HullLightCS.hlsl         contact step 3: the light water's kernels (cs_5_0), on top of HullFluidCS.hlsl; the prototype compiles the same file
    DryRooms.hlsli           M8 step 4: is a point dry, and how much of a ray is; only in the DRY_ROOMS shaders
    FloodVS/PS.hlsl          M8 step 7b: the water in a flooding room, a square cut to the room's cells and a patch at each hole
    FloodMouths.hlsli        M8 step 7b: what those two share: the rooms and holes, and how high the water is beside a hole
    RoomMouth.hlsli          M8 step 7b: one hole: how high the water stands in it, and how far a point is from it
    HullRoom.hlsli           M8 step 7b: is a point in the room the simulation floods; for its kernels and BurstPS
    BurstVS/PS.hlsl          M8 step 7b: that room's box, and a march through the water's surface in it
    HullPatchKernels.hlsli   M8 step 5: the kernels that make the height patch; the prototype compiles the same file
    HullPatch.hlsli          M8 step 5: the height patch as the sea reads it (vertex, pixel and underwater shaders)
    Fleet.hlsli              contact step 3: the waves and foam of all ships with light water, added up for the sea
    HullRing.hlsli           M8 step 7e: the wave of a ship that fell, beyond the box: what K_RING writes down along a line round her, and the sea reads
    HullFoam.hlsli           M8 step 6: the foam map as the sea reads it, and how foam looks (the prototype's)
    Splash.hlsli             M8 step 7d: b13, the splashes of small things; how a drop of one flies
    HullSpray.hlsli          M8 step 7: a drop in the list and where it is in this frame
    HullSprayVS/PS.hlsl      M8 step 7: a quad for each drop, added up at half size
    HullBubblesVS/PS.hlsl    M8 step 6: a quad for each bubble of the simulation: haze, or with SINGLE a handful of single bubbles
    HullField.hlsli          M8: the hull's volume, the swell over the box and b12, for the kernels and the debug view
tools/compile_shaders.py     offline compile check of every permutation (d3dcompiler_47)
WaterModShader.xml           PluginHub manifest; AssetFolder = ClientPlugin/Shaders
Directory.Build.props        build settings; reads Bin64 from Directory.Build.props.user (local, not committed)
```

## Shaders and permutations

- Entry points are `__vertex_shader` (vs_5_0) and `__pixel_shader` (ps_5_0), the names the game's compiler uses.
- `ShaderSet` flattens includes (the plugin's folder first for quoted includes, then the game's `Content/Shaders`, each
  file once) and compiles through `MyVertexShaders.Create` / `MyPixelShaders.Create`, which cache the bytecode and
  recompile after device resets.
- **The sea is drawn in two steps** (`WaterRenderer.DrawSea`). The mesh with `SeaPlacePS` writes the main depth and two maps (depth; the swell's
  slope and height). The sign of the depth says which side of the sea is seen; the volume pass reads it too, so that both agree at the waterline. Then a triangle over the screen lights each of those pixels once with `WaterPS`, in rectangles
  (`SeaParts`, made of 32 x 20 tiles on which each ship marks where her waves and foam can be): each with the shader that has only the code it needs, by the macros `NO_SHIP`, `NO_FALLS` (nothing small and no ship is falling into the sea: most frames), `NO_FLOOD` (dry rooms are near, but no water stands in one: also most frames), `NO_LAMPS` and `NO_DEBUG`. The rectangles lie on
  even pixels, and the pictures of all those shaders are the same to the bit where the code they lack has nothing to do. **Whatever adds something to a
  part of the sea must mark its place there**, or it ends at a straight line. Of a ship that is where her box is and where it has lain in the last 35 s (`HullBox.Leave`), as foam is laid down nowhere else; all of her foam map while she sinks or falls in. A debug view draws all of the screen with all of the code.
- **The shade in the water** (`SeaShade`, with shadows on) is drawn between those two steps, from the first one's depth, into a map of one texel for 8 × 8 pixels. The sea takes the
  light it scatters itself from there. Its mirror and glitter keep the shadow on the surface, the seabed has its own ([why](milestones/sea-surface.md#one-shadow-of-a-ship-2026-12-29)).
  The opaque sea of Low has no copy of the scene's depth, which says how deep the water is. For it `SeaShade.TakeDepth` keeps one texel of that depth for each 8 × 8 pixels, in `Begin`, before the sea is drawn into it ([why](milestones/sea-surface.md#the-same-on-low-2026-12-30)).
- **Shadows on the seabed** (`SeabedShade`, with `Caustics`, refraction and shadows on, up to 250 m over the sea, by day) are the game's own work, and so is their light. The plugin only hands the game another mask: a prefix on
  `MyLightsRendering.RenderDirectionalEnvironmentLight` draws it from the game's and puts it in place of that. It runs on the lighting job, **before** the sea's pass of the same frame and at the same time as that on the CPU. So the sea's pass arms it for the next frame, all it needs is copied
  at frame start (`BeginFrame`, render thread), and the FFT waves it reads are the last frame's. The light patterns on the seabed take their shadow from the same mask ([why](milestones/sea-surface.md#a-soft-shadow-on-the-seabed-2026-12-29)).
- Pixel shader permutations: 4 sets (opaque; `WATER_REFRACTION`; `WATER_VOLUME`; `WATER_SPRAY`, M8 step 7, only while a ship throws some) × 4 shadow variants (`NO_SHADOWS`,
  and the game's LOW, NORMAL and HIGH gathers). `ShaderSet.Variant` picks one. Vertex shaders: `WaterVS`,
  `UnderwaterVS`, `RoomLightVS`, and the pairs `HullSprayVS` (also without shadows), `HullSprayPS`, `HullBubblesVS`, `HullBubblesPS` (with and without `SINGLE`, the first also without shadows), `FloodVS`, `FloodPS`, and `BurstVS`, `BurstPS`; `SeaPlacePS` and `PaneTintPS`, and `SeaShadePS` and `SeabedShadePS` in two forms each. The first two sets come in five kinds (plain, a ship's water, lamps, both, all with the debug views). All but the spray again with `DRY_ROOMS` (M8 step 4: only when a watertight room is near). `WATER_GLASS`, the volume set once more for the water before the game's glass alone, with and without `DRY_ROOMS`. `WATER_BUBBLES`, without shadows, only for an eye in a ship's bubbles, with and without `DRY_ROOMS`. 118 in all, of which a game makes 8 to 20. 2 compute kernels for the FFT waves (`SeaWaves.Macros`), one for the air (`SeaAir`), and 47 more (M8, `HullFluid.Macros`); `tools/compile_shaders.py` compiles the
  same list.
- Everything else (refraction strength, reflections, caustics, local lights, debug views) is a constant, not a
  permutation. With a feature off its loop runs zero times.
- **Our code waits for no compile, but on native Linux the game does.** LinuxCompat's `libD3DCompiler.so` holds one mutex
  around every compile and every preprocessing, which the game needs for each shader it loads, cached or not: while one of
  ours compiles (13 s) the game stands still. Only the shipped files avoid that. Each frame `ShaderSet.Usable(settings)` asks for the permutations no frame can do without
  (the first step, surface, surface with refraction, underwater); the kinds for ships and lamps follow (`ShaderSet.Prepare`), and until they are
  there the plain sea stands in. What is missing starts on a thread of its own (three at once), and the mod
  draws its sea until then. After a change of settings another shadow filter stands in (`ShaderSet.Resolve`).
- **Compiled shaders ship** in `ClientPlugin/Shaders/Compiled`, written by `tools/compile_shaders.py`: one file each, named
  by a hash of the source with the game's headers, profile and macros (`ShaderText.Key`). `ShippedShaders.Offer`, called right
  before the shader it is for is made (the next one made on that thread takes the file, whatever it is), works out the
  same name with the player's own headers; when the game then finds nothing in its own cache, a postfix on
  `MyShaderCache.TryFetch` hands it the file and stores it there. When the game's
  headers or our source differ, the name does not fit and the game compiles. The files hold machine code only, no source and
  no names, but the code of the game's functions our shaders call is in it. The folder is not in git before the release.
- `ShaderSet.Files` lists the files extracted from the DLL when Pulsar gives no asset folder: a new shader file must be
  added there.

## GPU resources and slots

| Slot | Contents | Set by | Passes |
|---|---|---|---|
| b0 | the game's frame constants | `BindLighting` | all |
| b4 | `CascadeConstantBuffer`; restored to `CascadeConstantBufferOld` on all stages afterwards | `BindLighting`, with shadows | all |
| b8 | `WaterGlobals` (vertex and pixel shader) | `WriteGlobals` | all |
| b9 | `WaterInstances`: per patch 7 `float4` (face axes with the corner's cube coordinates and grid step; then the frame's anchor, the same for every patch: sphere point, direction, noise cell and offset) | per draw | surface |
| b10 | `WaterLights`: header + 32 × `WaterLightData` (160 bytes each) | `WaterLights.Bind` | surface, volume |
| t0–t4 | the G-buffer, for emissive | `DrawVolume`, only with the local-light split | volume |
| t10 | skybox | `BindLighting` | all |
| t11, t17 | close and far environment probes | `BindLighting` | all |
| t15 | ambient BRDF lookup | `BindLighting` | all |
| t16 | cascaded shadow map array | `BindLighting`, with shadows | all |
| t20 | scene colour copy (LBuffer before the sea) | `Begin` and `DrawVolume`, with refraction or under water | surface, volume |
| t21 | scene depth copy (before the sea) | same | surface, volume |
| t22 | the main depth, with the sea in it | `DrawVolume` | volume |
| t4, t22 (pixel stage) | the sea's first step: how far ahead it is (R32F, 0: no sea, less than 0: seen from below), the swell's slope and height (RGBA16F); only while the second step draws | `DrawSea` | surface |
| t3 (pixel stage) | the shade in the water (RG8, an eighth of the screen a side: share of the sun's light times how much sea there is, and that), with shadows; only while the second step draws | `SeaShade.Draw`, `Unbind` | surface |
| t21 (pixel stage) | without refraction only: the main depth, for `SeaShade.TakeDepth`; then what that made of it (R32F, an eighth of the screen a side), for `SeaShade.Draw`. Unbound after each | `SeaShade` | the shade in the water |
| b8, b4, t0, t16, t18, t20, t21, s0–s5, s15 (pixel stage, in the game's light pass) | the sea, its tide and waves (176 bytes); the game's cascades, G-buffer depth and shadow maps; the last frame's FFT waves; the game's mask of the sun's shadows; where edges are near (R8, an eighth of the screen a side). Ours unbound at once; the blend state is set back to what that pass expects | `SeabedShade.Draw` | the game's light pass |
| t2 (surface), t12 (volume) (pixel stage) | that mask as we made it (R8, as large as the screen), for the light patterns on the seabed; only on frames that have one | `SeabedShade.Bind`, `Unbind` | surface, volume |
| t18 (pixel stage) | the first of those two maps again, of the sea the camera is at: which side of it is seen, and where | `DrawVolume` | volume |
| t1 (pixel stage) | the pattern of foam, 2 layers of 1024 × 1024 with mip levels (RGBA8_SNORM, 11 MB), 20 m, repeating; read with s3 | `FoamPatternMap.Bind`, `Unbind` around the sea's second step | surface |
| t14 (pixel stage) | the noise of the light on the seabed, 128³ (R16_SNORM), repeating; with `Caustics` | `BindLighting`, `UnbindCommon` | surface, volume |
| t23–t26 | spotlight shadow maps, up to 4 | `WaterLights.Bind` | surface, volume |
| t27–t30 | spotlight reflector masks, up to 4 | `WaterLights.Bind` | surface, volume |
| b11, b12, t0–t4, u0–u2 (compute stage) | M8: the simulation's constants (224 bytes), the hull and its box (`HullConstants`, 384 bytes) and the kernels' buffers; for one frame also those of the box before, when a sinking ship's box takes its water over | `HullFluid.Update`, before `Begin`; unbound after it | hull water |
| b13, u0–u1, t0–t3 (compute stage) | contact step 3: the light water's constants (`LightConstants`, 96 bytes) and its buffers, for each ship that has some, beside b11 and b12 | `Fleet.Update`, right before `HullFluid.Update`; unbound after it | hull water |
| b11, t7 (pixel stage) | M8 step 4: up to 4 grids with dry rooms and the water levels in their flooding ones, and the room whose light is measured (496 bytes), and their cells, only on frames that have one | `DryWater.Bind`, `Unbind` | surface, volume |
| b11, t7, and with a flooded room and shadows b0, b4, t16, s15 (vertex stage) | M8, D24: the dry-room constants and cells, the frame's constants and the sun's shadow maps, for `RoomLightVS` | `DryWater.SetTriangle`, `Unbind` | the sea's second step, volume, the water before glass |
| b11 (vertex stage), b13 (pixel stage) | M8 step 7b: up to 16 rooms with water of their own and the 32 holes in which it meets other water (2560 bytes), only while there is one | `FloodSurfaces.Draw`, unbound after it | the sea's first step |
| t8, t9, s2 (compute stage) | M8: the swell over the box, the hull's volume of distances (3D texture), the game's linear sampler | same | hull water |
| t10 (compute stage) | M8 step 7b: the room the water bursts into, its hole counted in, as distances (3D texture); only while there is one | same | hull water |
| b12 (vertex and pixel stage); t8, t9, t21 (pixel stage) | M8 step 7b: the box; the water's surface in that room (3D texture, R16F, cells half as large as the simulation's), the room as at t10, the scene's depth | `BurstSurface.Draw`, unbound after it | the sea's first step |
| b12, t32 (vertex and pixel stage), t33 (pixel stage) | contact step 3: behind the box in b12 how many ships have light water, and six `float4` for each of up to 8 (with the box 1168 bytes); their height patches, 8 layers of 256 × 256 (RGBA16F, 4 MB), and foam maps, 8 layers of 512 × 512 (RG16F, 8 MB). Past t31, the last one the game's state cache knows: set straight on the device context | `HullFluid.BindView`, `UnbindView` | surface, volume, spray, bubbles |
| b12, t5 (vertex and pixel stage) | M8 step 5: the box, and the height patch (height, slope along the box's x and z), only while a ship makes waves, falls in or goes under, or water bursts into a room. Under the patch's own rows 256 more: the wave of a ship that fell, for beyond the box (`HullRing.hlsli`) | `HullFluid.BindView`, `UnbindView` | surface, volume |
| t6 (pixel stage) | M8 step 6: the foam map (foam, bubbles), 512 × 512 texels of 0.25 m (0.5 or 1 m where a ship longer than 128 m goes under) lying still in the world, while a ship makes waves and up to 30 s after | same | surface |
| t8, t9 (pixel stage) | the swell map and the hull's volume, only while `DebugView` is `HullWater` | same | surface |
| b0, b4, b8, b12, t0, t16, s15 (vertex stage); b8, b12, t8, t22 (pixel stage) | M8 step 7: the list of drops (t0) and the sun's shadow maps, looked up for each (t16); the drops' pictures, then the half-size sum (t8: amount, that times depth, times sun; RGBA16F); the scene's depth (t22). The second pass binds the lighting inputs and lights of the other passes too | `HullSpray.Draw`, `Unbind` | spray |
| b0, b4, b8, b12, t0, t16, s15 (vertex stage); b8, b12, t8, t9, t22 (pixel stage); with dry rooms their slots, too | M8 step 6: the list of bubbles (t0) and the sun's shadow maps, looked up once for each (t16); the drops' pictures, then the two small sums (t8, t9: amount, that times depth, times sun, times sky; RGBA16F); the scene's depth (t22). The second pass binds the lighting inputs and lights of the other passes too | `HullBubbles.Draw`, unbound after it | bubbles |
| t18 (pixel stage) | the FFT waves: slopes and their squares, 3 layers of 256 × 256 with mip levels; read with s3, which repeats | `SeaWaves.Bind`, `Unbind` | surface |
| t19 (pixel stage) | the air over the sky, 128 × 128 with mip levels; the alpha of its first three texels: the light of the sky | `BindLighting`, `UnbindCommon` | all |
| b0, b1 and b2 (one buffer, 192 bytes), t5, t10, u0, s0–s5 (compute stage) | the frame's constants, the game's `AtmosphereConstants` with ours behind them, its density table, the skybox | `SeaAir.Update`, before `Begin` | the map of the air |
| t13 (pixel stage) | M8 step 7b: the water's surface in the room the simulation floods (as t8 of `BurstSurface.Draw`), for an eye in there; only while there is one | `HullFluid.BindBurst`, `UnbindView` | volume, the water before glass |
| t12, t13 (pixel stage) | the small copy for the mirror, half or a quarter of the screen, with mip levels: share and share / depth (RG16F), light (RGBA16F); only with `Reflections` on. The game's own lights use t12 to t14 in their pass and set them there | `SeaMirrorMap.Bind`, `Unbind` | surface |
| b0, b1, t0, t1, u0, u1 (compute stage) | the frame's constants, the screen's rays and the sea's level (80 bytes), the scene copies; unbound at once | `SeaMirrorMap.Update`, in `Begin` after the scene copies | the small copy |
| b13 (pixel stage; vertex stage) | M8 step 7d: up to 24 splashes of small things (`WaterSplashes`, 1552 bytes), only while there is one | `Splashes.Bind`, `Unbind` around the sea's second step; `Splashes.DrawDrops`, `DrawBubbles` | surface; spray, bubbles |
| b11, t0, u0 (compute stage) | the FFT waves' clock (64 bytes), spectrum and half-done transform; unbound at once | `SeaWaves.Update`, before `Begin` | FFT waves |
| t31 | `WaterLocalLight`: the LBuffer copy taken before the sun and sky pass | `DrawVolume` | volume |
| t31 (pixel stage) | M8, D23: `PaneDepth`, the depth of dark glass, only while a room with water of its own is near, or a grid that reaches into the sea (`DryRooms.InTheSea`) | `Begin` | surface, and with t4 and t22 `GlassMap.Tint` between the sea's two steps |
| t22, and the depth target, read only | M8, D23: the depth of all glass, in place of the main depth; the target is the game's sum of transparent things | `DrawBeforeGlass` | the water before glass |
| b0–b2, vertex buffers 0–2 (vertex stage) | what the game's own glass shaders need, for its depth | `GlassMap.Draw`, before `Begin` sets its own, and in `DrawBeforeGlass` | the maps of glass |
| s0–s5 | the game's standard samplers | `BindLighting` | all |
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
`Quality` to Custom. A file saved with a preset takes the preset's values as they are now (`Config.Loaded`).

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
| `DryRooms`, `DryWater` (M8), or their shaders do not compile | Only dry rooms are off for the session: the sea shows inside |
| `FloodSurfaces` (M8), or its shaders do not compile | Water in a flooding room has no surface for the session |
| `BurstSurface` (M8), or its shaders do not compile | Water that bursts into a room is not simulated any more for the session: its level rises |
| `SeaAir`, or its shader does not compile | The sea mirrors the game's sky maps for the session |
| `SeaMirrorMap`, or its shader does not compile | The sea mirrors only the sky for the session |
| `SeaWaves`, or its kernels do not compile | Only the FFT waves are off for the session: the eight simple waves and the ripples are back |
| `SeaShade`, or its shaders do not compile | A ship's shadow on the sea has a hard edge for the session |
| `SeabedShade`, or its shaders do not compile | Shadows on the seabed keep the game's hard edge for the session |
| `HullFluid` (M8), or its kernels do not compile | Only the hull water is off for the session; the sea stays. The simulated one and that of the ships with light water (`Fleet`) fail apart; when following the others fails, only one ship makes waves |

## Files written at run time

All under `%APPDATA%\SpaceEngineers\`:

- `Storage\WaterModShader\WaterModShader.cfg`: the settings.
- `Storage\WaterModShader\Shaders\*.flat.hlsl`: the flattened shaders the game compiled. Read these when a compile
  error's line number does not match the source.
- `Storage\WaterModShader\ShaderSources\`: the embedded shaders, extracted when Pulsar gave no asset folder.
- `SpaceEngineers_*.log`: the game log, with the plugin's `[WaterModShader]` lines.
