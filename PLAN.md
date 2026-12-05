# Water Mod Shader: plan

Status: M0–M6 built (see section 15); M7, ship, station and character lights on and under the water, planned 2026-12-04 (section 16).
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

### 5.14 Local lights: ship, station and character lights (M7)

- The game's own point and spot lights light the sea: highlights on the surface, lit foam, light glowing in the water and spotlight beams as cones, from above and from below.
- The plugin builds its own list each frame from the main view's culled lights (the nearest 8–32 whose range reaches the sea), because the game's tiled point-light lists are culled against the opaque depth and miss lights over deep water. The list goes to the water shaders in a constant buffer (b10), with the game's spot shadow maps and reflector masks.
- Light in the water is single scattering along the straight view ray, one analytic integral per light, so it costs no ray marching.
- Under water, a copy of the light buffer taken just before the game's sun and sky pass separates local light from daylight, so the M6 daylight loss with depth no longer blacks out headlamps and ship lights.
- Full design and work plan: section 16.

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
| **M7** ✅ built 2026-12-04 | Local lights on and under the water (section 16): highlights, lit foam, light in the water and spotlight beams, lamps under water seen from above and below, local light kept apart from daylight under water. | The checks in section 16.8 pass; with `LocalLights` Off the sea looks exactly as in M6. |
| **M8** | Hardening and release: MSAA path, Linux check, compatibility checks, README with before and after shots, PluginHub manifest and submission. | Passes the test matrix in section 7; PR opened on PluginHub. |

Nascente (a second water mod with flowing rivers and lakes, github.com/fastpt2025/WaterModSpace) has its own track,
N0–N6, planned 2026-12-05 in [PLAN-NASCENTE.md](PLAN-NASCENTE.md).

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
- Ship, station and character lights light the sea since M7, with the limits in section 16.9 (at most 32 nearest lights, single scattering, straight light paths). The glow of lights in the water (`LocalLights` Full) costs about 1 ms on a GTX 1050 Ti at 1600×900 with 4 lights in view, over the 0.3 ms target; accepted by the user (2026-12-04). `LocalLights` Surface keeps the highlights and lit foam for about 0.15 ms.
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
- **Done in M7 step 5 (6dce8cd): lighting in deep water.** The volume pass dims every underwater scene point by the daylight lost on its way down, so the character's headlamp and ship lights on deep terrain are darkened too. Fix: dim the sun and sky light at depth in the game's own lighting (for example a plugin-side sun/ambient scale from the camera depth) and keep only the view-path attenuation for scene points, so local lights still light nearby terrain. Also check whether the game's auto exposure lifts the black deep sea back to navy.
- **TODO (open, not part of M7; candidate for M8): particles and billboards under water are not dimmed.** Ground/dust particles (for example the debris kicked up when walking on the seabed, seen at 47 m) are drawn after the volume pass, so they keep their full surface brightness and colour. Fix options: run the volume pass after particles (it would then also dim the mod's bubbles and god rays, which are meant to stay), or tint/darken GPU and billboard particles under water with a patch on their shading (depth-based daylight loss + view-path absorption).

### M7 — built 2026-12-04, steps checked in game; cost (a) accepted, (b) open, (c) not measured

- **Light list** (step 1, `Render/WaterLights.cs`): each frame on the transparent stage's job thread, the main view's culled point and spot lights whose sphere reaches the sea, the nearest `LocalLightCount` of them, uploaded to b10 with each light's screen rectangle, spot shadow slot (the game's 4 spotlight shadow maps) and reflector mask. No LINQ, no allocation. New settings group "Lights": `LocalLights` (Off / Surface / Full), `LocalLightCount` (4–32), `LocalLightShadows`, `LightScatter`; the first three are driven by the Quality preset (Low Surface/8/off, Medium Full/12/off, High Full/16/on, Ultra Full/32/on) and changing one by hand switches to Custom. Debug view `LocalLights` (only the light the local lights add).
- **On the surface** (step 2): highlights with the game's own `GetAttenuation` / `CalculateLight`, cone, mask and 7-tap spot shadow, stretched by the waves like the sun's glint, and local light on shore and crest foam. Since step 6 one loop (`LocalLightsSurfaceAndFoam`) gives both, so the cone, mask and shadow are taken once per light.
- **Light in the water seen from above** (step 3 and fixes): single scattering along the straight view ray, analytic falloff integral per light, cut into 4 pieces of equal falloff with the water loss integrated exactly per piece (bending the light path at the surface was tried and reverted). Spotlight beams show as cones ending at the seabed.
- **Under water** (step 4 and fixes): the same glow in the volume pass, with 8 jittered one-tap shadow lookups per ray (2 per piece) so shadow shafts have soft, grainy edges instead of slabs; lamps under the water mirror in the underside (water-to-air Fresnel); lamps above the water seen through Snell's window as a lobe around the refracted ray.
- **Local light kept apart from daylight** (step 5, `Render/LocalLightSplit.cs`): near or under the water, in Full mode, a copy of the LBuffer taken just before the game's directional pass holds only point and spot light; the volume pass dims daylight by the water above each point (M6), local light by the water between the lights and the point, and keeps emissive surfaces at full strength. Closes the M6 deep-water TODO. Any failure switches only the split off. Step 6 fix (`2c5a6d2`): the water path of local light is averaged over the listed lights weighted by how much each lights the point, and that weight now has the reflector mask and N·L. Without them the headlamp (intensity 25, a 68° cone) outweighed a nearby base's lamps in its whole cone, also where its mask is dark, so their light on the seabed was dimmed by the short headlamp path: a brighter, hard-edged disc the size of the cone around the headlamp's spot. The user confirmed in game that the disc is gone.
- **Light glare under water** (fix after step 5, `c556cae`, `GlareDimming`): the game's glare (`MyFlareRenderer`, drawn after the volume pass) is scaled per flare on the CPU by the water transmittance along the straight line from the camera to the light, with the volume pass's extinction, so it is dimmed and tinted (not blurred) by the water.
- **Light beams under water** (fix after step 5, `42b01bd`, `BeamTint`): the game's `ReflectorCone*` beam billboards (spotlight blocks, searchlights, the headlamp) take the glow's colour when their middle is under water and are dimmed by the water path. The sea optics maths moved to `Render/WaterOptics.cs`, shared by the shader constants, the glare and the beams. The user confirmed in game that the beams are now cyan instead of white.
- **What the user saw:** each of steps 1–5 was checked in game before the next one was started, and the two fixes after step 5 came from those checks.
- **Cost sweep** (step 6): new steps `High-NoLocalLights` (the M6 sea), `High-LightsSurface`, `High-NoLightShadows`, and `High-again` right before them, because the same settings drifted by ~1 ms over one 80 s sweep. With `GpuTiming` on, the volume pass also times a stand-in copy of the same size and format (the real copy runs on the lighting job, outside the timed bracket) and logs `local-light copy` and `volume + copy`.
- **Measured cost** (GTX 1050 Ti, 1600×900, ms of GPU for the surface pass):

| Scene | High-NoLocalLights | High-LightsSurface | High / High-again | High-NoLightShadows |
|---|---|---|---|---|
| (a) night, camera 2 m above the water at the base, 4 lights (2 spots with shadow maps, 1 mask), first sweep | 3.50 | 4.80 | 5.67 | 4.98 |
| (a) after merging the highlight and foam loops | **3.07** | **3.23** | **3.99 / 4.66** | 4.14 |

  Highlights and lit foam cost ~0.16 ms, within the 0.3 ms target. The glow in the water costs ~0.9–1.6 ms with these 4 lights, over the target; the plan's fallbacks (High count 12, no foam light beyond 100 m) do not touch the glow, and the user accepted the cost (2026-12-04). Run-to-run noise is ~0.7 ms (High vs High-again, same settings), so spot shadows could not be told apart. The local-light copy measured 0.114 ms (one window with the camera under water). Ways to cut the glow later: fewer pieces and shadow taps per ray (coarser shafts), or the glow at half resolution in its own pass.
- **Measured cost under water** (scene (b): night, 20 m under water, headlamp and a lit grid, 3 lights: 1 spot with a shadow map and a mask; ms of GPU for the volume pass, the local-light copy timed separately by its stand-in):

| | High-NoLocalLights (M6) | High-LightsSurface | High / High-again | High-NoLightShadows |
|---|---|---|---|---|
| Volume pass | 0.69 | 0.68 | 3.39 / 3.25 | 2.29 |
| Local-light copy | — | — | 0.10 / 0.10 | 0.10 |
| Volume + copy | 0.69 | 0.68 | **3.49 / 3.35** | 2.39 |

  The copy costs 0.10 ms. The glow in the water is ~2.6 ms over M6 (target 0.3 ms): under water a lamp's sphere holds the camera, so every pixel traces it; ~1.6 ms without shadows, and ~1 ms more for the 8 shadow lookups per ray of the one shadowed spot (their per-pixel offsets also scatter the texture reads). Noise here is small (High vs High-again 0.14 ms). **Tried and reverted:** the glow at half resolution in its own pass before the volume pass, upsampled with depth-aware weights (`LightGlowResolution` Half / Full; `07a4968`, fixes `c3b9abf`, `b86acd4`, reverted in `3883ad0`). In game it first showed a diagonal grid (the shadow taps' interleaved-gradient offsets taken at every second pixel), and after fixing that it stayed grainy inside the beams even with a 4×4-texel tent upsample; the user did not like the look, and its cost was never measured. The underwater glow stays at full resolution; its cost is still open.
- **Still to do (left for another day, 2026-12-04):**
  1. Sweep (c): day, open sea, no light near the water; camera still, `GpuTiming` and `CostSweep` on, the `GPU WaterSurface` lines from `%APPDATA%\SpaceEngineers\SpaceEngineers_*.log`. Target: High equal to High-NoLocalLights within noise (with no lights the loops run zero times).
  2. Decide on the underwater glow's cost from (b) (~2.6 ms over M6): accept it like (a), or cut it with fewer glow pieces / shadow taps per ray (the step 4 fixes made the shafts smooth with 4 pieces and 8 taps, so fewer brings back coarser shafts). The half-resolution pass is ruled out (look).
  3. Step 5 question, report only: diving deep in daytime, does the game's auto exposure lift the black deep sea back to navy?
  4. Then close M7: tick the milestone in section 6 as done.

## 16. M7 work plan: local lights on and under the water

Planned 2026-12-04. Written to be implemented step by step by an agent working at low effort: every step names its files, gives the code for the hard parts, and ends with a compile check, a commit and an in-game check by the user. Do the steps in order, and do not start a step before the user has reported on the previous one.

### 16.1 What the player sees when M7 is done

- **Above the water, at night:** every light near the sea puts a highlight on the water, which the waves stretch into a glinting path like the sun's column, and lights the foam near it. Light shining into the water makes the water glow in the light's colour; a spotlight aimed into the sea shows its beam as a cone inside the water, ending at the seabed. A lamp under the surface glows up through it.
- **Under the water:** the headlamp and ship lights light the terrain near them at any depth, dimmed by the water between the lamp, the terrain and the eye but not by the M6 daylight loss, and show their beams as cones in the water, shadowed where the game has a shadow map for that spotlight. Emissive surfaces (screens, lamp bulbs) stay bright. Lamps under the water mirror in the underside of the surface.
- With no light near the sea, and with `LocalLights` Off, the sea looks exactly as in M6.

### 16.2 How the game draws its lights (facts this plan relies on)

Sources: the decompiled `VRage.Render11` and the game's `Content/Shaders`.

1. **Order in the lighting stage** (`MyGBufferResolver.DoWork` → `MyLightsRendering.Render`). The LBuffer is cleared to black at frame start (`MyGBuffer.Clear`, called from `MyRenderScheduler.Init`). Then, all additive into the LBuffer: point lights (`RenderPointlightsTiled`, `Lighting/LightPoint.hlsl`), spotlights (`RenderSpotlights`, cone proxies, `Lighting/LightSpot.hlsl`, at most 32), then `RenderDirectionalEnvironmentLight` (`Lighting/LightDir.hlsl`: emissive + sky light + sun, fogged; and the sky). **So just before `RenderDirectionalEnvironmentLight` the LBuffer holds exactly the sum of the point and spot lights**, without emissive, sun or sky light.
2. **The game's point-light tiles can't be reused.** `Lighting/PrepareLights.hlsl` keeps a light in a 16×16-pixel tile only if its sphere meets that tile's depth range of the opaque scene. Over deep water that range is the seabed far below the surface, and tiles with only sky get no lights, so lights at the surface go missing exactly where the sea needs them.
3. **Where the frame's lights are.** The main view's cull query (`MyManagers.Cull.GetCullQueries()`, the entry with `ViewType == MyViewType.Main`) has `Results.PointLights` and `Results.SpotLights` (`MyList<MyLightComponent>`). The transparent stage's job, which records our pass, depends on the light-preprocess job (`MyShadows.SetVisibleLights` → `MyLightsRendering.PostprocessCulling`), so both lists are final when our pass runs. The lighting job reads them at the same time; both only read.
   - `PointLights` also holds glare-only spotlights (added by `SetVisibleLights`) and distant flare lights (`MyFlareRenderer.AddDistantFlares`): keep only `Data.PointLightOn`, as the game's `PreparePointLights` does. In `SpotLights` keep only `Data.SpotLightOn`.
   - `Data` is the light's original message data. The values the game's shaders use come from `WritePointlightConstants(ref MyPointlightConstants)` (the position is in **view** space, `ViewAt0`; the falloff is already transformed to `1 / (0.001 + (f / 1.5)³)`) and `WriteSpotlightConstants(ref SpotlightConstants)` (camera-relative world position, direction, up, aperture cos, range, colour, transformed falloff, and `ShadowMatrix`: camera-relative world → shadow and mask texture space, already transposed for HLSL; the method returns the reflector mask texture). A light with both spot and point on is in both lists, so it becomes two entries.
4. **Light model** (`Lighting/LightingModel.hlsli`). `GetAttenuation(d, range, falloff)` returns x = (1 − (d/r)⁴)³, the range window, and y = 1 / (1 + falloff·(d/r)²), the distance falloff. The point and spot passes add `att.x × CalculateLight(surface, L, color, 1, glossFactor, diffuseFactor × att.y)`; the spot pass also multiplies by the reflector mask and the shadow, with a hard cone (`dot(-L, direction) > apertureCos`). The specular is the game's Blinn-Phong (`SpecularPhong`) with a Schlick Fresnel on N·V scaled by gloss²; with f0 = 1 that Fresnel is 1.
5. **Spot shadows.** At most 4 shadow maps per frame (`MyShadows.PrepareSpotlights`, R32 depth, size `ShadowMemoryQuality.ShadowSpotResolution()`), found with `MyManagers.Shadows.GetShadowMap(light)` (null if the light has none). Sampled with `SampleCmpLevelZero(ShadowmapSampler, uv, z)`, the comparison sampler at s15 (`MySamplerStateManager.Shadowmap`), with a 7-tap PCF and `shadowFadeout`. The reflector mask is the `.r` channel sampled at the same uv with `TextureSampler`.
6. **Free slots.** b10 and t23–t31 are unused by the game's headers and by the plugin, which uses b8, b9 and t20–t22.
7. **Constant buffers.** `MyRenderContext.GetObjectCB(size)` returns one buffer per 16-byte-aligned size per context. Two of our buffers with the same size would be the same buffer and overwrite each other, and the atmosphere pass, which runs between our surface pass and the volume pass, may map a buffer of any size.

Every internal member named above was compile-checked against the publicized `VRage.Render11` on 2026-12-04 (game 1.210.014).

### 16.3 Design decisions

- **D1. The plugin's own light list.** Each frame, on the CPU, from the lists in 16.2 (3): the nearest lights whose sphere reaches the sea, capped by preset (8–32), uploaded to b10. Each light carries the pixel rectangle its sphere can cover, so the shaders skip it everywhere else for a few instructions. Not the game's tiles (16.2 (2)), and no compute pass.
- **D2. Forward lighting inside the existing passes.** The surface pass and the underwater volume pass loop over the list and use the game's own `GetAttenuation` and `CalculateLight`, so a light's highlight on the sea matches how the same light shades terrain. No new pass for the surface.
- **D3. Light in the water body is single scattering along the straight view ray.** It is not refracted: the plugin's refraction is a uniform screen shift, so the seabed and the lamp's bulb are drawn at their true place, and the glow must be too. Per light, the integral of the distance falloff along the part of the ray inside the light's sphere (and cone, for a spotlight) is analytic. That part is cut into 4 pieces of equal falloff integral: in each, the water loss (view path + path from the light) is integrated exactly as a linear optical depth between the piece's ends, and the range window, mask and phase (Henyey–Greenstein, g = 0.5) are taken at its middle; a spot shadow is the mean of 2 one-tap lookups per piece (8 per ray), placed by a fixed per-pixel offset (interleaved gradient noise). (Changed after the step 4 in-game checks: a shadow taken once per ray, at the point nearest the light, cut dark ghost bands through the glow away from the real shadow; one on/off shadow per piece then turned shadow shafts into stacked hard-edged slabs.) (Changed after the step 3 in-game check: one loss for the whole part, taken at the point nearest the light, turned long beams green and up to 10x too bright on one side and blue and too dark on the other, with a hard zigzag edge between. The new form is within 3% of brute-force integration at the median, 14% at the 95th percentile, over 160 random scenes.) Spotlight beams are cones, a ray that crosses a beam where it is shadowed is dark, and there is no ray marching. The strength follows the same law as the M6 sunlit in-scattering (`UnderwaterColor × extinction × irradiance / π`), times `LightScatter`.
- **D4. Under water, local light is separated from daylight with a copy.** A prefix on `MyLightsRendering.RenderDirectionalEnvironmentLight` copies the LBuffer (point + spot light, 16.2 (1)) into a borrowed texture. The volume pass dims daylight by the water above each point (as in M6), local light by the water between the lights and the point (estimated from our list), and keeps emissive at full strength (read from the G-buffer). Not done by replacing or text-patching the game's lighting shaders, which would break on game updates and clash with other plugins. The copy is only taken when the camera is at or under the water, armed a little before it gets there.
- **D5. Above the water, the seabed seen through the surface keeps the M4 vertical-path dimming for all its light**, local light included. Close enough for lights above the sea, and not worth a copy every frame.
- **D6. No new shader permutations.** Counts and flags are constants; with no lights the loops do nothing.

### 16.4 Data, slots and files

| Slot | Contents | Passes |
|---|---|---|
| b10 | `WaterLights` constant buffer: header + 32 × `WaterLightData` | surface, volume |
| t23–t26 | spot shadow maps, up to 4 | surface, volume |
| t27–t30 | spot reflector masks, up to 4 different textures | surface, volume |
| t31 | `WaterLocalLight`: the LBuffer copy taken before the directional pass | volume |
| t0–t4 | the G-buffer (`rc.PixelShader.SetSrvs(0, MyGBuffer.Main)`), for emissive | volume |
| s15 | `MySamplerStateManager.Shadowmap`, bound in every pass, also with `NO_SHADOWS` | surface, volume |

C# layout of one light, 160 bytes, matching `WaterLightData` in `WaterLights.hlsli` field for field:

```csharp
[StructLayout(LayoutKind.Sequential)]
public struct WaterLightGpu
{
    public Vector4 PosRange;     // xyz camera-relative world position, w range (m)
    public Vector4 ColorFalloff; // rgb colour, w falloff (the transformed value from Write*Constants)
    public Vector4 Factors;      // x gloss factor, y diffuse factor, z spot shadow slot 0-3 (-1 none), w mask slot 0-3 (-1 none)
    public Vector4 SpotDirCos;   // xyz spot direction, w aperture cos; -2 for a point light
    public Vector4 UpHeight;     // xyz radial up at the light, w height above the mean sea surface (m, + above)
    public Vector4 Rect;         // pixels: xmin, ymin, xmax, ymax
    public Matrix Shadow;        // spot: SpotlightConstants.ShadowMatrix exactly as returned; point: all zero
}
```

The buffer is `Vector4 LightParams` (x light count, y in-scatter strength: `LightScatter` in Full mode, else 0; z spot shadows on, 0/1; w local/daylight split bound, 0/1), `Vector4 LightParams2` (x 1 / spot shadow map size, or 0), then 32 lights: 32 + 32 × 160 = 5152 bytes. Always write all 32 entries; the count says how many are valid.

Files:

- `ClientPlugin/Shaders/WaterLights.hlsli`: **already written and compile-checked during planning.** All 14 permutations compiled with every function called from the surface and volume shaders and the G-buffer header included in the volume permutation. It holds the b10 layout, the texture slots and these functions: `WaterExtinction`, `LightTouchesPixel`, `LightAboveWater`, `WaterPathFromLight`, `SpotShadow`, `SpotMask`, `SpotFactor`, `LocalLightsSurface`, `LocalLightsDiffuse`, `ClipToCone`, `LocalLightsInScatter`, `LocalLightLoss`. The ray–cone clip was checked against brute-force sampling on 20 000 random rays, and the falloff integral against numerical integration on 2 000 cases. Change it only to fix a real problem.
- `tools/compile_shaders.py`: the offline compile check. It flattens includes like `ShaderSet` and compiles all 14 permutations with `d3dcompiler_47`. Run `python tools/compile_shaders.py` from the repository root after every shader edit; every line must say OK.
- New: `ClientPlugin/Render/WaterLights.cs`, `ClientPlugin/Render/LocalLightSplit.cs`, `ClientPlugin/Patches/LocalLightSplitPatches.cs`.
- Changed: `WaterCommon.hlsli`, `WaterPS.hlsl`, `Render/ShaderSet.cs`, `Render/WaterRenderer.cs`, `Config.cs`, `Render/WaterQualitySettings.cs`, `Patches/AtmosphereRendererPatch.cs`, `PLAN.md`.

### 16.5 Settings

New enum `LocalLightsMode { Off, Surface, Full }`. New options under a new separator `"Lights"`, after `Transparency`:

| Setting | Control | Default | Low / Medium / High / Ultra | Description in the dialog |
|---|---|---|---|---|
| `LocalLights` | dropdown | Full | Surface / Full / Full / Full | "Ship, station and character lights on the sea. Surface: highlights on the water and lit foam. Full: also light glowing in the water, spotlight beams, and under water local light kept apart from daylight." |
| `LocalLightCount` | slider 4–32, step 4 (a float like `MeshDetail`, rounded when used) | 16 | 8 / 12 / 16 / 32 | "How many of the nearest lights the sea uses." |
| `LocalLightShadows` | checkbox | true | off / off / on / on | "Spotlight shadows on the sea and in light beams (the game's spotlight shadow maps, at most 4)." |
| `LightScatter` | slider 0–3, step 0.05 | 1 | not driven by presets | "How brightly the water glows around lights and in spotlight beams." |

- The first three use `SetDriven` and are set in `ApplyPreset`; `LightScatter` uses `SetField`. Add `LocalLights`, `LocalLightCount` and `LocalLightShadows` to `WaterQualitySettings` (fields, `FromConfig`, `ForPreset`, `ToString`) and name them in the `Quality` description.
- `CostSweep`: add `High-NoLocalLights` (Off), `High-LightsSurface` (Surface) and `High-NoLightShadows`.
- Debug view: append `LocalLights` at the end of `WaterDebugView`, after `Underwater`, so the existing values keep their numbers; in the shader `#define DEBUG_LOCAL_LIGHTS 11`. It shows only the light the local lights add in each pass.

### 16.6 Steps

Every step ends the same way: `python tools/compile_shaders.py` (all OK), `dotnet build WaterModShader.sln -c Release` (0 errors), a commit named `M7 step N: ...`, then ask the user for the in-game check listed, and wait.

**Step 1: the light list (CPU only, nothing visible changes).**

1. Add `LocalLightsMode`, the four settings (16.5) and the `LocalLights` debug view to `Config.cs`, and the three driven ones to `WaterQualitySettings`. The cost-sweep entries wait for step 6.
2. Write `Render/WaterLights.cs`, a static class:
   - Constants `MaxLights = 32` (equal to `MAX_WATER_LIGHTS`), `ShadowSlots = 4`, `MaskSlots = 4`, `CbSize = 32 + MaxLights * 160`.
   - State reused every frame: `WaterLightGpu[] gpu = new WaterLightGpu[MaxLights]`, `IDepthTexture[] shadowMaps = new IDepthTexture[4]`, `ISrvBindable[] masks = new ISrvBindable[4]`, and candidate arrays (score keys, indices, light data) that only ever grow. No LINQ, no allocation per frame.
   - `public static int Count, SpotCount, ShadowCount, MaskCount, Candidates; public static float ShadowTexel, Scatter;`
   - `public static void Clear()`: `Count = 0; Scatter = 0;` and null the texture slots. Used when `LocalLights` is Off.
   - `public static void Select(WaterSnapshot water, Vector3D cameraPos, ref Matrix viewProj, int maxLights, bool shadows, float scatter, bool cameraAboveWater, double swellAmplitude)`:
     1. Find the main cull query: loop `MyManagers.Cull.GetCullQueries()` up to `Size`, take the `CullQueries[i]` with `ViewType == MyViewType.Main`. None → `Clear()`, return.
     2. Point lights: for `i < PointLights.Count`, skip unless `light.Data.PointLightOn`; `var c = default(MyPointlightConstants); light.WritePointlightConstants(ref c);`; position `Vector3.Transform(c.Light.Position, MyRender11.Environment.Matrices.InvViewAt0)` (view space → camera-relative world); range, colour, falloff, gloss and diffuse factors from `c.Light`; `SpotDirCos.w = -2`; no mask, no shadow, zero matrix.
     3. Spot lights: for `i < SpotLights.Count`, skip unless `light.Data.SpotLightOn`; `var s = default(SpotlightConstants); ISrvBindable mask = light.WriteSpotlightConstants(ref s);`; position `s.Spotlight.Light.Position` (already camera-relative world), direction `s.Spotlight.Direction`, aperture cos `s.Spotlight.ApertureCos`, range, colour, falloff and factors from `s.Spotlight.Light`, matrix `s.ShadowMatrix` as it is; `IDepthTexture shadowMap = MyManagers.Shadows.GetShadowMap(light)`.
     4. Keep a candidate only if its range is > 0.05, its largest colour channel is > 1e-4, its sphere reaches the sea and it is on screen. In double: `world = cameraPos + pos`, `rel = world − water.Center`, `r = rel.Length()`, `up = rel / r`, `tide = Dot(up, water.TideDirection) × water.TideHeight`, `h = r − water.Radius − tide` (height above the mean surface). Keep if `h − range ≤ swellAmplitude + 0.5` and, when the camera is above the water, `h + range ≥ −100`. On screen: `ComputeRect` (below) returns true.
     5. Score = `max(pos.Length() − range, 0)`; sort with `Array.Sort(keys, indices, 0, n)`; take the first `maxLights`.
     6. Fill `gpu[k]`, with `UpHeight = ((Vector3)up, (float)h)`. Shadow slot: when `shadows` and `shadowMap != null` and fewer than 4 slots are used, the next slot (and `shadowMaps[slot] = shadowMap`); else −1. Mask slot: the index of `mask` in `masks` (compare references), added if fewer than 4 are used; −1 if `mask` is null or all 4 are taken. `ShadowTexel = 1f / shadowMaps[0].Size.X` when any shadow slot is used, else 0. `Scatter = scatter`. Count the spot, shadow and mask entries for the log.
   - The pixel rectangle, in the row-vector convention `OceanQuadtree.ExtractSidePlanes` uses for `ViewProjectionAt0`; `res` = `MyRender11.ResolutionI`, the space of `SV_Position` in our passes:

     ```csharp
     /// <summary>Pixels the sphere (camera-relative centre p, radius r) can cover; false when it is off screen.</summary>
     private static bool ComputeRect(Vector3 p, float r, ref Matrix m, Vector2 res, out Vector4 rect)
     {
         rect = new Vector4(0, 0, res.X, res.Y);
         if (p.LengthSquared() <= (r + 1) * (r + 1))
             return true; // the camera is in or next to the sphere: the whole screen
         float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
         for (int c = 0; c < 8; c++)
         {
             float x = p.X + ((c & 1) != 0 ? r : -r), y = p.Y + ((c & 2) != 0 ? r : -r), z = p.Z + ((c & 4) != 0 ? r : -r);
             float cx = x * m.M11 + y * m.M21 + z * m.M31 + m.M41;
             float cy = x * m.M12 + y * m.M22 + z * m.M32 + m.M42;
             float cw = x * m.M14 + y * m.M24 + z * m.M34 + m.M44;
             if (cw <= 1e-3f)
                 return true; // a corner behind the camera: the whole screen (conservative)
             float px = (cx / cw * 0.5f + 0.5f) * res.X, py = (0.5f - cy / cw * 0.5f) * res.Y;
             minX = Math.Min(minX, px); maxX = Math.Max(maxX, px);
             minY = Math.Min(minY, py); maxY = Math.Max(maxY, py);
         }
         if (maxX < 0 || maxY < 0 || minX > res.X || minY > res.Y)
             return false;
         rect = new Vector4(Math.Max(minX, 0) - 1, Math.Max(minY, 0) - 1, Math.Min(maxX, res.X) + 1, Math.Min(maxY, res.Y) + 1);
         return true;
     }
     ```

   - Every 5 s while `DebugView == LocalLights` or `GpuTiming` is on: `Log.Info($"Local lights: {Candidates} near the sea, {Count} used ({SpotCount} spot, {ShadowCount} with shadow maps, {MaskCount} masks)")`. Once per session, log the three constant-buffer sizes (b8 `GlobalsSize`, b9 `InstancesSize`, b10 `CbSize`); if two are equal, pad b10 by 16 bytes (16.2 (7)).
3. `WaterRenderer.DrawInternal`: right after the loop that measures the camera states, when the frame's `settings.LocalLights != Off`, call `WaterLights.Select` once with the handled planet whose `|CameraState.Height|` is smallest (its `Amplitude` as the swell amplitude, `Side == 1` as "camera above the water"), the rounded `LocalLightCount`, `LocalLightShadows`, and `scatter` = `Config.Current.LightScatter` in Full mode, else 0. Otherwise call `WaterLights.Clear()`.

Check (user, in game): at night near a lit base on the shore, with DebugView `LocalLights`, the log line lists lights; the count drops when lights are switched off or the camera moves away; nothing on screen changed.

**Step 2: highlights and lit foam (surface pass, every preset).**

1. Move `#define WATER_IOR 1.33` and `FresnelWaterToAir`, unchanged, from `WaterPS.hlsl` to the end of `WaterCommon.hlsli` (before its `#endif`): `WaterLights.hlsli` needs them.
2. `WaterPS.hlsl`: `#include "WaterLights.hlsli"` on the line after `#include "WaterCommon.hlsli"`, and `#define DEBUG_LOCAL_LIGHTS 11` with the other debug defines.
3. `ShaderSet.Files`: add `"WaterLights.hlsli"` (the embedded fallback extracts only the listed files).
4. `WaterLights.Bind(MyRenderContext rc, bool split)`: map b10 like `WriteGlobals` does (`rc.GetObjectCB(CbSize)`, `MyMapping.MapDiscard`, write the two header vectors, then all 32 `gpu` entries, `Unmap`) and bind it with `rc.DeviceContext.PixelShader.SetConstantBuffer(10, cb.Buffer)`; `rc.PixelShader.SetSrv(23 + i, shadowMaps[i])` and `rc.PixelShader.SetSrv(27 + i, masks[i])` for i 0–3 (null for unused slots); `rc.PixelShader.SetSampler(15, MySamplerStateManager.Shadowmap)`. Header: `LightParams = (Count, Scatter, ShadowCount > 0 ? 1 : 0, split ? 1 : 0)`, `LightParams2 = (ShadowTexel, 0, 0, 0)`. Call `WaterLights.Bind(rc, false)` at the end of `WaterRenderer.Begin`. With `LocalLights` Off it still binds, with count 0.
5. `WaterRenderer.UnbindCommon`: `rc.DeviceContext.PixelShader.SetConstantBuffer(10, null)` and `rc.PixelShader.SetSrv(slot, null)` for slots 23–31. Leave s15 alone: the transparent stage binds the same sampler there itself.
6. `WaterSurfacePS` in `WaterPS.hlsl`:
   - After `uint2 pixel = ...`: `float2 pixelF = input.Position.xy; float3 localDebug = 0;`.
   - Just before `float3 shaded = 0;`: `float3 localFoam = above ? LocalLightsDiffuse(P, up, pixelF) : 0;` (computed once, used by both foams).
   - Opaque branch (the last `else`), after `shaded += MainDirectionalLight(surface) * shadow;`: `float3 lights = LocalLightsSurface(surface, pixelF, false); shaded += lights; localDebug += lights;`
   - Refraction branch from above, after `float3 reflection = skyReflection + MainDirectionalLight(specSurface) * shadow;`: `float3 lightSpec = LocalLightsSurface(specSurface, pixelF, false); reflection += lightSpec; localDebug += lightSpec;`
   - Shore foam in that branch: `float3 foamLit = ShadingParams.z * (bodyLight + localFoam);`.
   - Crest foam near the end: add `+ foamAlbedo * localFoam` to its `foamLit`.
   - Just before `if (debugOut.x >= 0)`, and so before the purple fallback for `debugView >= DEBUG_THICKNESS`: `if (debugView == DEBUG_LOCAL_LIGHTS) return float4(localDebug, 1);`.

Check (user, in game): at night at the scene of the M7 request screenshot, each light near the water makes a highlight that the waves stretch into a glinting path; foam near lights is lit; Quality Low (opaque sea) shows the highlights too; a character's headlamp and a spotlight block aimed at the water show the beam's mask pattern on the water; a railing between a shadow-casting spotlight and the water puts its shadow on the water (with `LocalLightShadows` on); `LocalLights` Off looks exactly like M6; DebugView `LocalLights` is black away from lights.

**Step 3: light glowing in the water, seen from above (Full mode).**

In the refraction branch from above, right after `float3 body = refracted * seabedLight * transmit + ScatterColor.rgb * bodyLight * (1 - transmit);`:

```hlsl
// M7: light of the local lights scattered by the water under the surface, along the straight view ray (the seabed
// and the lamps are drawn at their true place, PLAN 16.3 D3).
float3 glow = LocalLightsInScatter(P, P / dist, min(pathBehind, 200), pixelF);
body += glow;
localDebug += glow;
```

Check (user, in game): a spotlight on a pier or a boat aimed down into the water at night lights a cone of water that ends at the seabed; a light under the surface (a submerged interior light) glows up through it; `LightScatter` 0 removes the glow and 2 doubles it; nothing changes in daylight away from lights.

**Step 4: under the water, beams in the water and lamps on the underside of the surface.**

1. `WaterRenderer.DrawVolumeInternal`: after `WriteGlobals(...)`, call `WaterLights.Bind(rc, false)` again. What the surface pass put in b10 is not reliable any more (16.2 (7)), so always map it again. `UnbindCommon` already unbinds it.
2. In `UnderwaterVolumePS`, after `float3 inScatter = WaterInScatter(...);`:

   ```hlsl
   // M7: light of the local lights scattered towards the camera along the view ray, from the near plane on.
   float3 lightScatter = LocalLightsInScatter(ray * CameraFrac.w, ray / rayLen, path, position.xy);
   inScatter += lightScatter;
   ```

   After the existing `DEBUG_UNDERWATER` block: `if (debugView == DEBUG_LOCAL_LIGHTS) { o.InScatter = float4(lightScatter, 0); o.Transmit = 0; }`.
3. Surface seen from below (the `!above` refraction branch), after `shaded = through * (1 - F) + waterBody * F;`:

   ```hlsl
   // M7: lamps under the water mirror in the underside (water-to-air Fresnel: total internal reflection outside the window).
   SurfaceInterface underside = surface;
   underside.N = nb;
   underside.albedo = 0;
   underside.base_color = 0;
   float3 lampsBelow = LocalLightsSurface(underside, pixelF, true);
   shaded += lampsBelow;
   localDebug += lampsBelow;
   ```

4. Added after the in-game check: lamps above the water seen from below through Snell's window. `LocalLightsThroughWindow` (WaterLights.hlsli) gives each lamp above the water the sun's lobe around the refracted ray (falloff, cone, mask, shadow; gloss factor), added to `through` next to `sunLobe` in the `!above` branch.

Check (user, in game): under water at night the headlamp's beam is a soft cone in the water, bright near the lamp and fading with distance; a submerged spotlight's beam is a cone cut by terrain and darker where the game shadows it; looking up near a lamp under the water, its image shows in the underside of the surface outside Snell's window; day scenes without lights are unchanged.

**Step 5: under the water, local light kept apart from daylight** (closes the M6 TODO "lighting in deep water").

1. `Render/LocalLightSplit.cs`:

   ```csharp
   /// <summary>
   /// M7: under water, a copy of the LBuffer taken just before the game's directional/environment pass holds exactly the
   /// point and spot light (PLAN 16.2 (1)), so the volume pass can dim daylight and local light each by its own water
   /// path. Borrowed and cleared at frame start and released after the transparent stage ran, both on the render thread;
   /// the copy itself is recorded on the lighting job's context, which the GPU runs before the transparent stage.
   /// </summary>
   public static class LocalLightSplit
   {
       /// <summary>Set by the water pass each frame: the camera is at, under or close to the water.</summary>
       public static volatile bool WantedNext;
       /// <summary>Decided at frame start, so both jobs agree for the whole frame.</summary>
       public static bool ThisFrame { get; private set; }
       public static IBorrowedRtvTexture Texture { get; private set; }
       private static bool failed;

       // BeginFrame: Release(); ThisFrame = WantedNext && !failed && Config.Current.Enabled && !WaterRenderer.Failed
       //   && MyGBuffer.Main != null && MyGBuffer.Main.SamplesCount <= 1. If ThisFrame:
       //   Texture = MyManagers.RwTexturesPool.BorrowRtv("WaterLocalLight", lbuffer.Size.X, lbuffer.Size.Y, MyGBuffer.LBufferFormat);
       //   MyRender11.RC.ClearRtv(Texture, default(RawColor4));   (so a frame whose capture did not run reads zero local light)
       // Capture(rc): if ThisFrame && Texture != null: rc.SetRtvNull(); rc.CopyResource(MyGBuffer.Main.LBuffer, Texture);
       // EndFrame: Release();
       // Release: Texture?.Release(); Texture = null;
   }
   ```

   Each public method catches every exception: log it once, set `failed = true`, `ThisFrame = false`, release the texture. The water keeps rendering without the split (as in M6), and the split stays off for the session.
2. `Patches/LocalLightSplitPatches.cs`:

   ```csharp
   [HarmonyPatch(typeof(MyRenderScheduler), nameof(MyRenderScheduler.Init))]
   public static class RenderSchedulerInitPatch
   {
       public static void Prefix() => LocalLightSplit.BeginFrame();
   }

   [HarmonyPatch(typeof(MyLightsRendering), nameof(MyLightsRendering.RenderDirectionalEnvironmentLight))]
   public static class DirectionalLightPatch
   {
       public static void Prefix(MyRenderContext rc) => LocalLightSplit.Capture(rc);
   }
   ```

   In `TransparentConsumeWorkPatch.Postfix` add `LocalLightSplit.EndFrame();` after `GpuTimer.Collect();`.
3. `WaterRenderer.DrawInternal`, once per frame: `LocalLightSplit.WantedNext = settings.LocalLights == LocalLightsMode.Full && !Config.Current.UseModUnderwaterFog && (a handled planet has CameraState.Height < Math.Max(2.0, 2 * Amplitude));`. It is armed before the camera reaches the water, so the first frame under water already has the copy.
4. `WaterRenderer.DrawVolumeInternal`: `bool split = LocalLightSplit.ThisFrame && LocalLightSplit.Texture != null;`, passed to `WaterLights.Bind(rc, split)`; when true, also `rc.PixelShader.SetSrv(31, LocalLightSplit.Texture)` and `rc.PixelShader.SetSrvs(0, MyGBuffer.Main)`. After the draw: `rc.PixelShader.ResetSrvs(0, MyGBufferSrvFilter.ALL)` (`UnbindCommon` clears t31).
5. `WaterPS.hlsl`, inside the existing `#ifdef WATER_VOLUME`, before `struct VolumeOut`: `#include <GBuffer/GBuffer.hlsli>` and `Texture2D<float4> WaterLocalLight : register(t31);`. In `UnderwaterVolumePS`, before `float caustic = 0;`, add `float3 viewTransmit = transmit; float3 localFix = 0; float3 localShown = 0;`. At the end of the `if (!surface && !sky)` block, after the caustics:

   ```hlsl
   // M7: transmit now dims daylight (sun and sky light) by the water above the point. The game added the local lights
   // to this pixel before its directional pass, and the copy taken then (t31) holds exactly them: give them their own
   // loss (the water between each light and the point, then the view path), and keep emissive surfaces bright.
   [branch] if (LightParams.w > 0)
   {
       float3 local = WaterLocalLight.Load(int3(pixel, 0)).rgb;
       float3 localTransmit = viewTransmit * LocalLightLoss(q, position.xy, viewTransmit);
       SurfaceInterface g = read_gbuffer(pixel);
       float3 emissive = g.albedo * g.emissive * frame_.Post.BloomEmissiveness;
       localFix = local * (localTransmit - transmit) + emissive * (viewTransmit - transmit);
       localShown = local * localTransmit;
   }
   ```

   Then write `o.InScatter = float4((inScatter + localFix) * (1 - meniscus), 0);`, and in the `DEBUG_LOCAL_LIGHTS` block show `lightScatter + localShown`. `localFix` can be negative: do not clamp it. The blend computes `LBuffer × transmit + InScatter`, which is `daylight × transmit + local × localTransmit + emissive × viewTransmit`.

Check (user, in game): in daytime, dive to 100 m or more with `DarkDepth` 250: the water away from lights stays near black, but the headlamp lights the seabed in front of it (going to the water's colour with distance), lit cockpit screens and lamps stay bright, and crossing the surface shows no one-frame flash. DebugView `LocalLights` under water shows only lamp-lit terrain and beams; if it shows the whole scene, the copy holds more than local light: stop and report. Also answer the M6 question: does the game's auto exposure lift the deep black sea back to navy? (Report only; not fixed in M7.)

**Step 6: presets, cost and the log.**

1. Add the `CostSweep` entries (16.5). Check that changing the preset sets the three driven settings and that changing one of them by hand switches to Custom.
2. Measure with `GpuTiming` and `CostSweep` (the user runs them): (a) night, above the water, at the base from the request screenshot with 10–20 lights in view; (b) night, under water at 20 m with the headlamp and a lit grid; (c) day, open sea with no light near the water, which must match M6 within noise. Targets on the GTX 1050 Ti at 1600×900: in (a), High at most 0.3 ms above High-NoLocalLights; in (b), the volume pass at most 0.3 ms above M6, the copy included; in (c), no difference. If (a) is over: first lower the High count to 12, then skip `LocalLightsDiffuse` beyond 100 m.
3. PLAN.md: an M7 entry in the progress log (what was built, what the user saw, the measured costs), the M6 deep-water TODO marked done, section 11 updated.

### 16.7 Rules for the implementation

1. Do not use the game's tiled light buffers (t13/t14) or `MyLightsRendering.GatherLights` (it fills a static list and is not thread-safe).
2. Only read the cull lists and the lights, and call `Write*Constants` and `GetShadowMap`. Never change a list or a light.
3. `WaterLights.Select` runs every frame on the transparent stage's job thread: no LINQ, no allocation, no locks, no game-thread objects.
4. Keep the three constant-buffer sizes (b8, b9, b10) different, and map b10 again in the volume pass.
5. HLSL cannot index separate textures with a variable: keep the `switch` helpers in `WaterLights.hlsli`.
6. The glow follows the straight view ray: do not refract it.
7. `localFix` in the volume pass may be negative: never `saturate` or `max` it, or the InScatter output.
8. Unbind what you bind: b10, t23–t31, and the G-buffer SRVs in the volume pass.
9. After every shader edit run `python tools/compile_shaders.py`; nothing goes into the game that the offline compiler did not accept.
10. With `LocalLights` Off the output must be the same as M6: the loops run zero times and the split is not armed.
11. One step per commit. Do not start the next step before the user has reported the in-game check. Comments in the project's style (why, not what); new comments name the milestone (M7).
12. A failure in the split's patches switches only the split off (step 5); everything inside `WaterRenderer.Draw` and `DrawVolume` is already covered by the renderer's fail-safe.

### 16.8 Verification

| Scene | Expected |
|---|---|
| Night, the base on the shore from the M7 request screenshot, camera above the water | A highlight under every light near the water, stretched into a glinting path by the waves; lit foam near lights; a faint glow of the light's colour in the water below lights |
| Character on a pier, headlamp at the water | A bright patch with the headlamp's mask pattern on the water; a glowing cone in the water below it |
| Shadow-casting spotlight on a boat or pier, aimed into the water | A beam cone in the water ending at the seabed; a railing's shadow on the water and in the beam |
| Lamp under the surface, seen from above | A glow through the water around it, fading with its depth |
| Night, under water at 10–20 m | The headlamp beam as a soft cone; terrain lit by it; submerged lights glowing in the water |
| Day, 100 m or deeper, `DarkDepth` 250 | Darkness away from lights; the headlamp lights the seabed; emissive screens bright |
| Looking up from under the water near a lamp | Its mirror image in the underside, outside the window |
| Crossing the surface with the headlamp on | No pop, no one-frame flash |
| `LocalLights` Off, any scene | Identical to M6 |
| A base with 100+ lights | At most `LocalLightCount` used; no errors; no stutter |
| `LocalLightShadows` off, or the game's shadows off | Beams and highlights without shadows, no errors |
| `Refraction` off (Low) | Highlights and lit foam only |

Cost targets: step 6.

### 16.9 Known limitations after M7

- At most 32 lights (the nearest, count by preset), and spot shadows only for the spotlights the game itself gives one of its 4 shadow maps.
- Light in the water is single scattering; per light and ray the mask is taken at 4 points and the shadow at 8, with a fixed per-pixel offset: shadow shafts in beams have a fine grain at their edges that stays on the screen while the camera moves, and very thin occluders (railings, poles) can come out dotted. Up to 8 extra shadow lookups per pixel for each shadow-casting spotlight (at most 4). Measured in step 6: the glow costs ~1 ms with 4 lights at 1600×900 on a GTX 1050 Ti, over the 0.3 ms target, accepted.
- Refraction of light at the surface is ignored: light paths and the glow are straight.
- Above the water, the seabed's local light is dimmed by the vertical water path, like daylight (16.3 D5).
- Seen from below, the total internal reflection mirrors the water body and the lamps' highlights, not the glow around lamps.
- Under water, the water path of local light is a weighted average over the listed lights (weighted by falloff, cone, reflector mask and N·L, not shadow); light from a lamp not in the list is assumed to have travelled about as far as the view path.
- Under water the glow costs ~2.6 ms over M6 with the headlamp and one shadowed spotlight at 1600×900 on a GTX 1050 Ti (step 6, scene (b)); a half-resolution glow was tried and reverted for its look.
- Particles under water are still not dimmed (M6 TODO, candidate for M8). Light glare (`MyFlareRenderer`, AdditiveTop billboards added after the volume pass) is the exception: `GlareDimming` scales each glare on the CPU by the water transmittance along the straight line from the camera to the light (the sea as a sphere at the mean surface, swell ignored), with the volume pass's extinction. The glare is dimmed and tinted, not blurred by the water. The game's light beams (`ReflectorCone*` line billboards of spotlight blocks, searchlights and the headlamp) get the same dimming, and a beam whose middle is under water takes the glow's colour (`UnderwaterColor x extinction`) (`BeamTint`).
