# M3: The game's lighting, detail waves, crest foam

Status: built 2026-12-03, partly verified in game.

**Deliverable:** Lighting: the game's sun, cascaded shadows, IBL, Fresnel, fog; detail waves; crest foam.

**Done when:** Cliff and ship shadows fall on the sea; sunsets reflect; the glint widens with distance; no faceting.

`PLAN x.y` and "section x" below are section numbers of the old single-file PLAN.md, which code comments also cite; [PLAN.md](../../PLAN.md#where-the-old-sections-went) says where each one is now.

## Progress log

- `Shaders/WaterPS.hlsl` includes the game's `Frame.hlsli`, `Lighting/LightingModel.hlsli`, `Lighting/EnvAmbient.hlsli` and `Shadows/Csm.hlsli` (flattened by `ShaderSet` from `MyShaderCompiler.ShadersPath`; `<...>` and nested quoted includes resolve there). Lighting follows `Lighting/LightDir.hlsl`: `AmbientDiffuse` and `AmbientSpecular` (close/far probes, BRDF LUT, `GetAmbientFarFactor`), `MainDirectionalLight` with a water `SurfaceInterface` (F0 0.02, metalness 0, albedo = mod fog colour × 0.3), shadow with `shadowFadeout`, then `Fog()`. Depth = linear view depth (`-world_to_view(P).z`).
- Shadows: the main-view gather of `Shadows/Shadows.hlsl` done per pixel (`ZBias`, `CalculateCascadeIndexFromSplit`, `GetHigherCascadeShadow`, `SampleShadow`). Four pixel-shader permutations with the game's defines: no shadows (when `EnableShadows`/`DebugOverrides.Shadows` is off or quality DISABLED) and LOW/NORMAL/HIGH from `ShadowGPUQuality`. **The result must be `saturate`d**: with `ENABLE_CASCADE_BLEND` `SampleShadow` returns up to 2 (the game's unorm target clamps it); without it, bright bands showed at cascade borders.
- Bindings (`WaterRenderer.Begin`): b0 frame constants, s0–s5 standard samplers, t10 skybox, t11/t17 close/far probes, t15 BRDF LUT; with shadows b4 `CascadeConstantBuffer`, s15 shadow sampler, t16 cascade array. `End` unbinds t10/11/15/16/17 and restores b4 = `CascadeConstantBufferOld` on all stages.
- Detail waves (normals only): 8 sine waves (2.3–33 m) along fixed world-axis directions, each faded by how tangential it is to the surface; 2 scrolling 3D gradient-noise ripple layers (0.8 and 0.3 /m) reusing `WaveNoiseGrad`. Phases and lattice cells are computed in double at the camera on the CPU, so the shader adds only camera-relative offsets. Strength scales with `DetailWaves` and sqrt(sea state), sea state = clamp(0.3 + 0.7 × WaveHeight × weather, 0.3, 2). Detail clock follows simulation speed and stops on pause. Each wave is filtered by pixel footprint; the lost slope variance goes into gloss.
- Gloss: total slope variance (base 2e-4 + unresolved detail + per-pixel normal change from `ddx/ddy`) → Blinn-Phong exponent n = 2/σ² − 2 → inverted through the game's `SpecularPhong` gloss mapping.
- Crest foam: normalized crest height (swell + chop) × steepness, broken up by the ripples, × `Foam` × sea state; lit diffusely (sun × shadow + ambient diffuse), albedo 0.75.
- Settings: `DetailWaves`, `Foam` sliders; `DebugView` (None, LightingOnly, ShadowTerm, Normals, Gloss, FoamMask).
- Offline check: all permutations compile with `d3dcompiler_47` (ps_5_0) using the same flattening.
- In game (2026-12-03): sea lit with the game's lighting, sky reflection and a soft glint column that widens with distance without sparkle; tree shadow falls on the water; after the `saturate` fix no cascade bands. Over a day/night cycle the user saw nothing odd, foam included (the `FoamMask` view is unlit by design). Not yet confirmed one by one: cliff/ship shadows on open water, sunset reflection, foam darkening in shadow, underwater fog, GPU cost of `WaterSurface` against the 0.5 ms Low budget; M1 30-minute soak and M2 smooth motion / pause / floating grid also still open.
