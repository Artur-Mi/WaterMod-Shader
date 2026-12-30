# Design

Why the plugin draws the sea the way it does: what is wrong with the mod's renderer, the prior art, and the design of
each part. Written on 2026-12-03, before M1, as sections 2–5, 9 and 10 of the old single-file PLAN.md. The numbers
are kept because code comments cite them (`PLAN 5.4` is section 5.4 here). Where the build went another way, an
**As built** note says so and the [milestone logs](milestones/) have the details. For where things are in the code
today, read [architecture.md](architecture.md).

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

**As built:** two more hooks joined this picture: the underwater volume pass right after the atmosphere (M6) and a copy of the light buffer just before the game's sun and sky pass (M7). The current picture is in [architecture.md](architecture.md#frame-order).

## 5. Design

### 5.1 Reading water from the mod (game thread)

- **API first.** The mod broadcasts a dictionary of delegates once, in `BeforeStart`, on mod message id 50271 (`SessionComponents/WaterAPIComponent.cs`). The plugin registers its handler when a session starts loading, before that broadcast, then calls `HasWater`, `GetPhysicalData` (centre, radius, min/max), `GetWaveData` (height, speed, scale), `GetTideData` and `GetTideDirection`, and `GetRenderData` (fog colour, transparent, lit).
- **Reflection only for what the API lacks:** `WaterComponent.WaveTimer` (the wave phase), `Settings.Volumetric`, `Settings.Texture`, `Settings.EnableFoam`, and the static `WaterUtils.GetWaveModifier` (the weather multiplier). These are looked up by type and member name in the mod's compiled script assembly, once per session. A missing piece switches off only the feature that needs it.
- **Snapshot hand-off.** Each frame (`IPlugin.Update`) the plugin builds an immutable `WaterSnapshot` per water planet and publishes it with a volatile swap (Aurora's pattern). The render thread never touches mod objects.
- **Smooth time.** `WaveTimer` advances by `WaveSpeed` per 60 Hz simulation tick. The snapshot stores the timer and when it was read; the render thread extrapolates with the simulation speed, so waves move smoothly at any frame rate and stop when the game is paused.

### 5.2 Hiding the mod's sea, but not its effects

- **Primary:** a Harmony prefix on the mod's `WaterRenderComponent.Draw`, patched by name after the mod compiles each session, skips drawing for planets the plugin handles. This also saves the mod's per-frame CPU work.
- **Fallback:** a prefix on `MyTransparentGeometry.AddBillboards` that drops billboards whose material is that planet's sea texture or the foam material. It must be thread-safe, because the mod calls it from a parallel loop.
- Splashes, bubbles, wakes, god rays and fish stay as the mod draws them. One exception: the ship whose water is simulated (M8)
  has foam of its own, so the mod's wake sprites are left out there (`ModWakeHiding`). The other: a small thing that falls into the sea near the
  camera makes a splash of ours, so the mod's puff at it is left out (`SplashWatch`, D27); the mod's sound stays.
- A planet is taken over only once everything needed for it is ready. In v1, planets with `Volumetric` water or a non-water texture (lava, cheese) stay with the mod's renderer.

### 5.3 Geometry: a GPU ocean on a cube-sphere (CDLOD)

- Same cube-sphere quadtree idea as the mod, but each leaf is one instance of a shared 32×32 grid patch, all drawn in one instanced call. Vertices come from `SV_VertexID` plus a per-instance structured buffer, so there is no vertex buffer or input layout to manage.
- The CPU picks nodes each frame (distance-based level of detail, frustum and horizon culling): a few hundred nodes, well under 0.1 ms.
- Vertices morph between detail levels, so there are no cracks or popping.
- **Precision.** The game renders camera-relative (camera at the origin). Node origins are computed in double precision on the CPU relative to the camera; the GPU only adds small offsets. Worst-case vertex error is a few millimetres.
- The mesh is displaced only by the large swell and the tide (5.4). Small waves are per-pixel normals.

**As built (M1, M5):** the patch is 16×16 cells (17×17 shared vertices, indexed since M5), and the per-patch data is a constant-buffer array at b9 (512 patches), not a structured buffer. The finest edge is 8 m; the split factor is the `MeshDetail` setting (3–5, set by the quality preset; 2.5–6 by hand).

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

**As built:** the game's `BeginProfilingBlock` is compiled out of release builds, so the pass is timed with the plugin's own D3D11 timestamp queries (`Render/GpuTimer.cs`, M5). Faces are drawn without culling, and whether a pixel sees the surface from above or below is decided per pixel from its near-plane point (M6). A postfix on the same method draws the underwater volume pass right after the atmosphere (M6).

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
- Medium, High and Ultra: screen-space reflections, for ships, cliffs and shores. Misses and screen edges fade back to IBL.

**As built (M5, rewritten 2026-12-28):** a small copy of what stands above the water, with mip levels; Medium uses the Low reflections, High the Medium ones, Ultra the High ones. How, and what each costs: [sea-surface.md](milestones/sea-surface.md#the-mirror-in-a-small-copy-2026-12-28).

### 5.9 Foam and light through waves

- Crest foam where swell and chop steepness peak, smoothed over time so it lingers; shore foam from thickness. Foam is lit diffusely (sun × shadow + ambient), so it doesn't glow.
- A sub-surface glow on backlit wave crests, when the sun is behind a wave and the view passes through it.
- Foam and normal textures are generated procedurally at load, so there are no third-party texture licences to deal with. Swapping in CC0 textures stays possible.

**As built:** there are no texture files at all: ripples, foam and caustics are noise computed in the shader (the wave-noise gradient and cellular noise).

### 5.10 Underwater

- The surface seen from below: a refraction window (Snell's window) with total internal reflection outside it.
- v1 keeps the mod's underwater fog override, which already drives the game's fog when the camera is under water.
- Later: an underwater volume pass after the atmosphere (absorption by distance, light shafts, caustics on terrain) to replace the plain fog.

**As built (M6):** the volume pass was built in M6. While the plugin draws the sea the camera is in, it cancels the mod's underwater fog and sun dimming (`Patches/UnderwaterFogPatch.cs`); the `UseModUnderwaterFog` setting keeps the mod's instead.

### 5.11 Shaders: shipping and compiling

- `.hlsl` sources live in `ClientPlugin/Shaders`, declared as the Pulsar asset folder in the PluginHub XML (`<Asset Name="AssetFolder" Path="ClientPlugin/Shaders" />`). Pulsar passes that folder to `LoadAssets(string)`.
- Includes (the plugin's own files plus the game's headers from the install) are flattened into one file under `<user data>/Storage/WaterModShader/`, then compiled with the game's `MyPixelShaders.Create` and `MyVertexShaders.Create`. That gives the game's caching and device-reset handling, and works under the Linux compatibility layer, whose include handler is broken.
- Quality levels are shader permutations selected with defines.

**As built:** the flattened copies are `Storage/WaterModShader/Shaders/*.flat.hlsl`. The shaders are also embedded in the DLL, for builds where Pulsar does not call `LoadAssets`. Permutations: the pixel shader in 3 sets (opaque, `WATER_REFRACTION`, `WATER_VOLUME`) × 4 shadow variants, plus 2 vertex shaders; quality settings other than shadows are constants, not permutations.

### 5.12 Settings

- The Pulsar config dialog (the template's settings generator): Enabled, Quality (Low, Medium, High, Ultra), Refraction, Screen-space reflections, Caustics, Detail wave strength, Foam amount, Colours (use the mod's or override), and debug views (wireframe, normals, thickness, foam mask, physics parity markers).
- Saved under `<user data>/Storage/WaterModShader/`.

**As built:** the settings are in `ClientPlugin/Config.cs`, in the groups General, Transparency, Lights and Debug. `Quality` (Low, Medium, High, Ultra, Custom) drives the costly ones; changing one of those by hand switches it to Custom (M5, M7).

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
| A game update changes renderer internals the plugin uses | Keep all internal-API use in one small interop file; Pulsar compiles on the player's machine, so breakage shows as a compile error; fail closed to the mod's rendering. **As built:** there is no single interop file; game internals are used across `Render/` and `Patches/` through the publicized `VRage.Render11` |
| A mod update renames types or fields | API first; reflection only for the timer and optional pieces; a missing piece keeps the mod's sea for that planet. The studied copy (V3.22) may differ from the current Workshop release, so check names against it in M0 |
| An exception on the render thread crashes the game | Wrap every entry point, switch off on the first error (5.13) |
| Leftover state on the deferred context breaks later passes | Unbind every SRV/RTV the plugin binds; restore constant buffer slots and samplers the transparent stage set |
| Wave precision drift | Lattice split (5.4), checked by the parity probe |
| Distant shoreline z-fighting | Small depth bias, soft shore fade by thickness |
| Shader compile stall on first load | One-time compile through the game's cache; log the time |
| Cost on low-end GPUs | Presets, and skipping the pass when no water is in view |
