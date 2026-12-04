# Water Mod Shader: plan

Status: planning, 2026-12-03. Nothing built yet.
Targets: Space Engineers 1.210.014, the Water Mod (Steam Workshop 2200451495; the copy studied here is V3.22), a Pulsar client plugin.

## 1. Goal

Replace how the Water Mod's sea is **drawn** (not how it behaves) with a real water surface rendered inside Space Engineers' own HDR pipeline, so that it:

- is lit by the same sun, shadows, sky reflections, fog and atmosphere as terrain and ships;
- has per-pixel waves whose large swell matches the surface the mod's physics floats ships on;
- is see-through near the shore (seabed visible, colour going from turquoise to deep blue with depth), reflective at grazing angles, with foam at shores and wave crests;
- looks right from a boat deck, from 10 km up, from orbit, and from underwater;
- has a bounded GPU cost with quality presets, and never leaves a player without water if something breaks.

Not in scope: buoyancy or physics, anything server-side, network sync (this is client-only visuals), and the mod's splashes, bubbles, fish and sounds, which stay as they are.

## 2. Why it looks bad today

From the mod's `Data/Scripts/Water/Water/Components/WaterRenderComponent.cs`:

1. **The sea is made of billboards.** Each leaf of a cube-sphere quadtree adds a "top" quad, a "bottom" quad (moved down by `WaterVisibility`) and a foam quad through `MyTransparentGeometry.AddBillboards`. The game draws them as transparent particles.
2. **Lighting is worked out on the CPU, once per quad.** A sun dot product, a Blinn-Phong highlight and a Fresnel term are computed from the quad's flat normal and baked into the billboard's colour and intensity (lines 369-376). The result is faceted shading, no per-pixel waves, and highlights that jump from quad to quad.
3. **No shadows and no real reflections.** Particles don't sample the sun shadow map, and the only "reflection" is a scalar on the particle.
4. **It writes no depth and is drawn after the atmosphere.** In `MyTransparentRendering.Render` the atmosphere pass runs first and reads the depth buffer. The sea isn't in it, so the haze is computed for the seabed or sky behind and the sea is then painted on top. That is the "pasted over the haze" look.
5. **Two translucent layers plus weighted order-independent blending** give a washed-out, doubled look with no sense of depth.

## 3. Prior art (studied)

| Plugin | What it does | What we take |
|---|---|---|
| **Water Shading** (blazeblue32/WaterShading, on PluginHub) | Keeps the mod's billboards; patches the game's billboard pixel shader to add sun shadows and atmospheric haze to sea particles. | Confirms the problem; its rules for recognising sea materials. Working inside the billboard shader can't add per-pixel waves, refraction, depth or real reflections, so this plan goes further. |
| **Aurora Borealis** (viktor-ferenczi/se-aurora) | Ships `.hlsl` as Pulsar assets, flattens includes, compiles with the game's `MyPixelShaders.Create`, draws from a Harmony hook on `MyAtmosphereRenderer.RenderGBuffer`, switches itself off on the first error. | The whole ship / compile / hook / fail-safe pattern. |
| **Anomaly Shader Framework** (PhoenixTheSage/Anomaly) | Framework for shader packs: owned passes, extra G-buffer targets, a velocity buffer for DLSS. | Its documentation of the frame order. Possible later integration for motion vectors; not a dependency. |

## 4. The approach in one picture

```
MyRender11.DrawGameScene
 ├─ RenderScheduler (parallel, recorded on deferred contexts)
 │   ├─ G-buffer: terrain, grids, characters (opaque)
 │   ├─ Lighting → LBuffer (HDR): sun + cascaded shadows, sky light (IBL), fog
 │   └─ MyTransparentRendering.Render
 │        ├─ ★ WATER PASS (new): draws the sea mesh into LBuffer + depth
 │        ├─ Atmosphere: reads depth → now hazes the sea like terrain
 │        ├─ Clouds
 │        ├─ Billboards / particles (mod splashes, thruster flames…), depth-tested against the sea
 │        └─ GPU particles, glass, transparency resolve
 └─ Eye adaptation → bloom → tone mapping → FXAA   (the sea is in HDR, so all of this just works)
```

The sea becomes a real surface in the depth buffer, drawn right after the scene is lit and before the atmosphere. Everything after that (haze, clouds, particles, bloom, exposure, tone mapping) treats it like terrain with no extra work.

## 5. Architecture

### 5.1 Reading water from the mod (game thread)

- **API first.** The mod broadcasts a dictionary of delegates once, in `BeforeStart`, on mod message id 50271 (`SessionComponents/WaterAPIComponent.cs`). The plugin registers its handler when a session starts loading, before that broadcast, then calls `HasWater`, `GetPhysicalData` (centre, radius, min/max), `GetWaveData` (height, speed, scale), `GetTideData` and `GetTideDirection`, and `GetRenderData` (fog colour, transparent, lit).
- **Reflection only for what the API lacks:** `WaterComponent.WaveTimer` (the wave phase), `Settings.Volumetric`, `Settings.Texture`, `Settings.EnableFoam`, and the static `WaterUtils.GetWaveModifier` (the weather multiplier). These are looked up by type and member name in the mod's compiled script assembly, once per session. A missing piece switches off only the feature that needs it.
- **Snapshot hand-off.** Each frame (`IPlugin.Update`) the plugin builds an immutable `WaterSnapshot` per water planet and publishes it with a volatile swap (Aurora's pattern). The render thread never touches mod objects.
- **Smooth time.** `WaveTimer` advances by `WaveSpeed` per 60 Hz simulation tick. The snapshot stores the timer and when it was read; the render thread extrapolates with the simulation speed, so waves move smoothly at any frame rate and stop when the game is paused.

### 5.2 Hiding the mod's sea, but not its effects

- **Primary:** a Harmony prefix on the mod's `WaterRenderComponent.Draw`, patched by name after the mod compiles each session, skips drawing for planets the plugin handles. This also saves the mod's per-frame CPU work.
- **Fallback:** a prefix on `MyTransparentGeometry.AddBillboards` that drops billboards whose material is that planet's sea texture or the foam material. It must be thread-safe, because the mod calls it from a parallel loop.
- Splashes, bubbles, wakes, god rays and fish stay as the mod draws them.
- A planet is taken over only once everything needed for it is ready. In v1, planets with `Volumetric` water or a non-water texture (lava, cheese) stay with the mod's renderer.

### 5.3 Geometry: a GPU ocean on a cube-sphere (CDLOD)

- Same cube-sphere quadtree idea as the mod, but each leaf is one instance of a shared 32×32 grid patch, all drawn in one instanced call. Vertices come from `SV_VertexID` plus a per-instance structured buffer, so there is no vertex buffer or input layout to manage.
- The CPU picks nodes each frame (distance-based level of detail, frustum and horizon culling): a few hundred nodes, well under 0.1 ms.
- Vertices morph between detail levels, so there are no cracks or popping.
- **Precision.** The game renders camera-relative (camera at the origin). Node origins are computed in double precision on the CPU relative to the camera; the GPU only adds small offsets. Worst-case vertex error is a few millimetres.
- The mesh is displaced only by the large swell and the tide (5.4). Small waves are per-pixel normals.

### 5.4 Waves that match the physics

- The mod's surface height along a planet-local unit direction `n` (`WaterComponent.GetClosestSurfacePointFromNormalLocal`):
  `R + perlin((n·R + WaveTimer) · WaveScale) · WaveHeight · weather + dot(n, TideDirection) · TideHeight`,
  where `perlin` is FastNoiseLite 3D Perlin (quintic fade, integer lattice, prime hashing, frequency 0.01; `Utils/FastNoiseLite.cs`).
- Port it to HLSL exactly, including 32-bit integer hash overflow (HLSL `int` wraps like C# unchecked `int`).
- **Float precision trap.** The noise input grows forever with `WaveTimer`, and with planet size. In 32-bit float the lattice fraction gets coarse; after hours of play the error reaches metres. Fix: the CPU computes the integer lattice cell near the camera in double and passes it as `int3`; the shader works in small float offsets from that cell.
- The analytic gradient of the Perlin noise gives exact swell normals, with no finite differences.
- **Visual-only detail** on top: a small set of directional (Gerstner-style) waves for mid-size chop and two scrolling procedural normal maps for ripples. Both scale with `WaveHeight` and weather and fade with distance. Their amplitude is capped, so ships still sit visibly on the surface the physics uses. Upgrade path: an FFT ocean (Tessendorf) in a compute shader.

### 5.5 The render pass

- **Hook:** a Harmony prefix on `MyAtmosphereRenderer.RenderGBuffer(MyRenderContext rc)`. It runs once per frame for the main view, at the start of the transparent stage, on the same deferred context that executes right after lighting.
- **Per frame, only if a handled water planet is in view:**
  1. Copy LBuffer → scene-colour texture, and depth → scene-depth texture, borrowed from `MyManagers.RwTexturesPool`. The LBuffer format varies with the HDR setting (R11G11B10, RGBA16F or RGBA8).
  2. Bind LBuffer and `MyGBuffer.Main.DepthStencil` (writable); reversed-Z depth test with depth write.
  3. Bind the frame constants (b0), the plugin's constant buffer, the shadow cascades (t16, b4, s15), the close and far sky-light cubemaps (t11, t17), the BRDF lookup (t15), the skybox (t10), the scene copies and the procedural textures.
  4. Draw the surface: front faces from above; from below the surface, back faces with the underwater shading branch.
  5. Unbind everything the plugin bound and restore the state the atmosphere pass expects.
- A `MyGpuProfiler` block named "WaterSurface", so the cost shows in the game's GPU profiler.

### 5.6 Shading: reuse the game's own lighting

The water pixel shader includes the game's shader headers, so it lights the sea with the exact functions terrain uses:

| Effect | Game source (`Content/Shaders`) | Bound from C# |
|---|---|---|
| Sun diffuse and specular | `Lighting/LightingModel.hlsli` `MainDirectionalLight(SurfaceInterface)`, `frame_.Light.*` | `MyCommon.FrameConstants` |
| Sun shadows | `Shadows/Csm.hlsli` `CalculateShadow` | `ShadowCascades.CascadeShadowmapArray` (t16), `CascadeConstantBuffer` (b4), `MySamplerStateManager.Shadowmap` (s15) |
| Sky and environment reflection | `Lighting/EnvAmbient.hlsli` `AmbientSpecular`, `SampleIBL` | `EnvironmentProbe.CloseCubemapFinal` (t11), `FarCubemapFinal` (t17), `MyCommon.GetAmbientBrdfLut()` (t15) |
| Ambient light on foam and scattering | `AmbientDiffuse` | same |
| Fog, including the mod's underwater fog override | `Lighting/Fog.hlsli` `Fog(color, dist)` | frame constants |
| Atmospheric haze | `Transparent/Atmosphere/AtmosphereGBuffer.hlsl` | automatic, through depth |
| Exposure, bloom, tone mapping | `DrawGameScene` post-processing | automatic, LBuffer is HDR |

The binding recipe is the game's own directional-light pass (`MyLightsRendering`, around line 425 in the decompiled source).

Surface parameters: F0 = 0.02 (water is a dielectric); glossiness comes from wave-normal variance, so the sun glint widens in the distance instead of sparkling. Shadowed water keeps the light it scatters from the sky.

### 5.7 Transparency: refraction, depth colour, shore

- **Thickness** = distance from the water surface to the scene behind it, along the view ray.
- **Refraction:** sample the scene-colour copy offset by the surface normal, scaled by thickness. Reject samples that land on objects in front of the water, so ships at the waterline don't get halos.
- **Absorption and scattering:** per-channel Beer-Lambert absorption (red goes first) plus in-scattered colour lit by sun × shadow + ambient. Default colours come from the mod's per-planet `FogColor`, so worlds keep their configured look.
- **Shoreline:** a soft edge where thickness drops to zero, plus a shore foam band.
- **Caustics** on the seabed seen through the water: animated, projected along the sun, faded by depth and shadow.

### 5.8 Reflections

- Always: sky light (IBL) from the game's environment probes, so sunsets, sky colour and planets reflect.
- High and Ultra: screen-space reflections against the scene copies, for ships, cliffs and shores. Misses and screen edges fade back to IBL.

### 5.9 Foam and light through waves

- Crest foam where swell and chop steepness peak, smoothed over time so it lingers; shore foam from thickness. Foam is lit diffusely (sun × shadow + ambient), so it doesn't glow.
- A sub-surface glow on backlit wave crests, when the sun is behind a wave and the view passes through it.
- Foam and normal textures are generated procedurally at load, so there are no third-party texture licences to deal with. Swapping in CC0 textures stays possible.

### 5.10 Underwater

- The surface seen from below: a refraction window (Snell's window) with total internal reflection outside it.
- v1 keeps the mod's underwater fog override, which already drives the game's fog when the camera is under water.
- Later: an underwater volume pass after the atmosphere (absorption by distance, light shafts, caustics on terrain) to replace the plain fog.

### 5.11 Shaders: shipping and compiling

- `.hlsl` sources live in `ClientPlugin/Shaders`, declared as the Pulsar asset folder in the PluginHub XML (`<Asset Name="AssetFolder" Path="ClientPlugin/Shaders" />`). Pulsar passes that folder to `LoadAssets(string)`.
- Includes (the plugin's own files plus the game's headers from the install) are flattened into one file under `<user data>/Storage/WaterModShader/`, then compiled with the game's `MyPixelShaders.Create` and `MyVertexShaders.Create`. That gives the game's caching and device-reset handling, and works under the Linux compatibility layer, whose include handler is broken.
- Quality levels are shader permutations selected with defines.

### 5.12 Settings

- The Pulsar config dialog (the template's settings generator): Enabled, Quality (Low, Medium, High, Ultra), Refraction, Screen-space reflections, Caustics, Detail wave strength, Foam amount, Colours (use the mod's or override), and debug views (wireframe, normals, thickness, foam mask, physics parity markers).
- Saved under `<user data>/Storage/WaterModShader/`.

### 5.13 Fail-safe rules

- Every render-thread entry point is wrapped. The first exception switches the renderer off for the session, gives the sea back to the mod's billboards, writes the log, and shows a HUD notice. The player always has water.
- Startup checks (types, members, shader compile) run before any planet is taken over.
- Unsupported setups (MSAA in v1, volumetric water, non-water textures) fall back to the mod per planet.

## 6. Milestones

Each milestone ends with something visible in game.

| # | Deliverable | Done when |
|---|---|---|
| **M0** ✅ done 2026-12-03 | Scaffold from CometWorks/client-plugin-template; loads in Pulsar dev mode; logging, settings; water data bridge and snapshot; debug drawing of each water sphere and of the mod's physics surface points. | The log lists each water planet with radius, wave and tide values that match the mod's commands; the debug spheres line up with the mod's sea. |
| **M1** | Water pass hook; CDLOD mesh with flat colour and depth write; the mod's sea hidden on handled planets; on/off setting. | A flat sea in game; atmospheric haze applies to it; splashes and particles sort correctly; switching off brings the mod's sea back; no exceptions over 30 minutes. |
| **M2** | HLSL port of the mod's wave function with the lattice split; analytic normals; smooth timer. | Parity probe: the GPU surface and the mod's `GetClosestSurfacePoint` agree within 1 cm at 64 points around the camera, including with a very large `WaveTimer`. Floating grids sit on the drawn surface. |
| **M3** | Lighting: the game's sun, cascaded shadows, IBL, Fresnel, fog; detail waves; crest foam. | Cliff and ship shadows fall on the sea; sunsets reflect; the glint widens with distance; no faceting. |
| **M4** | Transparency: scene copies, refraction, absorption and scattering, shore fade and foam, caustics. | Shallow water shows the seabed and shades from turquoise to deep blue; the shore edge is soft; no halo around ships at the waterline. |
| **M5** | Screen-space reflections, sub-surface glow, quality presets. | Ships and cliffs reflect; each preset stays within the budget in section 8. |
| **M6** | Underwater: surface from below, Snell's window, underwater volume pass. | Looking up from under water looks right; crossing the surface doesn't pop. |
| **M7** | Hardening and release: MSAA path, Linux check, compatibility checks, README with before and after shots, PluginHub manifest and submission. | Passes the test matrix in section 7; PR opened on PluginHub. |

## 7. Verification

- **Dev loop:** `dotnet build`, then the game through Pulsar started with `-sources`, the repo added as a local source, and a test world (Earth-like planet plus the Water Mod).
- **Fixed camera set** (saved spectator positions) for before and after screenshots: shoreline at noon, open sea at sunset, a cliff's shadow, a boat at the waterline, 10 km altitude, orbit, underwater looking up, night with ship lights.
- **Parity probe** (M2) and a debug view for every intermediate buffer.
- **GPU tools:** RenderDoc captures for debugging; the game's GPU profiler for timings.
- **Settings matrix:** shader quality Low, Medium, High; HDR, HDR HQ, LDR; shadows off, low, high; FXAA on and off; MSAA (fallback check); dynamic resolution scaling; 1080p, 1440p, 4K.
- **Lifecycle:** load and unload worlds repeatedly; device reset (alt-tab, resolution change); a world without the mod; several water planets; water added or removed with mod commands while playing.

## 8. Performance budget (targets, to be measured)

| Preset | GPU at 1440p (RTX 3060 class) | Contents |
|---|---|---|
| Low | ≤ 0.5 ms | Swell, lighting, shadows, IBL; no scene copies, no SSR |
| High | ≤ 1.2 ms | Plus refraction, absorption, shore foam, caustics |
| Ultra | ≤ 2.0 ms | Plus screen-space reflections, more detail |

CPU: at most 0.2 ms per frame, and the mod's own billboard building is skipped, which saves CPU. The pass is skipped entirely when no handled water is in view.

## 9. Compatibility

| Other plugin | Expected | Action |
|---|---|---|
| Water Shading | Nothing left for it to shade on planets this plugin handles | Detect it, log it, suggest turning it off |
| Render Performance | Unaffected: sea billboards are stopped before they reach any particle renderer | Test |
| Anomaly, SE-DLSS | Works; the sea has no motion vectors, so waves may ghost with DLSS | Later: write sea motion into Anomaly's velocity buffer when it is present |
| Aurora Borealis | Draws after the atmosphere; independent | Test |
| HDR Render | Post-processing on LBuffer; independent | Test |
| LinuxCompat | Needs flattened shaders | Covered by 5.11 |

## 10. Risks and mitigations

| Risk | Mitigation |
|---|---|
| A game update changes renderer internals the plugin uses | Keep all internal-API use in one small interop file; Pulsar compiles on the player's machine, so breakage shows as a compile error; fail closed to the mod's rendering |
| A mod update renames types or fields | API first; reflection only for the timer and optional pieces; a missing piece keeps the mod's sea for that planet. The studied copy (V3.22) may differ from the current Workshop release, so check names against it in M0 |
| An exception on the render thread crashes the game | Wrap every entry point, switch off on the first error (5.13) |
| Leftover state on the deferred context breaks later passes | Unbind every SRV/RTV the plugin binds; restore constant buffer slots and samplers the transparent stage set |
| Wave precision drift | Lattice split (5.4), checked by the parity probe |
| Distant shoreline z-fighting | Small depth bias, soft shore fade by thickness |
| Shader compile stall on first load | One-time compile through the game's cache; log the time |
| Cost on low-end GPUs | Presets, and skipping the pass when no water is in view |

## 11. Known limitations accepted for v1

- The sea surface shows inside boat hulls below the waterline (the mod has the same issue). Stretch goal: a "dry volume" mask for grids.
- Particles under the sea are hidden when seen from above, because the sea now has depth. Physically right; tunable later.
- Ship and station lights don't light the sea until a later milestone (the game's tiled point lights at t13/t14).
- The sea doesn't appear in the environment-probe reflections on ship hulls.
- Beyond the shadow cascades' range the sea is unshadowed, the same as terrain.

## 12. Open decisions

Each has a recommended default; the plan above assumes the defaults.

1. **Replace or augment the mod's sea.** Recommended: replace. Augmenting billboards is what Water Shading already does, and it can't reach per-pixel waves, depth, refraction or reflections.
2. **Visual-only small waves on top of the physics swell.** Recommended: yes, with capped amplitude.
3. **Look.** Recommended: realistic PBR, with colour overrides and the mod's colours as the default.
4. **Depend on Anomaly or stand alone.** Recommended: stand alone; detect Anomaly later for motion vectors.
5. **Name and GitHub repository.** PluginHub builds from a public GitHub repo. This folder is not a git repository yet.

## 13. Proposed repository layout

```
WaterMod-Shader/
  PLAN.md
  README.md
  WaterModShader.xml            PluginHub manifest (AssetFolder → ClientPlugin/Shaders)
  WaterModShader.sln, Directory.Build.props, Version.Build.props   (from the template)
  ClientPlugin/
    Plugin.cs                   entry point, LoadAssets, Update (game thread)
    Settings/                   config and Pulsar settings dialog
    Bridge/WaterModBridge.cs    API handshake and reflection reads
    Bridge/WaterSnapshot.cs     immutable per-frame data for the render thread
    Bridge/ModSurfaceSuppression.cs
    Render/RenderInterop.cs     every use of game renderer internals, in one place
    Render/WaterRenderer.cs     hook entry, resources, per-frame draw
    Render/OceanQuadtree.cs     CDLOD node selection
    Render/ShaderSet.cs         include flattening, compiling, permutations
    Render/ProceduralTextures.cs
    Patches/
    Shaders/                    (Pulsar asset folder)
      WaterVS.hlsl, WaterPS.hlsl, Underwater.hlsl
      WaveNoise.hlsli           FastNoiseLite Perlin port with lattice split
      WaterCommon.hlsli, WaterLighting.hlsli
  docs/                         screenshots
```

## 14. References

- Mod rendering: `Components/WaterRenderComponent.cs`, `SessionComponents/WaterRenderSessionComponent.cs` (underwater fog override)
- Mod waves: `Components/WaterComponent.cs` (`GetClosestSurfacePointFromNormalLocal`, `Simulate`), `Utils/FastNoiseLite.cs`, `Utils/WaterUtils.cs` (`GetWaveModifier`)
- Mod API: `API/WaterModAPI.cs`, `SessionComponents/WaterAPIComponent.cs`
- Frame order: `MyRender11.DrawGameScene`, `MyRenderScheduler.Done`, `MyTransparentRendering.Render`, `MyAtmosphereRenderer.RenderGBuffer`
- Lighting resources: `MyLightsRendering` (directional light pass), `MyBillboardRenderer.BindResourcesCommon`, `MyGBuffer` (LBuffer formats, depth, MSAA)
- Game shaders: `<game>/Content/Shaders/` (`Frame.hlsli`, `Common.hlsli`, `Lighting/*.hlsli`, `Shadows/Csm.hlsli`, `Transparent/Atmosphere/*`)
- Example plugins: se-aurora (`Aurora/AuroraRenderer.cs`, `Patches/AtmosphereRendererPatch.cs`, `Aurora.xml`), WaterShading (`Shared/WaterMarking.cs`), Anomaly (`wiki/Frame-graph.md`)

## 15. Progress log

### M0 — done 2026-12-03 (verified in game)

- Scaffolded from CometWorks/client-plugin-template (`setup.py`, name WaterModShader); example patches removed. `Directory.Build.props.user` holds the local Bin64 path (not committed).
- `ClientPlugin/Log.cs`: `[WaterModShader]` log prefix. `Config.cs`: `Enabled`, `DebugDraw`, saved to `Storage/WaterModShader/WaterModShader.cfg`.
- `Bridge/WaterModBridge.cs`: registers on 50271 from `MySession.OnLoading` (raised in `LoadDataComponents`, before any `BeforeStart`), unregisters on `MySession.OnUnloading`. The mod's script assembly is found from the `HasWater` delegate's declaring type, so stale assemblies from earlier sessions are never used. Reflection: `WaterComponent.WaveTimer`, `Settings.Volumetric/Texture/EnableFoam`, `WaterUtils.GetWaveModifier`; each missing member is logged once. `WaterComponent` is read with `planet.Components.TryGet(Type, ...)`.
- `Bridge/WaterSnapshot.cs`: immutable `WaterSnapshot` per planet inside a `WaterFrame`, rebuilt each tick and published by volatile swap (`WaterModBridge.Current`).
- `DebugView/WaterDebugDraw.cs` (namespace `ClientPlugin.DebugView`): line/point billboards with the `Square` material. Cyan grid on the sphere at the radius, red markers at the mod's `GetClosestSurfacePoint`, yellow links between them.
- In-game result (live Workshop mod): the API was received with 35 entries; all reflection lookups were found (assembly `2200451495.sbm_Water`); one planet was logged with radius 59289 m, wave 1/0.04/3, tide 2/0.05, texture `JWaterOld`, not volumetric. The grid and markers line up with the mod's sea.

### M1 — built 2026-12-03, verified in game (except the 30-minute soak)

- Project: Krafs.Publicizer on `VRage.Render11` (`Tools/GameAssembliesToPublicize.cs`, `IgnoresAccessChecksToAttribute` for Pulsar builds); SharpDX, SharpDX.Direct3D11 and SharpDX.DXGI references; the shaders are also embedded in the assembly as a fallback for builds where Pulsar does not call `LoadAssets`.
- `Shaders/WaterCommon.hlsli`, `WaterVS.hlsl`, `WaterPS.hlsl`: entry points `__vertex_shader` (vs_5_0) and `__pixel_shader` (ps_5_0), the names the game's `MyShaderCompiler.ProfileEntryPoint` uses. Globals at b8 and per-patch data at b9 (a constant-buffer array of 512 patches × 5 float4, simpler than a structured buffer with the game's buffer API), bound straight on the device context because the stage caches only cover b0–b7. Vertices from `SV_VertexID`, no vertex buffer or input layout.
- `Render/ShaderSet.cs`: finds the sources (asset folder or the embedded copies extracted to `Storage/WaterModShader/ShaderSources`), flattens includes into `Storage/WaterModShader/Shaders/*.flat.hlsl`, compiles with `MyVertexShaders.Create` / `MyPixelShaders.Create` once, lazily on the render thread.
- `Render/OceanQuadtree.cs`: CDLOD on a cube-sphere. 16×16-cell patch; a node splits while its nearest point is closer than 4 × its edge (finest edge 8 m, so 0.5 m spacing); horizon culling against radius − |tide|; frustum culling against the four side planes of `ViewProjectionAt0` (the projection is reversed-Z with an infinite far plane, so near/far are skipped). Morph to the parent grid between 0.7 and 0.97 of the parent's split range. Each patch carries its centre point relative to the camera, computed in double; the vertex shader adds `(dir − nodeDir) · R` plus tide offsets. Surface = radius + `dot(n, TideDirection) · TideHeight`, with the mod's planet-local tide direction used as world axes (planets are not rotated).
- `Render/WaterRenderer.cs` + `Patches/AtmosphereRendererPatch.cs`: Harmony prefix on `MyAtmosphereRenderer.RenderGBuffer`. Resets the G-buffer SRV slots (depth is bound writable), binds `LBuffer` with `MyGBuffer.Main.DepthStencil.Dsv`, `MyDepthStencilStateManager.DepthTestWrite` (Greater, reversed-Z), no culling (so the surface also shows from below), opaque. Flat colour = the mod's fog colour × (sun colour × diffuse factor / π × N·L + 0.04 ambient). `rc.BeginProfilingBlock("WaterSurface")`. Afterwards clears b8/b9, resets depth, rasterizer and blend state and the render targets; b0, b4 and the samplers are never touched. Skipped when no handled planet has a visible patch, and when MSAA is on.
- `Render/WaterTakeover.cs` (game thread): a planet is handled only when `Enabled`, the renderer has not failed, the shaders compiled, MSAA is off, the mod's sea can be hidden, `Volumetric == false`, and the texture is one of the mod's water materials (`JWater`, `JWater2`, `JWaterDark`, `JWaterFull`, `JWaterFullLight`, `JWaterLight`, `JWaterOld`, `JOcean`). Logs each change of state as `Sea renderer: ...`. Shows the renderer's failure notice on the HUD.
- `Bridge/ModSurfaceSuppression.cs`: per session, once the mod's assembly is known, a prefix on `Jakaria...WaterRenderComponent.Draw()` skips handled planets (by `Entity.EntityId`); unpatched on session unload. Only if that patch fails: a prefix on `MyTransparentGeometry.AddBillboards(IEnumerable<MyBillboard>, bool)` that replaces the argument with a copy without the handled sea textures and `JFoam`/`JFoamLight`.
- Fail-safe: the render entry point catches everything; the first exception (or a failed shader compile) switches the renderer off for the session, the handled set empties so the mod's sea returns, the error is logged and a HUD notice shown. `Enabled` off empties the handled set at the next tick. The bridge now keeps running while disabled.
- Not done in M1: MSAA (falls back to the mod), waves (M2), game lighting (M3). Watch item: the reset of the G-buffer SRV slots before the atmosphere pass rebinds them (no visible problem so far).
- In-game result (2026-12-03, live Workshop mod, planet radius 59289 m, `JWaterOld`): shaders compiled in 429 ms; `Sea renderer: drawing; handled 1 of 1`. Flat sea where the mod's sea was; terrain cuts it cleanly at the shore; the distant sea is hazed by the atmosphere from altitude; splashes and particles draw correctly over it; `Enabled` off brings the mod's sea back. No `[WaterModShader]` errors in about 10 minutes of rendering. The 30-minute soak is still to do. As expected, the surface does not follow the mod's wave animation (M2).

### M2 — built 2026-12-03, parity verified in game

- `Shaders/WaveNoise.hlsli`: port of the mod's `FastNoiseLite.GetNoise(Vector3D)` (3D Perlin, quintic fade, prime hashing with 32-bit wrap, `hash ^= hash >> 15`, `GRADIENTS_3D` as 64 `float3`, output × 0.964921…). `WaveNoiseGrad(int3 cell, float3 offset)` re-splits the offset with `floor`, so any small offset works; returns the analytic gradient (trilinear blend of corner gradients plus the quintic-derivative terms) and the value in the mod's lerp order.
- Lattice split (PLAN 5.4): per patch, in double, `p = (nodeDir · R + WaveTimer) · WaveScale · 0.01` → `floor` (int3) and fraction (`Render/WaveNoiseMirror.Split`). b9 instance stride is now 7 float4 (`[5]` cell as int bits read with `asint`, `[6]` fraction); patch `[3]` is now the sphere point `centre + nodeDir · R` and the vertex adds `dir · height`. The vertex's noise point is `fraction + (dir − nodeDir) · R · WaveScale · 0.01`, the same float offset that places the vertex, so placement and height stay consistent.
- Height in the vertex shader = noise × WaveHeight × weather `HeightMultiplier` (at the camera) + tide. Globals gain `WaveParams` (amplitude, noise units per unit direction, per metre, waves on). Horizon and frustum culling widened by the swell amplitude. Waves are off (flat + tide) when `WaveTimer` is unknown.
- Radius: the API's `GetPhysicalData` casts the radius to float (≈4 mm steps at 60 km), so the bridge now reads `WaterComponent.Radius` (double) by reflection, falling back to the API value.
- Smooth timer: the mod adds `WaveSpeed` per simulation tick (`WaterComponent.Simulate`, from `WaterModComponent.UpdateAfterSimulation`). The snapshot stores ticks per second = 60 × `MyPhysics.SimulationRatio` (0 when `MySandboxGame.IsPaused`); the render thread extrapolates `WaveTimer + WaveSpeed × ticks`, clamped to 3 ticks, then does the split with that value.
- Normals: per pixel, `WaveNoiseGrad` at the interpolated noise offset (cell passed `nointerpolation`), height gradient = d noise/d p × WaveScale · 0.01 × amplitude, tangential part removed from the radial up. Flat N·L shading from M1 uses it.
- Parity: `Render/WaveNoiseMirror.cs` (float C# mirror of the HLSL) and `DebugView/WaveParityProbe.cs`, enabled by the `ParityProbe` debug setting: every 5 s logs, for 8×8 points around the camera, the max height error against the mod's own `FastNoiseLite.GetNoise` by reflection (12 m and 300 m spacing, and with WaveTimer + 1e6), the gradient's slope error against central differences, and the error against the live API `GetClosestSurfacePoint`.
- Offline check (console harness against a copy of the mod's `FastNoiseLite.cs`, radii 6–120 km, WaveScale 0.5–10, timer 0 to 3.3e7): max noise error ≈ 2e-6 (µm of height per metre of WaveHeight) at the point where the GPU places the vertex, independent of the timer. Against the exact double direction the error is up to 1.2e-3 noise units at R = 120 km, scale 10: that part is the float rounding of the vertex direction, a sideways shift of a few mm shared by the mesh position.
- In-game result (2026-12-03, live Workshop mod, R 59289.117 m, wave 1/0.04/3, timer ≈ 99 000): shaders compiled in 1242 ms, no `[WaterModShader]` errors, including while toggling `Enabled`. Parity probe, camera 11–45 m above the sea: noise max 0.001 mm (12 m spacing), 0.003 mm (300 m spacing), 0.001 mm at timer + 1e6; gradient slope error ≈ 4e-7; against the live API `GetClosestSurfacePoint` max 0.11 mm. The timer advanced 12 units per 5 s (0.04 × 60/s), as expected. The DebugDraw markers (the mod's surface points) sit on the drawn surface. Not yet confirmed by observation: smooth motion at low frame rates, freezing on pause, a floating small grid on the drawn surface.
- Seam fix after the first in-game look: faint dotted lines showed along patch edges. Cause: each patch was anchored at its exact (double) centre direction but the shader offsets from the float-rounded one, so neighbours put shared edge vertices a few mm apart (≈3e-8 × R), visible once the swell was added. Patches are now anchored (and the lattice split is done) at the rounded direction. The CDLOD morph window was also moved to 0.5–0.8 of the parent range (was 0.7–0.97) for more margin against fine/coarse cracks. In game, the lines are gone.

### M3 — built 2026-12-03, partly verified in game

- `Shaders/WaterPS.hlsl` includes the game's `Frame.hlsli`, `Lighting/LightingModel.hlsli`, `Lighting/EnvAmbient.hlsli` and `Shadows/Csm.hlsli` (flattened by `ShaderSet` from `MyShaderCompiler.ShadersPath`; `<...>` and nested quoted includes resolve there). Lighting follows `Lighting/LightDir.hlsl`: `AmbientDiffuse` and `AmbientSpecular` (close/far probes, BRDF LUT, `GetAmbientFarFactor`), `MainDirectionalLight` with a water `SurfaceInterface` (F0 0.02, metalness 0, albedo = mod fog colour × 0.3), shadow with `shadowFadeout`, then `Fog()`. Depth = linear view depth (`-world_to_view(P).z`).
- Shadows: the main-view gather of `Shadows/Shadows.hlsl` done per pixel (`ZBias`, `CalculateCascadeIndexFromSplit`, `GetHigherCascadeShadow`, `SampleShadow`). Four pixel-shader permutations with the game's defines: no shadows (when `EnableShadows`/`DebugOverrides.Shadows` is off or quality DISABLED) and LOW/NORMAL/HIGH from `ShadowGPUQuality`. **The result must be `saturate`d**: with `ENABLE_CASCADE_BLEND` `SampleShadow` returns up to 2 (the game's unorm target clamps it); without it, bright bands showed at cascade borders.
- Bindings (`WaterRenderer.Begin`): b0 frame constants, s0–s5 standard samplers, t10 skybox, t11/t17 close/far probes, t15 BRDF LUT; with shadows b4 `CascadeConstantBuffer`, s15 shadow sampler, t16 cascade array. `End` unbinds t10/11/15/16/17 and restores b4 = `CascadeConstantBufferOld` on all stages.
- Detail waves (normals only): 8 sine waves (2.3–33 m) along fixed world-axis directions, each faded by how tangential it is to the surface; 2 scrolling 3D gradient-noise ripple layers (0.8 and 0.3 /m) reusing `WaveNoiseGrad`. Phases and lattice cells are computed in double at the camera on the CPU, so the shader adds only camera-relative offsets. Strength scales with `DetailWaves` and sqrt(sea state), sea state = clamp(0.3 + 0.7 × WaveHeight × weather, 0.3, 2). Detail clock follows simulation speed and stops on pause. Each wave is filtered by pixel footprint; the lost slope variance goes into gloss.
- Gloss: total slope variance (base 2e-4 + unresolved detail + per-pixel normal change from `ddx/ddy`) → Blinn-Phong exponent n = 2/σ² − 2 → inverted through the game's `SpecularPhong` gloss mapping.
- Crest foam: normalized crest height (swell + chop) × steepness, broken up by the ripples, × `Foam` × sea state; lit diffusely (sun × shadow + ambient diffuse), albedo 0.75.
- Settings: `DetailWaves`, `Foam` sliders; `DebugView` (None, LightingOnly, ShadowTerm, Normals, Gloss, FoamMask).
- Offline check: all permutations compile with `d3dcompiler_47` (ps_5_0) using the same flattening.
- In game (2026-12-03): sea lit with the game's lighting, sky reflection and a soft glint column that widens with distance without sparkle; tree shadow falls on the water; after the `saturate` fix no cascade bands. Over a day/night cycle the user saw nothing odd, foam included (the `FoamMask` view is unlit by design). Not yet confirmed one by one: cliff/ship shadows on open water, sunset reflection, foam darkening in shadow, underwater fog, GPU cost of `WaterSurface` against the 0.5 ms Low budget; M1 30-minute soak and M2 smooth motion / pause / floating grid also still open.

### M4 — built 2026-12-04, partly verified in game

- Setting `Refraction` (on by default; off = the Low preset: no scene copies, the opaque M3 sea), `Caustics`, `Clarity` (0.2–4), `OverrideColor` + `SeaColor` (sRGB, converted to linear). Debug views `Thickness`, `Refraction` (red = rejected offset, green = offset size), `Caustics`; they show purple when the refraction shader is not in use.
- Scene copies (`WaterRenderer.Begin`, only when a handled sea has visible patches): `BorrowRtv(LBuffer size, MyGBuffer.LBufferFormat)` ← `CopyResource(LBuffer)` and `BorrowDepthStencil(..., HqDepth)` ← `CopyResource(MyGBuffer.Main.DepthStencil)` (MSAA never gets here, so it is the resolved depth); bound at t20 (colour) and t21 (`SrvDepth`), unbound and `Release()`d in `End`. The copies sit inside the `WaterSurface` profiler block.
- Shader permutations: 4 shadow variants × `WATER_REFRACTION` (`ShaderSet.Variant`). First in-game bug: `Begin` still picked the pixel shader by shadow variant only, so the refraction set was never used.
- `Shaders/WaterPS.hlsl` (refraction set, camera above the surface; from below the M3 opaque look is kept until M6):
  - Thickness along the view ray from the depth copy (`compute_depth`; hardware depth 0 = sky → 10 km).
  - Refraction: screen-space shift by the view-space surface slope × min(thickness, 6 m) × 0.6, ÷ view depth; rejected (unshifted sample used) when the shifted depth is in front of the water, so objects at the waterline get no halo. Normals and specular calm down in the first ~1.5 m of thickness.
  - Absorption per channel from the sea colour, σ = (0.04 + 0.26 × (1 − colour / max channel)) / Clarity per metre, over the refracted view path plus the vertical depth to the seabed; in-scattered colour = sea colour × 0.3 × (sun × shadow × N·L / π + ambient diffuse). Surface reflection (IBL + sun specular) on top, weighted by Schlick Fresnel.
  - Soft edge: fade to the scene copy over 0.6 m of view thickness and 2 cm of vertical depth, applied after `Fog` (the copy is already fogged).
  - Caustics: two drifting cellular-like noise layers at the seabed point moved along the sun to where its light entered the water; faded by depth (e^(−d/5 m)), distance (300 m) and sun height; zero where the CSM puts the seabed in shadow. Bug found in game: scaling the ripple layers' camera-anchored offset without its integer cell made the pattern jump whenever the drift or the camera crossed a cell; the caustics now have their own lattice split done in double on the CPU (`CausticCell/Frac`).
  - Shore foam: measured by the **vertical** water depth at the unshifted point behind (a property of the world point). Using the view-ray thickness painted whole submerged faces of blocks white. Bubbly cellular foam (3 and 7 /m, warped), broken into ~3 m patches, a gentle 7 s pulse out of step along the shore, a thin line at the waterline; amount and width scale with sea state; far away it fades to its average coverage. World-fixed lattices `ShoreCell/Frac`.
- Tried and dropped: an independent swash (run-up / back-wash) and wet sand. The swash made the visible waterline drift from the mod's (the mod has none; the edge now moves only with the mod's swell and tide). Wet sand was tried as a band above the waterline (ran ahead of the water) and as a second no-depth-test pass looking back 40 s through the mod's swell; the user chose to remove it.
- **Open: the user will iterate more on the shore foam look.**
- In game (2026-12-03/04, R 59289 m, `JWaterOld`, wave 1/0.04/3): seabed visible in the shallows, turquoise to deep sea colour, caustics in sunlit shallows, soft shore with foam; the block at the waterline shows no halo and (after the vertical-depth fix) no white skirt; tree shadow falls on the water. Refraction offset and caustic jumps fixed as above.
- Rough cost proxy (2026-12-04, ~1600×900 window, 60 FPS limit, beach view): on the CPU profiler's render thread, `Present` wait (the CPU waiting for the GPU) was 8.77 ms with the whole plugin off and 9.93 ms with it on (everything on: mesh, lighting, scene copies, refraction, foam, caustics), so the whole water pass adds on the order of 1 ms at that resolution. That is a single noisy CPU-side reading (a frame limiter can distort the Present wait), not a GPU measurement, and it does not split out the refraction share. `Refraction` off visibly gives the opaque M3 sea.
- Not yet verified in game: caustics vanishing in shadow, looking from below the surface, and the `WaterSurface` GPU cost measured directly with everything on against the 1.2 ms High budget (not measured yet). Still open from M1–M3: the 30-minute soak, smooth motion at low FPS, pause freeze, floating grid, sunset reflection, crest foam darkening in shadow, the mod's underwater fog.

### M5 — built 2026-12-04, cost measured in game; visuals not yet confirmed

- **GPU timing** (`Render/GpuTimer.cs`): the game's `MyRenderContext.BeginProfilingBlock` is `[Conditional]` and compiled out of release builds, so the old `WaterSurface` block recorded nothing. The pass is now bracketed by our own D3D11 queries (timestamp-disjoint + two timestamps) on the context it is recorded on (the transparent stage's deferred context on a worker thread; D3D11 allows Begin/End there) and read back without flushing on the immediate context from a postfix on `MyTransparentRendering.ConsumeWork` (render thread, after that context ran), ring of 8, a few frames late, no stall. Debug setting `GpuTiming` logs a 5 s average and max, the pixel-count scale to 1440p and the verdict against PLAN 8. Verified in game: values are stable, `disjoint 0`.
- **Cost sweep** (`CostSweep` debug setting, `Render/WaterQualitySettings.cs`): with the camera still, steps through Low, Medium, High, Ultra and High with one feature changed (no refraction, no SSR, no caustics, no ripples, no glow, mesh 3), 3 s per window, the first window after each change discarded. Uses an override, never the saved settings.
- **Screen-space reflections** (`Reflections`: Off, Low 12 steps / 250 m, High 24 steps / 400 m; needs `Refraction`, which makes the scene copies): camera-relative world-space ray, geometric step growth (1.18), linear depth compared with the depth copy, thickness test, 5-step binary refine; confidence = screen-edge fade × ray-length fade × fade for rays heading towards the camera × gloss fade, and × a Fresnel fade (the march is skipped when F < 0.035, looking steeply down). Misses and sky fall back to the IBL reflection: `lerp(IBL, ssr × F, confidence)`. Far pixels (100–300 m) use down to half the steps. Debug view `Reflections` (red = confidence, green tint = hit, blue = miss, purple = off).
- **Sub-surface glow** (`Glow` slider): sun × shadow through backlit crests, cos⁴ lobe around looking at the sun, × crest height and steepness, weaker for a high sun, tinted by the sea colour shifted towards green-cyan, removed under foam.
- **Quality presets** (`Quality`: Low, Medium, High, Ultra, Custom) drive Refraction, Reflections, Caustics, Ripples, Glow and `MeshDetail` (the quadtree's split factor, now a setting); changing one of those switches to Custom; the settings dialog rebuilds so the values show. Low: opaque sea, no SSR/caustics/ripples/glow, mesh 3. Medium: + refraction, ripples, glow, mesh 3.5. High: + SSR Low, caustics, mesh 4. Ultra: SSR High, mesh 5. The water's shadow filter is capped per preset: Low/Medium the game's LOW gather (8 taps), High NORMAL (12 taps), Ultra the game's setting.
- **Optimisations:** indexed patch mesh (17×17 vertices shared by the quads instead of 6 per quad); the wave-noise gradient computed with integer arithmetic instead of the dynamically indexed 64-entry table (bit-identical to the table, checked for all 64 entries; parity still ≤ 0.006 mm, live API ≤ 0.16 mm); deep water (min absorption × thickness > 7) skips the refracted sample, seabed and caustics; caustics only where the seabed still shows (light path loss < 99 %) and the seabed's shadow lookup only where a caustic shows; ripple noise skipped where its filter is ~0 (far pixels).
- **Measured cost** (GTX 1050 Ti, 1600×900, beach view ~11 m above the sea, CostSweep, ms of GPU):

| | Low | Medium | High | Ultra | High no refraction | High no SSR | High no caustics | High no ripples |
|---|---|---|---|---|---|---|---|---|
| First build | 0.74 | 2.42 | 4.26 | 4.76 | 1.90 | 3.63 | 3.62 | 3.75 |
| After optimisation | **0.54** | **1.56** | **2.42** | **3.32** | 0.98 | 2.04 | 2.03 | 2.28 |
| Budget at 1440p on an RTX 3060 (PLAN 8) | 0.5 | 0.8 | 1.2 | 2.0 | | | | |
| Estimate at 1440p on an RTX 3060 (× 2.56 pixels ÷ ~3 for the GPU) | 0.46 | 1.33 | 2.06 | 2.83 | | | | |

  Glow and mesh density were within noise (≤ 0.1 ms). Refraction on vs off at High: 2.42 vs 0.98 ms, so the refraction set (scene copies, refraction, absorption, shore foam, caustics, SSR) costs ~1.44 ms here: SSR ~0.37, caustics ~0.39, the rest ~0.7. The 1050 Ti → 3060 factor is a rough estimate (~3× in game benchmarks; 6× in raw compute, 3.2× in bandwidth), so the 3060 numbers are approximate.
- **Gaps against the budget, and why:** Low fits. Medium (~1.3 vs 0.8), High (~2.1 vs 1.2) and Ultra (~2.8 vs 2.0) are over by ~0.5–0.9 ms. Causes: (1) two full-screen copies every frame (LBuffer RGBA16F and depth D32S8 at 8 B/pixel, ~46 MB of traffic at 1600×900, est. ~0.3–0.4 ms on the 1050 Ti); a partial copy only helps without SSR, since reflections need the screen above the sea, and reading the main depth directly would need the water drawn without depth writes, which mis-sorts overlapping waves; (2) the full-resolution refraction-set pixel shader on every water pixel (IBL, sun, body light, shore foam band with two 27-cell Worley lookups, soft edge); (3) SSR and caustics ~0.4 ms each. Next steps if more is needed: copy only the sea's screen rectangle when SSR is off; SSR at half resolution in its own pass; a depth-only water pre-pass so the shading pass can read the main depth instead of a copy (needs a separate pre-pass target to keep sorting); a cheaper caustic pattern.
- **Bugs found in game and fixed (2026-12-04):**
  - *Ghost copies of characters and blocks standing in the water.* The refraction shift came from the depth behind each pixel (first the view-ray thickness, up to 6 m even in the shallows at a grazing view), and was also scaled by the shore calming. Pixels on a body just under the surface barely shifted, while seabed pixels next to it shifted far and landed on the body, so a second copy moved with the waves next to the real one. A depth-aware shift (guess, re-read the depth, reject shallower hits) removed that ghost but sliced fully submerged bodies into two copies, because rejected pixels fell back to the unshifted image. Final design: one uniform shift for the whole surface, from the smooth slope (swell + chop, no ripples, not calmed) and the surface's own view depth only (0.25 m of displacement per unit of slope; view depth floored at 1.5 m and the shift capped at 4 % of the screen, so water in front of the lens does not swim), so it is continuous across the screen and submerged objects move as one piece with the seabed; a sample is rejected only if it is in front of the water or above the surface. The sample is taken before shading, and the calming, soft edge (fading to the unshifted scene only in the last 10 cm of depth), absorption path, deep-water cut and caustics all use it, so none of them outlines an object at its unshifted place. Shore foam keeps the unshifted vertical depth (look unchanged). One depth read, as in M4. In game (2026-12-04): user confirmed it looks good.
  - *Caustics on the seabed darkened by the shadow at the viewed surface point* as well as by the seabed's own shadow. The sun ray that reaches the seabed is a different ray, so a second, offset character shadow without caustics appeared. Now only the seabed shadow is used.
  - *Above/below chosen per pixel* from the local surface tilt flipped distant pixels to the from-below look when a crest passed near a low camera. Now decided once per frame on the CPU from the wave height at the camera (`WaveNoiseMirror`), and each crossing is logged (`Camera below/above the water surface`).
  - *Caustics and lighting vanishing "like a wave" with the camera close to the water:* confirmed by that log as the camera really dipping under passing crests (a few cm, under a second). The Water Mod then switches to its underwater mode (fog, and `SunIntensityOverride` dims the sun everywhere), and our pass shows the M3 from-below look. Left for M6 (underwater); the mod's sun dimming is outside this plugin.
  - Scene copies are sampled through their own size (`CopyUv`), clamped to the rendered area; in this setup the copy and the render resolution are both 1600×900, so this was not the ghost's cause, but it guards against a larger LBuffer.
- Not yet verified in game: ships/cliffs reflecting on calm water and fading at screen edges and misses, backlit crests glowing at sunset, presets switching live (the sweep switches live, the dialog path is untested), no cracks from the indexed mesh. Still open from M1–M4: the 30-minute soak, smooth motion at low FPS, pause freeze, floating grid, cliff/ship shadows on open water, sunset reflection, crest foam darkening in shadow, the mod's underwater fog, caustics vanishing in shadow, looking from below the surface.

### M6 — built 2026-12-04, not yet verified in game

- **Above/below per pixel** (`DepthBelowSurfaceNearCamera` in `WaterCommon.hlsli`): each pixel's near-plane point (`compute_screen_ray × NearClipping`) is tested against the swell there. The CPU does the lattice split at the camera's direction in double (`CameraCell/Frac`) and passes the camera height above radius + tide; the shader adds the point's tangential offset × `WaveParams.z`. The same test picks the from-above or from-below shading in the surface pass and gates the volume pass, so a camera at the waterline shows a split screen and a passing crest wets only part of it. The CPU still decides per frame when the whole frame is on one side (camera more than max(0.5 m, 8 × near) from the surface; `UnderwaterParams.x` = 1 / −1), which skips the per-pixel noise, and logs `Camera above the water / under the water / at the waterline`. The M5 per-frame `GridParams.z` flag is gone.
- **Surface from below** (refraction set): water→air refraction (`refract`, n = 1.33) with exact unpolarised Fresnel, total internal reflection beyond the critical angle (48.6°). Inside Snell's window: the sky from the game's sky probes along the refracted ray (the scene copy is taken before the atmosphere, so its sky is not final), replaced by the scene copy where the refracted ray (projected 60 m out) lands on an above-water, non-sky pixel; plus the sun through the surface as a normalised lobe around the refracted ray, sharpness from the slope variance. Outside the window and for the Fresnel part: the M4 in-scattered sea colour lit by sun × shadow and sky light. No crest foam or glow from below. Any frame with the camera at or under the water uses the refraction set even on Low, so the copies exist.
- **Underwater volume pass** (`WATER_VOLUME` permutation of `WaterPS.hlsl` × the 4 shadow variants, full-screen triangle `UnderwaterVS.hlsl`): from a postfix on `MyAtmosphereRenderer.RenderGBuffer`, i.e. right after the atmosphere and before clouds and billboards. Why there: the atmosphere's haze over underwater paths is then attenuated with the rest of the scene, the sea surface is already in the depth buffer (so a ray ends at the seabed, an object, or the surface where it exits), and the mod's bubbles, god rays and splashes are billboards drawn later, so they are not dimmed twice. Per pixel whose near point is under water: transmittance exp(−σ·path) with the M4 σ (sea colour + `Clarity`), in-scattering = M4 scatter colour × (sun × sun height / π + sky light) × exp(−σ·mid-path depth) × (1 − T); for scene points (not the surface) also the light lost on its way down (exp(−σ·depth of the point)) and the M4 caustics with only the seabed's own shadow lookup. Written with dual-source blending (`LBuffer × Transmit + InScatter`, alpha kept; blend state from `MyManagers.BlendStates.CreateResource`). Reads the main depth (t22) and the pre-sea depth copy (t21, to tell surface from scene); the copies stay borrowed from the surface pass until this pass ran.
- **Meniscus:** where the waterline crosses the near plane, a ~2-pixel dark line (`fwidth` of the near-point depth), drawn by the volume pass on both sides.
- **The mod's underwater fog and sun dimming** (`Patches/UnderwaterFogPatch.cs`): the mod sets `MySectorWeatherComponent` overrides (fog density/colour/multiplier/atmo/skybox, `SunIntensityOverride`); the game copies them into `MySector` in `ApplyCurrentWeather` every tick, and the lighting pass applies that fog through `Fog()` and dims the sun everywhere. A postfix there writes back the values the game uses without overrides, only while `UnderwaterFogPatch.Neutralise` is set (game thread, `WaterTakeover`: a handled sea, the camera within its radius + tide + swell + 200 m, and `UseModUnderwaterFog` off). The mod's own properties are never changed, so the next tick after the flag drops (plugin off, planet given back, setting on, renderer failure) has the mod's look back. Setting `UseModUnderwaterFog`: keep the mod's fog and sun dimming and skip the volume pass (the from-below surface stays).
- **GPU timing:** the surface pass and the volume pass are timed separately inside one disjoint bracket; the `GpuTiming` log line adds `underwater volume pass avg/max`. Debug view `Underwater`: volume pass red = near point under water, green = light left after the view path, blue = ray ends at the surface, yellow = caustics, white = meniscus; surface from below red = Fresnel, green = scene-copy weight, blue = 1.
- Offline check: all 12 pixel permutations and both vertex shaders compile with `d3dcompiler_47` using the same flattening.
- **Not yet verified in game:** everything above, and the cost (above water, at the waterline, deep under water).
- **Added after the first in-game looks (2026-12-04):** the atmosphere and clouds are skipped when the whole frame is under water (air haze on underwater paths made a hard band at the horizon); grey out-scattering in the view-ray extinction; in-scattering integrated exactly along each ray with depth-varying daylight (removed the band between rays just above and below the horizontal); from below, ripples tilt the window 2.5× and roughness spreads its edge. Settings: `UnderwaterFog` (view distance), `OverrideUnderwaterColor` + `UnderwaterColor`, `DarkDepth` (depth where daylight from above is down to 1%; grey loss so the deep sea goes from blue to black). The user confirmed the window and the fade look better; deep water and the colour options are not confirmed yet.
- **TODO (open): lighting in deep water.** The volume pass dims every underwater scene point by the daylight lost on its way down, so the character's headlamp and ship lights on deep terrain are darkened too. Fix: dim the sun and sky light at depth in the game's own lighting (for example a plugin-side sun/ambient scale from the camera depth) and keep only the view-path attenuation for scene points, so local lights still light nearby terrain. Also check whether the game's auto exposure lifts the black deep sea back to navy.
- **TODO (open): particles and billboards under water are not dimmed.** Ground/dust particles (for example the debris kicked up when walking on the seabed, seen at 47 m) are drawn after the volume pass, so they keep their full surface brightness and colour. Fix options: run the volume pass after particles (it would then also dim the mod's bubbles and god rays, which are meant to stay), or tint/darken GPU and billboard particles under water with a patch on their shading (depth-based daylight loss + view-path absorption).
