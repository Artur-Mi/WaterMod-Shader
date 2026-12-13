# M8, part 2: Foam with volume, and bubbles under the water

Status: planned 2026-12-09, revised 2026-12-10 after the hull-push rework of the dynamic waves landed (commits
`c4a7364`, `b3666e4`). Companion to [m8-water-interaction.md](m8-water-interaction.md): these are more M8 steps
(F0–F7), built before M8 step 5 (cost, tuning and closing), which then also covers them.

**Deliverable:** Foam where the water is pushed and breaks: at a hull's bow and along its sides, spreading behind it
as a V, not as a white strip over its whole track. Foam that looks like foam: a lace of rounded holes and filaments with height and relief, thick and
white where it is fresh, thin and see-through where it is old, with milky water under it; seen from below as patches
that block the light. Under the water, clouds of sparkling bubbles that follow whatever plunged in, trail behind
moving hulls and thrusters, burst from explosions, then rise and fade.

**Done when:** the checks of [section 8](#8-verification) pass in game, and with `FoamStyle` Classic and `Bubbles`
off the sea looks as before these steps apart from where the dynamic waves make their foam (F0); with `DynamicWaves`
off too, exactly as in M7.

## Where it stands

Planned 2026-12-09; revised 2026-12-10 for the hull-push rework: step F0 (FD15, FD16: foam from the faces that push
the water, breaking on the waves as shown), the hull wash from the same faces (FD9b). Revised 2026-12-12 with the user
for F0's offline results: the foam moves (a momentum texture per layer, FD15), hull foam is thrown out from the sides,
most at the bow; the air of F3 goes into that texture's `z` (FD7). Step F0 built 2026-12-12; its in-game check is
pending. The look was tried offline first ([tools/foam](../../tools/foam/README.md)):

![Foam prototype](img/m8-foam-look.png)

Top, from the left: the M8 step 1 Rich foam on a fresh foam field (round holes in a flat white sheet); the planned foam
on the same field; the planned foam aged into lace, in clear water. Below: looking straight up at the first field from
3 m under water, M8 step 1 and planned; dense whitewater with a low sun from the left (relief, veins across the
holes). Each panel is 6 m wide. Reference photos: the user's (2026-12-09), a wake edge, aged lace, dense whitewater and
an underwater bubble cloud.

![Bubble plume prototype](img/m8-bubble-plume.png)

A character plunging in at 7 m/s at an angle, seen from the side under water, 0.4, 1.2, 2.5 and 5 s after it entered:
the bubbles follow it down, then rise, spread and fade. The prototype's blocky edges are its coarse grid; the shader
samples the volume smoothly.

## Work plan

Planned 2026-12-09 with the user, who chose: bubble clouds plus single sparkling bubbles near the camera; every
source (things plunging in, moving hulls, thrusters under water, explosions and whitecaps); these steps inside M8; look
first, cost measured and cut by presets afterwards. Do the steps in order, and do not start a step before the user has
reported on the previous one.

### 1. What the player sees when this is done

- **A boat's wake from above:** foam at the bow and in a line along each side, where the hull pushes the water: a
  thick white sheet with lumps that catch the sun on one side and go blue-grey in their shade; the water just under
  its edges is milky turquoise. Behind the hull the two lines spread out as a V where the side crests break, and tear
  into rounded holes, then into a lace of filaments with blobs where they meet and thin veins across the holes, then
  streaks and islands, then nothing. Through the thin parts the water shows. The middle of the track stays clear of
  foam: milky, aerated water right behind the stern that clears over a few seconds. A hull at rest makes no foam; a
  small craft at 30–100 m/s leaves a narrow V.
- **Whitecaps (`FoamStyle` Rich):** the same lace, fresh on the breaking crest, opening up as it lingers behind it.
- **A grid dropped into the sea:** a fresh sheet that opens into lace over its life, instead of a flat grey sheet.
- **From below:** thick foam blocks the bright window as grey patches with glowing thin edges; the holes show the sky.
- **A character jumping in, seen under water:** a cloud of bubbles follows them down, then rises and spreads into a
  column that fades over a few seconds; close to the camera single bubbles glint. From above, the water there turns
  milky, then a fresh foam ring appears where the bubbles come up.
- **A moving ship:** wash under and behind the hull, a bubble trail that rises behind it. **Thrusters firing under
  water:** jets of bubbles along the flame. **An explosion in the water:** a large burst.
- **What stays the mod's:** its own bubbles (breath, damaged blocks, ambient bubbles round the camera), splashes and
  particles. Spray above the water is not part of this.
- With `FoamStyle` Classic and `Bubbles` off, the sea looks exactly as before these steps.

### 2. Facts this plan relies on

1. **Current foam** (`WaterPS.hlsl`): every foam (Rich whitecaps, dynamic foam, shore foam) ends in
   `shaded = lerp(shaded, foamLit, coverage)`, with `foamLit` a flat diffuse white (albedo `ShadingParams.z` = 0.75)
   and `coverage` from `FoamBubbles` (round Worley holes in a sheet, cells 3/m, warp 0.3/m, fine 7/m: `ShoreCell`,
   `ShoreAnchorScale` in `WaterRenderer.cs`). From below it is 0.5 x the same white.
2. **The mod's bubbles** (V3.22): `WaterEffectsComponent.CreateBubble` makes `AnimatedPointBillboard` sprites only for
   a character's breath (`WaterPhysicsComponentCharacter.cs` ~91, ~110), damaged or crushed blocks
   (`WaterPhysicsComponentGrid.cs` ~485, ~522), the `CreateBubble` API, and 128 ambient bubbles round an underwater
   camera. Nothing trails a moving or plunging object.
3. **Thrusters** (`Sandbox.Game/Entities/MyThrust.cs`, 1.210.014): `CurrentStrength` (0..1); `Flames`, a list of
   `MyThrustFlameAnimator.FlameInfo` (`Position`, `Direction` in block space, `Radius`); `GetDamageCapsuleLine(info,
   ref WorldMatrix)` gives the flame as a world line (length from `ThrustLengthRand`, `FlameDamageLengthScale`).
   Read on the game thread only.
4. **Explosions:** `MyExplosions.OnExplosion` (already used by `WaterContacts`): `ExplosionSphere` centre and radius.
5. **The dynamic waves** (M8 D3, D5, D8, after the hull-push rework): state texel `(height, previous height, foam,
   pressure head)`, all four channels used; display texel `(waves, dh/dx, dh/dy, foam)` per cascade at t5–t7, the
   waves `ShownWaves(height, head)` (the head hides the dent it presses, never lifts the water). Contacts in b11:
   `(x, y, r, p)` and `(ax, ay, vz, foam)` per contact, 512 per layer, 16 528 bytes before F0 (F0: a third `float4`,
   24 736 bytes); a hull piece has no dipole
   (`ax, ay` = 0) and pushes by the water it displaces (`p`), boosted by `v / sqrt(g L)` above its own wave speed.
   Compute-stage slots in use: b11, t0, t1, u0 (F0 adds t2, u1). The gnomonic map and its anchor (`DynAxisX/Y`) live in
   `DynamicWaves.cs`.
6. **Free slots:** architecture.md lists t8, t9, t13, t14, t18, t19 and b12 as unused by the water shaders, and the
   flattened shaders of 2026-12-09 (`%APPDATA%\SpaceEngineers\Storage\WaterModShader\Shaders`) declare none of them
   with a literal register. The game's headers also declare slots through macros, which a text search misses: in F1,
   check every permutation's reflected bindings (or compile with a deliberate clash) before taking them.
7. **Where the dynamic foam comes from today:** every hull piece at the waterline emits `0.08 x (horizontal speed - 1)`
   + `0.3 x (|vertical speed relative to the swell| - 0.5)` per second at its centre (`WaterContacts.AddBody`), so a
   hull paints its whole footprint and leaves a white strip as wide as itself; and the step adds `0.5 x (slope -
   0.3)` where the slope of `height + head` is steep (`DynWavesCS.hlsl`), which also counts the edge of a fast hull's
   pressure head, a slope nobody sees. The foam does not move once made (D8).
8. **Formats:** R16_FLOAT can be written as a typed UAV and read as a filtered SRV on D3D11 hardware; typed UAV *loads*
   are not used (the volumes ping-pong between two textures).

### 3. Design decisions

- **FD1. Foam is a lace of rounded polygonal holes, in two sizes.** Each hole is a cell of a jittered 3D lattice
  (cells ~1 m and ~0.3 m) minus a border band of width `w`, cut by a disc of radius `r` (x 0.75–1.25 per cell): round
  corners, blobs where cells meet. As the density falls, `w` shrinks and `r` grows: a sheet with a few small holes,
  then rounded polygons pressing on each other, then filaments; the small layer's borders alone are veins across the
  big holes; a slow noise gathers old foam into meandering streams and breaks it into islands. Domain warp at the
  cell's own scale keeps every border curved. Tried and rejected in the prototype: round holes in a sheet (step 1:
  polka dots), Voronoi borders alone (cracked glass), round holes alone (Swiss cheese: neighbouring holes either leave
  thick webs or nothing).
- **FD2. Evaluated in 3D world space, exactly.** Like the shore foam: the lattice split at the camera (`ShoreCell`
  style anchors), so it works anywhere on the planet without a map. The border distance takes two passes over 27
  cells (Quilez's Voronoi edges; the second centred on the nearest feature's cell), with feature points in the middle
  70 % of their cell: one pass, or the second pass round the point's own cell, left straight seams in the prototype.
  The cells drift slowly along the sea's up axis, so the lace changes over a minute or so. Far away (pixel footprint)
  the small layer goes first, then the big one, leaving the average coverage as today.
- **FD3. Foam has thickness and height.** Opacity `1 - exp(-3.2 T)`: thin lace shows the water through it. Height grows
  with the distance into the foam from the nearest hole edge over ~0.2 m, then levels off (3 cm on old foam, 12 cm on
  fresh), with lumps on top; its gradient is analytic (each branch of the hole test has a closed form: the border's
  normal, or the direction from the cell's feature; the lumps' noise has its own gradient) and tilts the foam normal.
- **FD4. Foam is lit as a thick scattering layer.** Wrapped diffuse (wrap 0.25) on the relief normal x sun shadow,
  sky light x a crevice term (dark near hole edges), a froth texture near the camera (bubble walls bright, middles
  darker). The blue shade comes from the sky light. M7's local lights use the same normal. From below: direct light
  through `exp(-tau)` plus diffuse `(1 - exp(-tau)) / (1 + 0.75 tau)`: thick foam blocks, thin foam glows.
- **FD5. Milky water under fresh foam.** The water body gets a bubble term under fresh foam, strongest just under the
  foam and fading ~15 cm into the holes, tinted by the water over half a metre. Computed from the same lace
  evaluation (no second, parallax-shifted one: looking down it barely moves; reconsider if it looks flat at grazing
  angles).
- **FD6. Freshness.** One foam function takes a density and a freshness: freshness sets the height, the halo and how
  far the sheet has torn. Dynamic foam: from the bubble channel (FD7); until F3, from the density. Whitecaps: the crest
  breaking now is fresh, the lingering one (`FoamPast`) old. Shore foam (Rich only): from its pulse.
- **FD7. A bubble channel in the dynamic waves (2D), in the flow texture.** Air under the surface (m of air per m² of
  sea), per layer in the `z` channel of F0's flow texture (RGBA16F, ping-pong like the state, at t2 / u1; the state's
  `w` holds the hulls' pressure head, and no state channel is free). Whether the foam's flow carries the air too is
  decided in F3's offline step. The remap mode moves it with the state, the display mode writes it to its cascade's slice of
  one `Texture2DArray` of 3 slices (R16_FLOAT) at t8 for the water shaders, adding the inherited layer's where the
  finer cascade has faded, as for the foam. The contacts put it in (their air rate, section 4: plunges, the hull wash
  of FD9b) and breaking slopes (FD16) do; it leaves with a ~3 s time constant, and `AirFoam` (about 0.3, set offline)
  of what leaves turns into foam: foam appears where the bubbles come up, a moment after a plunge, while a hull's
  wash shows mostly as milky water and only a faint, short lace, not a white strip. It gives freshness everywhere the
  cascades reach, and the milky water seen from above beyond the bubble volumes (an assumed exponential profile, mean
  depth 0.7 m). Memory: no new state texture (F0's flow texture has the channel), plus the 0.4 MB array.
- **FD8. Bubble clouds are a 3D density volume, simulated on the GPU.** Two volumes round the camera, 128 x 128 x 64
  texels of 0.2 m (26 x 26 x 13 m) and 0.8 m (102 x 102 x 51 m), on the dynamic waves' map (x, y) and the anchor's up
  (z), each a torus that moves in whole texels like the cascades (D3). One compute step at 30 Hz: rise (0.3 m/s,
  semi-Lagrangian), spread (0.04 m²/s), dissolve (`BubbleLife`, 6 s), removed above the mean surface plus the swell's
  amplitude, plus this step's emitters. Each 8 x 8 x 8 thread group culls the emitter list in shared memory first, so
  a texel tests only the few emitters near it, and writes its brick's maximum to a 16 x 16 x 8 occupancy texture for
  the march. Ping-pong R16_FLOAT, 2 MB per texture. Steps stop when nothing has been emitted for 5 lives (cleared once).
  Rejected: GPU particles alone (no milky cloud, nearly invisible from above); soft spheres drawn per puff
  (unbounded overdraw when the camera is inside a cloud).
- **FD9. Emitters come from the game thread** (`WaterContacts`, published in the `ContactFrame`, nearest first, 256 per
  tick): (a) *plunge air*: an entity or grid cell whose contact crosses the surface downwards faster than 2 m/s gets
  air `k r² v`, released along its path with a 0.6 s time constant, so the trail follows it down; (b) *hull wash*:
  the hull pieces with open faces (FD15) moving faster than 3 m/s emit 0.3–1.5 m under the surface, a little behind
  themselves, by the same face weights as the foam plus the back faces, which weigh most (the water closing in behind
  the stern takes the air down); pieces inside the hull emit nothing; (c)
  *thrusters*: per grid in the water, its `MyThrust` blocks cached (rebuilt with the block count), each firing with its
  flame under the surface emits along `GetDamageCapsuleLine`, by strength and flame radius; (d) *explosions* under or at
  the surface: one big burst; (e) breaking crests and fresh foam: not emitters, they feed FD7 and FD5.
- **FD10. Under water, the volume pass marches the bubbles.** From the near plane to the scene, the surface or the
  volume's edge, one texel per step (at most 48 in the fine volume, then 32 in the coarse one), skipping empty bricks,
  started at a stable per-pixel offset to hide banding. Each sample: density x a rising two-octave clump noise
  (sub-texel structure), extinction ~120 x density x `BubbleAmount`, lit by the sun and sky reaching that depth, with a
  soft self-shadow (the cloud stays bright inside: light diffuses through it). The result joins the pass's blend: the
  cloud's light added, its transmittance on the scene behind, the water's own in-scatter split at the cloud's mean
  distance. Rejected: half resolution (M7's glow at half resolution looked grainy).
- **FD11. Single bubbles near the camera (sparkle).** Within 3 m of the camera, the ray walks a world-fixed grid of
  12 cm cells (3D DDA, at most 30 cells); each cell may hold one bubble of 1–4 mm that rises at its own speed, present
  with a probability from the fine volume's density there. A hit draws a silvery rim and a bright top; drawn at least
  1.5 pixels wide, dimmer when smaller, so it never flickers. Skipped where the fine volume is empty near the camera.
- **FD12. From above, the surface pass marches the bubbles too.** Along the refracted ray, the first 6 m below the
  surface, 10 steps: the cloud's light joins the water body and its extinction dims the seabed. Beyond the volumes, FD7.
- **FD13. Off means as before.** `FoamStyle` Classic keeps M7's crest foam and the M4 shore foam; the new lace replaces
  only the Rich look from M8 step 1 (unreleased). `Bubbles` off: no volumes, no emitters, nothing sampled; the bubble
  channel gets no air, and freshness falls back to the density.
- **FD14. Fail alone.** The bubble volumes, their compute shader, the thruster scan: each catches its own errors and
  switches only itself off for the session (like D15).
- **FD15. Hulls throw foam out from their sides, most at the bow, and the foam moves.** `BuildHull` also records, per
  cell, its open faces: the grid-local directions (±X, ±Y, ±Z) with no occupied cell next to it (a byte per cell,
  built with the cells, so nothing per tick). Each tick, for a waterline piece, take its open faces whose horizontal
  part `n_h` (the world normal less its part along the sea's up) is at least 0.5 long. `across` is the sum of their
  parts across the piece's horizontal direction of motion `u`. The piece's speed term (fact 7) is multiplied by
  `across x (SideFoam (1 - (1 - SideEnd) t) + BowFoam [a face turned forward] + SternFoam [a face turned back])`, with
  t 0 at the bow and 1 at the stern (the grid's box along its motion). Its vertical term is multiplied by
  `Σ |n_h|` over all open faces: a plunging hull squirts water out at its edges. That term takes the piece's vertical
  speed less the swell's rise, over `HullSplash` (1 m/s), without the speed along the swell's slope (F0 fix). The foam is thrown out across the
  motion at `v tan(a)`, a the wake's half-angle `WakeAngle / Froude` (at most 19.47°). It is centred half a cell out
  from the piece, `FoamWidth` x the cell wide; a piece open on both sides (one cell wide) foams at its centre,
  unthrown. A piece inside the hull makes no foam. The foam then moves: each layer has a flow texture (RGBA16F,
  ping-pong, t2 / u1) holding the foam's momentum `m = f u`. Foam and momentum are carried semi-Lagrangian by
  `u = m / max(f, 0.01)` (at most 0.9 texel per step), pushed by the waves (`du/dt = -g grad(height + head)`) and
  slowed over `FlowLife` (3 s); a thrown foam's momentum is put in with it. Carrying `f u` rather than `u` keeps the
  velocity where the foam is: carrying a velocity field lost a 1 m thrown strip's speed within metres. Constants
  (2026-12-12): `SideFoam` 2, `SideEnd` 0.2, `BowFoam` 6, `SternFoam` 2, `WakeAngle` 0.4, `Throw` 1, `FoamWidth` 0.4;
  after the second in-game check, `SideFoam` 0.7, `BowFoam` 2, `SternFoam` 0.7, the bow term only on the hull's front
  quarter and the stern term on its back quarter (fading over 0.15 of the length), `FoamLife` 10 s.
  Bodies (characters, objects) keep their foam at their centre, unthrown, and it moves with the waves.
  *History:* as first written (forward faces weight 1, sides 0.3, nothing thrown), it left a strip as wide as the
  hull. A variant with foam only at the bow corners and side walls was rejected after the user's photos (an LCS, a
  carrier): the foam is thrown out along the sides from the bow wave. The user then asked for the foam to move
  (2026-12-10). The offline 'flow' model first had the side foam grow towards the stern (`SternFoam` 6, `BowFoam` 4);
  the user turned it round on 2026-12-12: "not more toward the stern, more at the bow".
- **FD16. Crests break on the waves as shown.** The breaking slope is taken on `ShownWaves` of the four neighbours
  (the step already loads their whole state), not on `height + head`: the edge of a fast hull's head is no crest.
  `BreakingSlope` and `BreakingFoam` are set offline with the new waves so that the side crests of a boat at 10 m/s,
  a raft at 13 m/s and a small craft at 30 m/s break into a V, and nothing breaks round a hull at rest or riding the
  swell.

### 4. Data, slots and files

| Slot | Contents | Passes |
|---|---|---|
| b8 | grows by the foam constants (`FoamLace`: cell scales, height, opacity; its anchors as 2 more `ShoreCell`-style vectors) and the bubble windows (`BubbleA[2]`, `BubbleB[2]`, `BubbleParams`); size stays different from b9, b10, b11, b12 | surface, volume |
| b12 (compute) | `BubbleSim`: header + 256 emitters x 2 float4 (`(x, y, z, r)` in texels from the window corner; `(air per step, 0, 0, 0)`) | bubble step |
| t0 / u0, u1 (compute) | the volume's state read / the next state, the occupancy | bubble step |
| b11 (compute) | F0: `DynSim` grows by `FlowP` and a third `float4` per contact, `(tx, ty, off, rf)` (the foam's throw, its offset and radius): 10 + 512 x 3 `float4`, 24 736 bytes. F3: a fourth `float4` per contact, `(air rate, 0, 0, 0)` (m of air per second, by the same Gaussian as the foam): 32 928 bytes | dynamic waves |
| t2 / u1 (compute) | F0: the layer's flow texture read / written (step and remap modes): `(mx, my, air [F3], 0)`; F3, display mode: u1 = the cascade's slice of the t8 array | dynamic waves |
| t8 | bubble channel of the 3 cascades (`Texture2DArray`, R16_FLOAT), FD7; never bound while the display mode writes it | surface, volume |
| t9, t13 | bubble volumes, fine and coarse (`Texture3D`, R16_FLOAT) | surface, volume |
| t14, t18 | their occupancy (16 x 16 x 8, max per brick) | surface, volume |

Files:

- New: `ClientPlugin/Shaders/Foam.hlsli` (the lace, its height and gradient, foam lighting above and below),
  `ClientPlugin/Shaders/Bubbles.hlsli` (sampling, the march, the sparkle walk), `ClientPlugin/Shaders/BubblesCS.hlsl`
  (the volume step; mode `BUBBLE_MODE_STEP`, and `BUBBLE_MODE_CLEAR` for a window jump or a restart),
  `ClientPlugin/Render/BubbleVolume.cs` (textures, windows, emitter routing, dispatches, constants, binding),
  `ClientPlugin/Bridge/BubbleSources.cs` (plunge air per entity, hull wash, the thruster cache, explosions).
- Changed: `Shaders/WaterPS.hlsl`, `Shaders/WaterCommon.hlsli`, `Shaders/DynWavesCS.hlsl`, `Shaders/DynamicWaves.hlsli`,
  `Render/DynamicWaves.cs`, `Render/WaterRenderer.cs`, `Render/ShaderSet.cs` (`Files`, the compute permutations),
  `Render/WaterQualitySettings.cs`, `Render/GpuTimer.cs`, `Bridge/WaterContacts.cs`, `Config.cs`,
  `DebugView/WaterDebugDraw.cs`, `tools/compile_shaders.py`, `tools/dynwaves` (`sim.py`, `scenes.py`, `fast.py`: F0
  and F3 are tried there first); docs per step.

### 5. Settings

| Setting | Control | Default | Low / Medium / High / Ultra | Description in the dialog |
|---|---|---|---|---|
| `FoamStyle` | dropdown Classic / Rich | Rich | not driven | "Rich: foam with volume: a lace of holes and filaments that is thick and white when fresh and thins out as it ages, milky water under it, also seen from below. Classic: the flat crest foam of earlier versions." |
| `Bubbles` (Interaction) | checkbox | on | off / on / on / on | "Clouds of bubbles under the water: behind things that plunge in, moving hulls, thrusters firing under water and explosions. They rise and fade, and show from above as milky water. Needs Dynamic waves." |
| `BubbleSparkles` | checkbox | on | off / off / on / on | "Single bubbles glinting close to the camera inside a bubble cloud." |
| `BubbleAmount` | slider 0–3, step 0.05 | 1 | not driven | "How much air things drag under the water: how big and dense the bubble clouds are." |
| `BubbleLife` | slider 2–20 s, step 0.5 | 6 | not driven | "Seconds a bubble cloud takes to fade to about a third." |

- Medium marches only the coarse volume, 24 steps; High and Ultra both, 48 + 32. Low draws one lace layer, Medium and
  up two. These go through `WaterQualitySettings`.
- Debug views (end of `WaterDebugView`): `FoamLace` (`DEBUG_FOAM_LACE 13`: red thickness, green height, blue
  freshness) and `Bubbles` (`DEBUG_BUBBLES 14`: the march's optical depth, coarse volume in blue, fine in green).
- `CostSweep`: `High-NoBubbles`, `High-ClassicFoam` (exists), `Medium` covers the cheap bubble path.

### 6. Steps

Every step ends the same way: `python tools/compile_shaders.py` (all OK), `dotnet build WaterModShader.sln -c Release`
(0 errors), a commit named `M8 step FK: ...`, then ask the user for the in-game check listed, and wait. The hull-push
rework is committed; F0 changes the contacts and the simulation's foam, F1 and F2 `WaterPS.hlsl`, F3 and F4 the
simulation and the contacts again.

**Step F0: foam at the bow and the sides, not over the whole track (the current Rich foam look).**

1. Offline first (`tools/dynwaves`, `wakefoam.py`): `scenes.Hull` records the open faces and throws foam as FD15;
   `sim.py` moves the foam and breaks on the shown waves (FD16). Constants from top-down foam pictures: the raft at 5,
   13 and 30 m/s, the boat at 10 m/s, the jetski at 30 m/s, the frigate at 12 m/s, a hull at rest. Show the user
   before and after, and wait for their OK on the constants.
2. `WaterContacts.cs`: the open faces in `BuildHull` and `GridHull`, the face weights and the throw in `AddGrid`,
   `AddBody`, `HullFoam` (FD15). `DynWavesCS.hlsl`: the third `float4` per contact, the foam's blob and momentum, the
   flow (t2 / u1) in the step and remap modes, the breaking slope on `ShownWaves` (FD16). `DynamicWaves.cs`: the flow
   textures, their binding, `FlowP`, the contacts' third `float4` (b11 24 736 bytes).
3. Docs: m8-water-interaction.md D6 and D8 (where the foam comes from), its log; this file's log.

Check (user, in game): a boat or raft at 5–15 m/s and a small craft at 30+ m/s, from above: foam at the bow and along
the sides, spreading behind as a V; the middle of the track mostly clear; no white strip as wide as the hull. A hull at
rest: no foam. A dropped grid: foam round its edges. A character jumping in: as before.

**Step F1: the lace and its lighting from above (whitecaps and dynamic foam change; Classic does not).**

1. `Foam.hlsli` (new; `ShaderSet.Files`): the lace (FD1, FD2), its thickness, height and analytic gradient (FD3), the
   foam lighting from above (FD4) returning colour and opacity. Constants and two lattice anchors in b8
   (`WaterCommon.hlsli`, `WaterRenderer.WriteGlobals`); check the free slots by flattening (fact 6).
2. `WaterPS.hlsl`: Rich whitecaps, dynamic foam and (Rich only) the shore foam's bubbly part call it, freshness from the
   density (FD6) for now; blend by its opacity; the M7 local lights on its normal. Classic untouched. Debug view
   `FoamLace` (`Config.cs`, `WaterPS.hlsl`).
3. Docs: architecture.md (code map, b8 size), design.md 5.9 ("As built (M8)": the foam lace), this file's log.

Check (user, in game): Rich, storm: whitecaps are lace with rounded holes, fresh on the crests, opening up behind them;
a boat's trail and a dropped grid's foam: a lumpy sheet with sunlit and blue-grey sides, tearing into lace and streaks
as it ages, the water visible through thin parts; no lattice pattern, no straight seams; moving away, no shimmer. Debug
view `FoamLace`. Classic: as before. Cost noted with `GpuTiming` (no target yet).

**Step F2: foam from below, milky water under fresh foam.**

1. `Foam.hlsli` / `WaterPS.hlsl`: the from-below lighting (FD4) in the surface pass's below branch; the halo under fresh
   foam (FD5) in the refraction path's water body.
2. Docs: this file's log.

Check (user, in game): under a wake or whitecaps: foam blocks the bright window as grey patches with glowing edges,
holes show the sky. From above: the water just round fresh foam is lighter turquoise, not round old lace.

**Step F3: the bubble channel in the simulation (freshness, foam where bubbles surface, milky water far away).**

1. Offline first (`tools/dynwaves`): the air channel in `sim.py`, the contacts' air rates in `scenes.py`; set the
   release time and `AirFoam` so that a hull's wash leaves milky water and at most a faint lace behind the stern, and a
   plunge a fresh ring a moment later.
2. `DynWavesCS.hlsl`: the air (FD7) at t2 / u1: put in by the contacts' air rate and by breaking slopes, released with
   ~3 s, `AirFoam` of it into foam; the remap mode moves it; the display mode writes it to the array slice (plus the
   inherited layer's). `DynamicWaves.cs`: the air in the flow texture's `z`, the array texture and a UAV per slice,
   a fourth `float4` per contact (b11 32 928 bytes), t8 binding and unbinding. `WaterContacts.cs`: an air rate per contact (plunge air for bodies; FD9b's face weights for hull pieces).
   `DynamicWaves.hlsli`: `DynamicWavesAt` also returns the air.
3. `WaterPS.hlsl`: freshness from the air; the 2D milky term from above (FD7).
4. Docs: architecture.md (t8; b11's size; the air channel), m8-water-interaction.md section 4 (the air in the flow
   texture, the contact layout), log.

Check (user, in game): jump in: a fresh foam ring a moment after the splash, thick at first, opening into lace; behind a
fast boat the water under the trail is milky right behind the hull and clears over a few seconds, without turning into
a white strip; debug view
`FoamLace` blue shows the freshness. `Bubbles` off: freshness from density as in F2.

**Step F4: bubble emitters on the game thread (visible only with `DebugDraw`).**

1. `BubbleSources.cs` (new): plunge air per entity id (and per grid cell), hull wash from the open faces (FD9b, FD15),
   the thruster cache and flame lines,
   explosions (FD9); called from `WaterContacts.Update`, published in the `ContactFrame`. Settings `Bubbles`,
   `BubbleAmount`, `BubbleLife` (`Config.cs`, preset).
2. `WaterDebugDraw.cs`: emitters as cyan spheres sized by their air.
3. Docs: architecture.md (game-thread table, code map, hand-off list).

Check (user, in game), `DebugDraw` on: a jumping character leaves spheres along its path under water for about a
second; a moving boat, spheres along its bow and sides and most behind its stern, none under the middle of its hull; a thruster fired under water, spheres along its flame;
a warhead in the water, one big sphere. No errors in the log; with `GpuTiming`, the contacts' CPU time stays near
step 2's.

**Step F5: the bubble volumes and the view from under the water.**

1. `BubblesCS.hlsl`, `BubbleVolume.cs` (new; `ShaderSet`, `tools/compile_shaders.py`): FD8; updated in
   `WaterRenderer.Draw` after `DynamicWaves.Update`, timed in `GpuTimer` (`bubbles avg ... ms`).
2. `Bubbles.hlsli` (new), `WaterPS.hlsl` volume pass: the march (FD10). Debug view `Bubbles`. Quality settings for the
   step counts.
3. Docs: architecture.md (frame order, slots t9 t13 t14 t18 b12, fail-safe table), debugging.md (log line, debug view).

Check (user, in game), diving: a character jumping in nearby: a milky, clumpy cloud follows them down, rises and fades
over about `BubbleLife`; a moving boat seen from below: wash and a rising trail; a thruster fired under water: a jet; an
explosion: a burst. The camera inside a cloud: milky, no banding. Swim 30 m away and back: the clouds stay in place.
`Bubbles` off: as after F4.

**Step F6: single bubbles near the camera.**

1. `Bubbles.hlsli`, volume pass: the sparkle walk (FD11), behind `BubbleSparkles`.

Check (user, in game): inside or next to a cloud, single bubbles glint and rise; no flicker when the camera turns
slowly; none outside clouds.

**Step F7: bubbles seen from above.**

1. `WaterPS.hlsl` refraction path: the short march (FD12), the 2D term beyond the volumes.

Check (user, in game): from a boat, a character jumping in shows as milky water spreading under the surface, then the
foam ring; behind a ship the wash shows under the trail; no seam where the volumes end.

Then M8 step 5 measures and tunes all of M8 together, these steps included.

### 7. Rules for the implementation

1. The prototype scripts are the reference for the look's constants (`tools/foam` for the lace and the bubbles,
   `tools/dynwaves` for where foam and air are made); when a constant changes in game, change it there too and log why.
2. Render side (`BubbleVolume`, `WaterRenderer`): no LINQ, allocation or locks per frame. Game side (`BubbleSources`):
   per-entity state in dictionaries keyed by entity id, pruned when entities leave; never touch render objects.
3. A volume texture is never bound as an SRV while the compute step writes it; unbind t8, t9, t13, t14, t18 in
   `UnbindCommon` on both stages.
4. Keep the emitter layout in `BubblesCS.hlsl` equal to `BubbleVolume`'s, and b12's size different from b8–b11.
5. Classic and `Bubbles` off must keep the sea exactly as before apart from F0's foam sources, and with
   `DynamicWaves` off exactly as in M7 (AGENTS rule 9): compare a fixed view after F1.

### 8. Verification

| Scene | Expected |
|---|---|
| Boat at 5–15 m/s and a small craft at 30+ m/s, from above | Foam at the bow and along the sides, spreading as a V; the middle of the track mostly clear (milky after F3); no white strip as wide as the hull |
| Hull at rest, or riding the swell | No foam from it |
| Boat trail from 10–30 m above, sun at 30–60° | Fresh lumpy sheet with lit and shaded sides, tearing into lace, streaks, gone; water visible through thin foam; milky turquoise under fresh edges |
| Storm, `FoamStyle` Rich | Whitecaps as lace, fresh on the crest, opening up behind |
| Dropped grid | Fresh sheet that ages into lace (not a flat grey sheet) |
| Under a wake, looking up | Grey patches blocking the window, bright thin edges, sky through the holes |
| Character jumping in, camera under water nearby | Cloud follows them down, rises, fades; sparkles close by |
| Ship moving, camera under water | Wash under the hull, rising trail behind |
| Thruster firing under water | Bubble jet along the flame |
| Explosion in the water | Large burst, then foam where it surfaces |
| Same scenes from above | Milky water, then fresh foam where bubbles surface |
| `FoamStyle` Classic, `Bubbles` off | The sea before these steps, apart from F0's foam sources; with `DynamicWaves` off too, exactly M7 |
| Device reset | Volumes restart cleanly |

Cost: measured, not targeted (the user chose look first). M8 step 5 logs the foam over `High-ClassicFoam` and the
bubbles over `High-NoBubbles` (above and under water) on the GTX 1050 Ti at 1600×900, then the user decides what the
presets cut.

### 9. Known limitations after these steps

- Bubble clouds exist only within about 50 m of the camera (the coarse volume); farther away only the 2D milky term.
- Bubbles rise straight up: no currents, and the wake's flow does not carry them.
- The foam moves only by its own momentum and the waves' slope (F0): no currents. The lace pattern of F1 is fixed in
  world space and does not move with the foam.
- A hull's foam lines follow its cells' outline: a hull narrower than a cell foams as wide as the cell.
- No spray above the water (a later whitewater milestone).
- The mod's own bubble sprites stay as they are.

## Progress log

- 2026-12-10, F0 offline (`tools/dynwaves/wakefoam.py`, `scenes.py`, `sim.py`): FD15 as first written left a
  hull-wide strip; a shoulder-only variant was rejected with the user's photos; the user asked for the foam to move.
  The 'flow' model (FD15) and breaking on the shown waves (FD16; 0.3 / 0.5 kept: lower thresholds flood the track at
  5 m/s).
- 2026-12-12: the user approved the 'flow' model and its game-side cost (the flow texture at t2 / u1, 5.2 MB; b11
  24 736 bytes), then turned the side foam round: most at the bow, falling to 0.2 of it at the stern (`BowFoam` 6,
  `SternFoam` 2; were the other way round). The offline foam spread is now taken before the carrying, as the shader
  does; a hull piece open on both sides foams unthrown at its centre (offline and in game).
- 2026-12-12, step F0 built: `WaterContacts` (open faces, `HullFoam`, the throw), `DynWavesCS.hlsl` (the third
  contact `float4`, the foam's blob and momentum, the flow in the step and remap modes, breaking on `ShownWaves`),
  `DynamicWaves.cs` (flow textures, binding, `FlowP`). Differs from the offline model in two places: a corner counts
  as bow or stern by a smooth step on its face's forward part (0.2 to 0.5) rather than any part at all, which float
  noise would trip; and t along the hull is taken along the grid's motion, not each piece's. Shader check: all
  permutations OK; build 0 errors. In-game check pending.
- 2026-12-12, F0 in game (user, screenshot, a frigate moving, Wake strength 3): a white sheet all round the hull and
  ahead of the bow, no V. Offline the same frigate at wake strength 3 still makes a V (1 % of the foam from breaking),
  so neither the strength nor breaking explains it; the offline scenes have no swell. Cause, most likely: a hull
  piece's vertical foam took its speed relative to the swell there, which includes the hull's speed times the swell's
  slope (2.4 m/s at 12 m/s on a 0.2 slope): every waterline piece foamed all the time, and the moving foam spread it
  out. Fix: for hull pieces, the vertical speed against the swell's rise only, over 1 m/s (`HullSplash`; offline
  `scenes.HULL_SPLASH`). Build 0 errors. In game (user, screenshot): two arms behind the frigate now, but far too
  thick and wide, and the foam lives too long.
- 2026-12-12, F0 fix: hull foam a third (`SideFoam` 0.7, `BowFoam` 2, `SternFoam` 0.7); the bow and stern terms only
  on the front and back quarters of the hull (a real tapered bow is a staircase of forward faces, each of which took
  the bow term); `FoamLife` default 25 -> 10 s (a saved config keeps its value). Build 0 errors. In-game check
  pending.
