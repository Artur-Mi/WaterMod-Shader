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
| 2026-12-27 | Compiled shaders ship with the plugin, and only the permutations in use are created, beside the game (the user's choice) | The first start compiled all 12 pixel shaders in a row: 67 s, the game standing still; the four refracting ones take 12.7 s each. Played 2026-12-27 without fitting files: the sea after 21 s, the game still for 15 s of it on native Linux (one lock around the compiler there), so the files matter; with them the sea after 2.4 s, no second longer than 1.1 s, a shader ready in about 0.1 s. Named by a hash of our source and the player's own game headers, so an old file is never used. Not done: a smaller slow shader (the local lights are half of its compile time) | [architecture](architecture.md#shaders-and-permutations) |
| 2026-12-27 | The small waves come from an inverse FFT on the GPU (the user's choice): three tiles of 256 × 256, slopes only, with the squares in the mip levels | 30 000 waves for 0.21 ms, against eight sines and two noise layers; roughness that is right at every distance. Moving the water too would part the drawn sea from the one ships float on | [sea-surface](milestones/sea-surface.md) |
| 2026-12-27 | The sea mirrors sky and skybox at the strength one sees them, not at that of the game's sky maps; sun and lamps glitter on the waves by the same law | The maps hold the air 2.4 times too dark and the skybox 12 times too bright. The air comes from a map of our own, made with the game's atmosphere shader: correcting the game's maps was tried and left blue patches, and inside a ship they hold walls, not sky | [sea-surface](milestones/sea-surface.md) |
| 2026-12-27 | **Dropped:** the dark line drawn where the waterline crosses the view (M6's meniscus) | The user saw it as a black line, on a window and when the head goes under | [sea-surface](milestones/sea-surface.md) |
| 2026-12-27 | Open boats are dry inside: the sea is poured over the blocks' real shapes, not only by the airtight rules | No rail, half panel or slope is airtight for the game, and boats are made of them | [M8, D14b](milestones/m8-hull-water.md) |
| 2026-12-27 | The water a ship throws up is drawn low; only spray and foam fly (the user's rule) | A height patch makes a hill of sea out of a thin sheet | [M8, D14c](milestones/m8-hull-water.md) |
| 2026-12-27 | Foam at the bow comes from how hard the hull pushes the water aside, not only from how fast the water is | A slim boat at 9 m/s moves its water at under 3 m/s: by Ihmsen's potentials it made no foam at all | [M8, D14d](milestones/m8-hull-water.md) |
| 2026-12-27 | The mod's wake foam is left out at the ship that has foam of its own (the user's choice), and stays on all others | Two foams on top of each other; only one ship at a time is simulated | [M8, D14e](milestones/m8-hull-water.md) |
| 2026-12-28 | The sea looks for ships and shores in a small copy of what stands above the water, with mip levels, not step by step in the whole picture; every preset from Medium up has it | A smeared image is one look into a small copy; leaves gave dots, and most of the 4 to 7 fps went for water that mirrors only sky | [sea-surface](milestones/sea-surface.md#the-mirror-in-a-small-copy-2026-12-28) |
| 2026-12-28 | The sea is drawn in two steps, the mesh first and then its light once per pixel, in rectangles whose shaders have only the code they need | In one step the card lit many pixels two to four times (thin triangles far off), and code that never ran, for ships, lamps and debug views, cost half of the time. Offline a third of the cost, the same picture. Dropped on the way: other ways to look up the noise (slower or no gain) | [sea-surface](milestones/sea-surface.md#the-sea-itself-cheaper-2026-12-28) |
| 2026-12-28 | The noise of the light on the seabed is a texture that repeats every 16 cells, no longer worked out for each pixel | It cost up to 1.5 ms in the shallows. It is other noise, so the lines lie elsewhere than before; they look the same | [sea-surface](milestones/sea-surface.md#the-sea-itself-cheaper-2026-12-28) |
| 2026-12-28 | The drawn triangle says which side of the sea is seen; the exact waves only over 10 m away, and only when clear | The mesh lies a few centimetres off the exact waves: with the eye between the two, the underside was lit as seen from the air | [sea-surface](milestones/sea-surface.md#the-eye-at-the-surface-2026-12-28) |
| 2026-12-28 | Shore foam goes by the depth at the wave itself when the view passes a long way through the water; else, as since M4, by the depth at the point behind | Looking level, the point behind is a far shore: its foam was a white line on the nearest wave | [sea-surface](milestones/sea-surface.md#the-white-line-at-eye-level-2026-12-28) |
| 2026-12-28 | Water that bursts into a room is a surface in a volume of distances, marched per pixel, not a height patch as at the bow | A jet out of a hole has air under it, water climbs walls and crates and falls back. The volume is small (one room), so the march costs 1 to 3 ms | [M8, D22](milestones/m8-hull-water.md#4-design-decisions) |
| 2026-12-28 | How much water is in a flooding room is always the level's sum; the simulation only shows it | One rule for all rooms, presets and ship sizes; the simulation can stop at any moment without a jump, and may fail alone | [M8, D22](milestones/m8-hull-water.md#4-design-decisions) |
| 2026-12-28 | Glass: the game's own panes drawn once more, depth only, to know where they are; the water before them goes into the game's sum of glass, before that goes into the picture | Its real shapes, for every block, and no guess which walls of a room are windows. The other way, brightening the water behind a pane beforehand, would make bright edges wherever the two are a pixel apart | [M8, D23](milestones/m8-hull-water.md#4-design-decisions) |
| 2026-12-28 | A flooded room's water glows by the light in that room: the sun's share from 128 fixed points in it, looked up once a pass in the vertex shader, and the game's near sky map | Nothing for each pixel, no steps or noise, and it works in the shader for the water before glass, which has no shadow maps. Looking along each view instead: 8 to 16 looks a pixel, 1 to 2 fps | [M8, D24](milestones/m8-hull-water.md#4-design-decisions) |
| 2026-12-29 | The shade in the water is a small map of its own (8 × 8 pixels to a texel, up to 24 looks each), not looks at the shadow map in the sea's own shader | Few looks at fixed places draw a ship's outline once each; many, or spread at random for each pixel, cost 4 to 6 ms more in a hill's shade (GTX 1050 Ti) | [sea-surface](milestones/sea-surface.md#one-shadow-of-a-ship-2026-12-29) |

## Still to decide

- The underwater glow's cost (~2.6 ms over M6 in scene (b)): accept it, or cut glow pieces and shadow taps per ray
  ([M7, still to do](milestones/m7-local-lights.md#still-to-do)).
- The final name, and the manifest values, for the PluginHub release (M9).
- What hull water may cost: 2.6 ms per frame on a GTX 1050 Ti is proposed ([M8, section 2](milestones/m8-hull-water.md#2-the-cost)).
- Whether compiled shaders with the game's own shader functions in them may be published (M9): see [M9](milestones/m9-release.md).
