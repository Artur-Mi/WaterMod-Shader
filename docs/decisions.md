# Decisions

The choices that shaped the plugin, with why, so they are not reopened without new information. Newest at the end.
Each points to where it is worked out in full. "Tried and dropped" entries are decisions too.

Before proposing an alternative to one of these, read its reason; if something has changed since, say what.

## From the original plan (2026-12-03)

The plan listed five open decisions with recommended defaults (old PLAN.md section 12). All five went with the default.

| # | Decision | Why |
|---|---|---|
| 1 | **Replace** the mod's sea, not augment its billboards | Augmenting is what Water Shading already does, and it can't reach per-pixel waves, depth, refraction or reflections |
| 2 | **Visual-only small waves** on top of the physics swell, with capped amplitude | Detail the physics doesn't need; capped so ships still sit visibly on the surface the physics uses |
| 3 | **Realistic PBR look**, with the mod's per-planet colours as the default and overrides in the settings | Worlds keep their configured look |
| 4 | **Stand alone**; detect Anomaly later for motion vectors | No dependency for players who don't use it |
| 5 | **Name and repository**: working name WaterModShader, public repo `Artur-Mi/WaterMod-Shader` on GitHub | PluginHub builds from a public GitHub repo. The final name and the manifest's `RepoId`/`Author` are still open for M8 |

## Design

| Decision | Why | Where |
|---|---|---|
| Draw from a prefix on `MyAtmosphereRenderer.RenderGBuffer`, into the LBuffer with depth write | The atmosphere then reads the sea's depth and hazes it like terrain; everything after (bloom, exposure, tone mapping) just works | [design 4, 5.5](design.md#55-the-render-pass) |
| Light the sea with the game's own shader functions, included from its headers | A light, shadow or sky reflection on the sea matches the same thing on terrain | [design 5.6](design.md#56-shading-reuse-the-games-own-lighting) |
| Flatten includes and compile through the game's `MyPixelShaders.Create` | The game's cache and device-reset handling; the Linux layer's include handler is broken | [design 5.11](design.md#511-shaders-shipping-and-compiling) |
| Port the mod's wave noise exactly, with an integer lattice split done in double on the CPU | Float noise input loses precision as the timer and planet grow; the split keeps parity under 1 mm | [design 5.4](design.md#54-waves-that-match-the-physics), [M2](milestones/m2-waves.md) |
| Hide the mod's sea by patching its `Draw` by name per session; billboard filter only as a fallback | Saves the mod's CPU work; splashes and bubbles stay | [design 5.2](design.md#52-hiding-the-mods-sea-but-not-its-effects) |
| Fail closed: first error → renderer off for the session, sea back to the mod | The player always has water | [design 5.13](design.md#513-fail-safe-rules) |
| MSAA, volumetric water and non-water textures stay with the mod | Not needed for v1; MSAA is M9 | [design 5.2](design.md#52-hiding-the-mods-sea-but-not-its-effects) |

## Taken while building

| Date | Decision | Why | Where |
|---|---|---|---|
| 2026-12-03 | Per-patch data in a constant-buffer array (b9), not a structured buffer | Simpler with the game's buffer API | [M1](milestones/m1-flat-sea.md) |
| 2026-12-03 | Read the radius as a double by reflection instead of from the API | The API casts it to float: ≈4 mm steps at 60 km | [M2](milestones/m2-waves.md) |
| 2026-12-03 | Anchor patches at the float-rounded direction, and morph between 0.5 and 0.8 of the parent range | Removed the dotted seams; more margin against cracks. Both replaced in M7 (2026-12-05): one anchor for all patches at the camera's float-rounded direction, and the morph window below | [M2](milestones/m2-waves.md) |
| 2026-12-04 | Shore foam measured by the vertical water depth, not the view-ray thickness | Thickness painted whole submerged block faces white | [M4](milestones/m4-transparency.md) |
| 2026-12-04 | **Dropped:** an independent swash (run-up and back-wash) | It made the visible waterline drift from the mod's, which has none | [M4](milestones/m4-transparency.md) |
| 2026-12-04 | **Dropped** (the user's choice): wet sand, both as a band above the waterline and as a second pass looking back 40 s | The band ran ahead of the water; the user chose to remove it | [M4](milestones/m4-transparency.md) |
| 2026-12-04 | Time the pass with the plugin's own D3D11 timestamp queries | The game's profiling block is compiled out of release builds | [M5](milestones/m5-reflections-presets.md) |
| 2026-12-04 | Quality presets drive the costly settings; changing one by hand switches to Custom | One choice for players, full control for testing | [M5](milestones/m5-reflections-presets.md) |
| 2026-12-04 | Refraction is one uniform screen shift from the smooth slope and the surface's own view depth | A shift that varies with the depth behind each pixel made ghost copies of bodies in the water; a depth-aware shift sliced submerged bodies in two. The user confirmed the result | [M5](milestones/m5-reflections-presets.md) |
| 2026-12-04 | Caustics dimmed only by the seabed's own shadow | The surface point's shadow belongs to another sun ray | [M5](milestones/m5-reflections-presets.md) |
| 2026-12-04 | Above or below the surface decided per pixel from the near-plane point, with a per-frame shortcut when the whole frame is on one side | M5 first chose per pixel from the surface tilt, which flipped distant pixels, then per frame, which cannot show the waterline crossing the screen; the near-plane test gives a split screen and lets a passing crest wet only part of it | [M6](milestones/m6-underwater.md) |
| 2026-12-04 | The underwater volume pass runs right after the atmosphere and before clouds and billboards | Haze on underwater paths is attenuated with the scene; the sea is in depth; the mod's bubbles and god rays are not dimmed twice | [M6](milestones/m6-underwater.md) |
| 2026-12-04 | Cancel the mod's underwater fog and sun dimming by rewriting the game's copy each tick, never the mod's values | The mod's look returns the tick after the flag drops; `UseModUnderwaterFog` keeps it on purpose | [M6](milestones/m6-underwater.md) |
| 2026-12-04 | Skip the atmosphere and clouds when every pixel is under water | Air haze on underwater paths made a hard band at the horizon | [M6](milestones/m6-underwater.md) |
| 2026-12-04 | Local lights: the plugin's own light list, forward lighting in the existing passes, single scattering along the straight view ray, an LBuffer copy to split local light from daylight, no new permutations (D1–D6) | The game's light tiles miss lights over deep water; replacing the game's lighting shaders would break on updates | [M7 16.3](milestones/m7-local-lights.md#163-design-decisions) |
| 2026-12-04 | **Dropped:** bending the light path at the surface for the glow | Tried and reverted during step 3's fixes; the glow stays on the straight view ray (D3) | [M7](milestones/m7-local-lights.md) |
| 2026-12-04 | Glow integrated in 4 pieces of equal falloff, with 8 jittered shadow taps per ray | One loss per ray, and later one shadow per ray or per piece, showed visible errors in game | [M7 16.3 D3](milestones/m7-local-lights.md#163-design-decisions) |
| 2026-12-04 | The glow above the water costs ~1 ms with 4 lights on a GTX 1050 Ti, over the 0.3 ms target: **accepted by the user** | `LocalLights` Surface keeps highlights and lit foam for ~0.15 ms | [M7](milestones/m7-local-lights.md#progress-log) |
| 2026-12-04 | **Dropped:** the glow at half resolution in its own pass (`07a4968`, reverted in `3883ad0`) | Grainy inside the beams even after a wider upsample; the user did not like the look | [M7](milestones/m7-local-lights.md#progress-log) |
| 2026-12-04 | Glare and light beams dimmed and tinted on the CPU per flare or beam | They are drawn after the volume pass, so the water never touched them | [M7](milestones/m7-local-lights.md#progress-log) |
| 2026-12-05 | The quadtree splits by the distance to the plain sphere; each vertex morphs between (MeshDetail + 1.8) and 1.9 × MeshDetail patch edges, from the patch edge at the vertex and the distance from the planet centre; odd vertices slide towards the face's centre lines; vertices are built from exact cube coordinates; `MeshDetail` from 2.5 | Replaces the 0.5–0.8 window of M2: a coarse patch had started morphing where it met a finer one, which left slits (flickering white dots). Checked offline over the real node selection | [M7](milestones/m7-local-lights.md#progress-log) |
| 2026-12-13 | **Dropped** (the user's choice): water interaction as height-field waves (iWave with a fitted kernel, pushed by hull pieces, foam by rules; M8 first attempt, branch `dev`) | A height field cannot overturn, throw spray or carry air under; its fixes kept going round its limits (wave-speed cap, mound over fast hulls, painted foam). Next: a small 3D fluid volume per interaction, prototyped first | [interaction-volumes-prototype.md](milestones/interaction-volumes-prototype.md) |
| 2026-12-27 | **Go** (the user's choice, after the prototype's films): hull water becomes M8, cost first; the release becomes M9. The simulation keeps 0.5 m cells, runs half a step per frame, and is drawn as a height patch in the plugin's own sea with a foam map and spray, not as the prototype's ray-marched surface | Coarser cells are cheaper but lose the bow wave and spray; ray marching costs 32 ms; a patch keeps the lighting of M3–M7 | [M8](milestones/m8-hull-water.md#4-design-decisions) |

## Still to decide

- The underwater glow's cost (~2.6 ms over M6 in scene (b)): accept it, or cut glow pieces and shadow taps per ray
  ([M7, still to do](milestones/m7-local-lights.md#still-to-do)).
- The final name, and the manifest values, for the PluginHub release (M9).
- What hull water may cost: 2.6 ms per frame on a GTX 1050 Ti is proposed ([M8, section 2](milestones/m8-hull-water.md#2-the-cost)).
- **The first start compiles for 67 s, and the game stands still meanwhile** (studied 2026-12-27, nothing changed yet). All 12
  pixel shaders compile one after another, though a frame uses one or two: the four `WATER_REFRACTION` ones take about 12.7 s
  each, the others about 2 s. It happens again after every change of a shader or of the game's own; else the game's cache
  (`ShaderCache2`) has them. What could be done:
  - *Compile only the shaders the preset needs, on another thread* (as the dry ones already are): about 13 s, with the mod's
    sea until then.
  - *Ship them compiled*: the game's cache is keyed by the MD5 of the preprocessed source, without any path, and compares the
    whole source. So the plugin can preprocess, look for a shipped file of that name, and `MyShaderCache.Store` it; after a
    game update the name no longer fits and it compiles as today. Stripped and packed, 14 shaders are 265 KB (9.9 MB with the
    debug data the game's compiler adds). To check: that Windows preprocesses to the same text.
  - *Make the slow shader smaller*: the local lights are half of its compile time, the part seen from below a quarter; no other
    piece stands out.
