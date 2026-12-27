# Known issues

What is accepted as it is, what is still to do, and what was built but never checked in game. Collected from the
milestone logs on 2026-12-05. When an item is fixed or checked, remove it here and log it in its milestone.

## Known limitations accepted for v1

(Section 11 of the old PLAN.md.)

- The sea surface shows inside boat hulls below the waterline (the mod has the same issue). Watertight rooms are
  dry since [M8 step 4](milestones/m8-hull-water.md#progress-log) (tested in the game with one room); open boats stay as they are.
- Particles under the sea are hidden when seen from above, because the sea now has depth. Physically right; tunable
  later.
- Ship, station and character lights light the sea since M7, with the limits in
  [M7 section 16.9](milestones/m7-local-lights.md#169-known-limitations-after-m7) (at most 32 nearest lights, single
  scattering, straight light paths). The glow of lights in the water (`LocalLights` Full) costs about 1 ms on a GTX
  1050 Ti at 1600×900 with 4 lights in view, over the 0.3 ms target; accepted by the user (2026-12-04). `LocalLights`
  Surface keeps the highlights and lit foam for about 0.15 ms.
- The sea doesn't appear in the environment-probe reflections on ship hulls.
- Beyond the shadow cascades' range the sea is unshadowed, the same as terrain.
- MSAA: with MSAA on, every planet stays with the mod's renderer (M9 may add an MSAA path).
- Volumetric water and non-water textures (lava, cheese, ...) stay with the mod's renderer.

## Open TODOs

- **The sea's surface itself needs work** (the user, 2026-12-27, after M8's hull water; not planned yet). In the pictures of the
  scene `bowwave` the open water by day is flat and one-coloured: hardly a ripple, glint or reflection to be seen from 7 m
  up. The user found the prototype's calm sea better looking: start from its ripples (`tools/fluidbox/Shaders/Look.hlsl`).
- **Particles and billboards under water are not dimmed** (M6, candidate for M9). Ground and dust particles (for
  example the debris kicked up when walking on the seabed) are drawn after the volume pass and keep their full
  brightness and colour. Options: run the volume pass after particles (it would then also dim the mod's bubbles and god
  rays, which are meant to stay), or tint and darken GPU and billboard particles under water with a patch on their
  shading. Glare and light beams are already handled (M7).
- **M7 is not closed** ([still to do](milestones/m7-local-lights.md#still-to-do)): cost sweep (c) in daylight with no
  lights; a decision on the underwater glow's cost (~2.6 ms over M6); the auto-exposure question below.
- **Shore foam look**: the user meant to iterate more on it (M4).
- **Cost over budget** for Medium, High and Ultra ([performance.md](performance.md)).
- **Watch item from M1**: the G-buffer SRV slots are reset before the atmosphere pass, which rebinds them. No visible
  problem so far.
- **PluginHub manifest** values are still the template's `TODO`s (M9).

## Not yet verified in game

Built, but the user has not reported on these yet. Check them, then log the result in the milestone and remove the
line here.

- **M1:** the 30-minute soak with no exceptions.
- **M2:** smooth wave motion at low frame rates; waves freezing on pause; a small grid floating on the drawn surface.
- **M3:** cliff and ship shadows on open water; the sunset reflecting; crest foam darkening in shadow.
- **M4:** caustics vanishing in shadow.
- **M5:** ships and cliffs reflecting on calm water and fading at the screen edges and on misses; backlit crests
  glowing at sunset; presets switching live from the settings dialog (the sweep switches live); no cracks from the
  indexed mesh.
- **M6:** the split screen and the meniscus at the waterline; the mod's fog cancelled and `UseModUnderwaterFog`
  bringing it back; the deep-water look and the colour options (`UnderwaterColor`, `DarkDepth`); the cost above water
  and at the waterline. (The user confirmed Snell's window and the fade; M7 measured the volume pass under water at
  night: 0.69 ms.)
- **M7:** does the game's auto exposure lift the black deep sea back to navy when diving deep in daytime? (Report
  only.)
