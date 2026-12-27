# Debugging

Where to look when the sea looks wrong, is missing, or costs too much.

## The log

`%APPDATA%\SpaceEngineers\SpaceEngineers_*.log`; the plugin's lines start with `[WaterModShader]`. Useful lines:

| Line | Means |
|---|---|
| `Initialized (Enabled ..., assets ...)` | The plugin loaded; `assets none` means Pulsar gave no asset folder and the embedded shaders are used |
| `Shader N (macros) ready in N ms; so far A from the game's cache, B shipped, C compiled` | How each shader was found. C is 0 unless the shipped files do not fit |
| `Sea renderer: drawing; handled 1 of 1` (and other states) | Which planets the plugin draws; logged on every change |
| `Camera above the water` / `under the water` / `at the waterline` | Each crossing of the surface (M6) |
| `GPU WaterSurface: avg ... ms, max ... ms ...` | `GpuTiming`, every 5 s |
| `Local lights: N near the sea, M used (...)` | M7 light list, every 5 s while `DebugView` is `LocalLights` or `GpuTiming` is on |
| `Constant buffer sizes: b8 ..., b9 ..., b10 ...` | Once per session (M7) |
| `ERROR: Water renderer failed; switched off for this session, the mod's sea is restored` | The fail-safe fired: the exception follows on the same line |
| `ERROR: Update failed; plugin off until restart` | The game-thread side failed |

A missing member of the mod (renamed field, new mod version) is logged once, by name, when the session loads.

## Debug settings

In the plugin's config dialog, group "Debug":

| Setting | What it does |
|---|---|
| `DebugView` | Shows one term of the shading instead of the final colour (below) |
| `GpuTiming` | Times the sea passes with GPU timestamps and logs a 5 s average and max |
| `HullWaterProbe` | M8: runs the hull water simulation with a made-up boat and draws nothing. With `GpuTiming` on, the log gets `GPU HullWater: ...` every 5 s: both halves of a step, the whole step, and how much water is alive. The first start compiles for a while |
| `CostSweep` | With `GpuTiming` on and the camera still: steps through the presets and High with one feature off, logs each, then turns itself off. Never changes the saved settings |
| `DebugDraw` | Cyan grid on each water sphere at its radius, red markers at the mod's own surface points, yellow links between |
| `ParityProbe` | Every 5 s logs the error of the GPU wave function against the mod's (see [testing.md](testing.md#parity-probe)) |

## Debug views

`DebugView` values, in enum order (the shader's `DEBUG_*` defines use the same numbers):

| View | Shows |
|---|---|
| `None` | The final colour |
| `LightingOnly` | The sun's direct light without the sky reflection, the light in the water body or the glow |
| `ShadowTerm` | The sun's shadow on the surface (white = lit) |
| `Normals` | The surface normal, `n × 0.5 + 0.5` |
| `Gloss` | The gloss from the slope variance |
| `FoamMask` | The crest foam amount; unlit by design |
| `Thickness` | Water thickness behind the surface: red up to 2 m, green up to 10 m, blue up to 50 m |
| `Refraction` | Red = the refracted sample was rejected, green = size of the offset |
| `Caustics` | The caustic pattern on the seabed |
| `Reflections` | Red = SSR confidence, green tint = hit, blue = miss, purple = SSR off |
| `Underwater` | Volume pass: red = near point under water, green = light left after the view path, blue = ray ends at the surface, yellow = caustics, white = meniscus. Surface from below: red = Fresnel, green = scene-copy weight, blue = 1 |
| `LocalLights` | Only the light the ship, station and character lights add, in each pass |
| `HullWater` | M8 step 3: runs the hull water simulation around the ship it picked (the fastest, widest, nearest one that touches the sea within 200 m; one at rest too) and shows where it has the hull. Red = ship in the simulation: must be hidden by the real one everywhere. Yellow = within 0.5 m of it: must touch the ship all round. Green = the box, a stripe per metre. Magenta = the simulation's swell is off the drawn one. Grey = outside the box. White lines = the hull's outline, layer by layer, drawn by the game thread. No water of the simulation is drawn. Needs no `Refraction` |

Views from `Thickness` on show purple when the refraction shader is not in use (Refraction off, or the camera below
the surface); `Underwater` and `HullWater` are the exceptions.

## Shader problems

- A compile error in game: the line numbers refer to the flattened file in
  `%APPDATA%\SpaceEngineers\Storage\WaterModShader\Shaders\*.flat.hlsl`. Reproduce it offline with
  `python tools/compile_shaders.py`.
- The game loads the shaders from `ClientPlugin/Shaders` in this repository. They are flattened and compiled once per
  game run (`ShaderSet`), so a change takes effect at the next game start; a trial edit left in place is what
  the game runs.

## Symptoms seen before, and their cause

| Symptom | Cause | Milestone |
|---|---|---|
| Faint dotted lines along patch edges | Patches anchored at the exact centre direction while the shader offsets from the float-rounded one | M2 |
| Bright bands at shadow cascade borders | Shadow result not `saturate`d (`SampleShadow` returns up to 2 with cascade blend) | M3 |
| Refraction or caustic debug views always purple | The refraction pixel shader not selected (variant picked by shadow only) | M4 |
| Caustics jumping when the camera moves | A camera-anchored noise offset scaled without its own lattice cell | M4 |
| Whole submerged block faces painted white by shore foam | Shore foam measured by view-ray thickness instead of vertical depth | M4 |
| Ghost copies of characters and blocks standing in the water | Refraction shift varying with the depth behind each pixel | M5 |
| A second, offset shadow without caustics on the seabed | Caustics dimmed by the shadow at the surface point as well as the seabed's own | M5 |
| Lighting and caustics vanishing "like a wave" near the water | The camera really dipping under passing crests; the mod switches to underwater mode | M5, M6 |
| A black band at eye level, camera close to the water | The beach's soft edge fades out crests above the eye: no seabed behind them, only sky | M8 |
| A hard band at the horizon under water | Air haze applied to underwater paths | M6 |
| Long beams green and too bright on one side, blue and dark on the other | One water loss per light for the whole ray | M7 |
| Dark ghost bands, then stacked hard slabs, in shadowed beams | Spot shadow taken once per ray, then once per piece | M7 |
| A bright hard-edged disc around the headlamp's spot under water | Local-light water path weighted without the reflector mask and N·L | M7 |

The fix for each is in the milestone's progress log.

## When the cost is high

See [performance.md](performance.md): measure with `GpuTiming` and `CostSweep` before and after, camera still, and
compare against a run of the same settings (noise was up to 0.7 ms per run in M7).
