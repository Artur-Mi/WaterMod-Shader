# M8: Water interaction: wakes, splashes and foam

Status: planned 2026-12-08.

**Deliverable:** The sea reacts to what touches it. Moving hulls push up a bow wave and leave a V-shaped wake with a
foam trail behind them, which curves when they turn. Anything that falls into the water or climbs out of it sends out
rings. Explosions at the surface leave a crater, rings and foam. All of this shows from above and from under the
water, in Snell's window. Whitecaps get richer: more of them, bubbly, lingering after the crest, and visible from below.

**Done when:** the checks in [section 8](#8-verification) pass in game, the dynamic waves stay within the cost targets
there, and with `DynamicWaves` off and `FoamStyle` Classic the sea looks exactly as in M7.

## Where it stands

Planned 2026-12-08. Steps 1–4 are built, each with the user's in-game report in the [progress log](#progress-log),
followed by fixes to range, contacts, drawing and how hulls push the water (the hull-push rework and the fast-hull fix
looked good in game, 2026-12-10). Next: the foam and bubble steps F0–F7 in
[m8-foam-bubbles.md](m8-foam-bubbles.md), then step 5 (cost, tuning and closing). The exact edits for steps 1–4 are in
[m8-edits.md](m8-edits.md).

## Work plan

Planned 2026-12-08. Every edit is given
literally in [m8-edits.md](m8-edits.md), and every step ends with a compile check, a commit and an in-game check by the
user. Do the steps in order, and do not start a step before the user has reported on the previous one.

### 1. What the player sees when M8 is done

- **A boat at speed** (a 20 m hull at 10 m/s): a bow wave rises ahead of the hull and falls away along its sides; behind
  it a wedge of curved crests spreads out, like the classic view of a ship's wake from above. A white, bubbly trail as
  wide as the hull stays behind it and fades over about 25 s. A turning boat leaves a curved wake and trail. A boat at
  rest makes nothing; one bobbing in the swell makes nothing either (it moves with the water).
- **A character jumping in**: a crater, then rings spreading out, longer waves leading and short ripples inside, like a
  stone dropped in a pond, and a ring of foam. Swimming leaves a small wake. Climbing out lifts the water and sends out
  smaller rings.
- **A grid or cargo dropped in, or lifted out by a crane**: a bigger crater and rings, scaled with its size and speed.
- **An explosion at the surface**: a crater, strong rings and a patch of foam.
- **Under water**: the rings and wakes move across the surface overhead and bend Snell's window; foam shows as pale
  patches that block the window. With the camera at the waterline, a passing wake lifts the waterline on the screen.
- **Whitecaps (`FoamStyle` Rich)**: in rough weather more crests break; the foam is bubbly (the shore foam's texture)
  instead of flat white, and patches linger a few seconds after the crest has passed. Seen from below too.
- **Range**: the waves are simulated around the point on the sea below the camera: fine ripples within about 20 m of
  it, the ship-scale waves within about 300 m, fading out beyond. Far wakes and splashes are not shown.
- **What stays the mod's**: buoyancy and physics, splash particles and sprites, bubbles, sounds. The mod's flat foam
  sprites behind moving grids are hidden while the plugin draws the wakes (`HideModWakes`).
- With `DynamicWaves` off and `FoamStyle` Classic, the sea looks exactly as in M7.

### 2. Facts this plan relies on

Sources: the decompiled game (se-dev-game-code, 1.210.014), the game's `Content/Shaders`, and the Water Mod V3.22
(se-dev-mod, `Data/Scripts/Water/Water`).

1. **The mod's own effects don't move the sea.** The mod has no dynamic surface: its surface is swell + tide only
   (`WaterComponent.GetClosestSurfacePointFromNormalLocal`, design 5.4). Its interaction effects are sprites and
   particles: wakes are `AnimatedBillboard`s with material `JFoam`, added as persistent billboards in their
   constructor, moved by the block's horizontal velocity and faded from `WakeColor` (0.6, 0.6, 0.6, 0.3) over 60 ticks,
   for blocks within one grid size of the surface moving faster than 10 m/s (`Components/WaterPhysicsComponentGrid.cs`
   ~488–512, `Creatures/AnimatedBillboard.cs`). Splashes are `Splash` (`JSplash` sprites on the surface),
   `SimulatedSplash` (`JPhysicalSplash`) and the `WaterSplashSmall` particle effect, made by characters, floating
   objects, bags and grids. Explosions are hooked in `SessionComponents/WaterEffectsComponent.cs` (`WaterBlast`).
2. **The mod's surface and how it moves**, as the CPU computes it for the contacts: height `R + A noise(p) + tide`,
   with `p = (n R + WaveTimer) k`, `k = WaveScale x 0.01`, `A = WaveHeight x weather`, and `WaveTimer` advancing by
   `WaveSpeed` per simulation tick (design 5.1, 5.4). So the surface rises at `A k (gx + gy + gz) x WaveSpeed x
   ticks/s` (the timer moves `p` along (1, 1, 1)) and its slope along the surface is `A k g` projected on the tangent
   plane (`g` = the noise gradient from `WaveNoiseMirror.NoiseGrad`).
3. **Finding what touches the sea.** `MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref BoundingSphereD,
   List<MyEntity>, MyEntityQueryType)` returns top-most entities only (a seated character is a child of its cockpit);
   `MyEntityQueryType.Dynamic` gives moving grids, characters, floating objects, bags, meteors and missiles
   (`Sandbox.Game/Entities/MyGamePruningStructure.cs:307`).
4. **Grids.** `MyCubeGrid.IsStatic`, `Physics` (`MyGridPhysics`, null for projections), `BlocksCount`, `GridSize`,
   `Min`, `Max`, `GetBlocks()` (a `HashSet<MySlimBlock>`, each with `Min` and `Max` block positions); a block position
   `p` is at `p x GridSize` in grid space. `MyPhysicsComponentBase.GetVelocityAtPoint(Vector3D)` gives the velocity
   including rotation.
5. **Explosions.** `MyExplosions.OnExplosion` is a static event (`OnExplosionDel(ref MyExplosionInfo)`), raised from
   `MyExplosions.UpdateBeforeSimulation` on the game thread; `ExplosionSphere` holds the centre and radius. The mod also
   handles it and changes the info; the plugin only reads it.
6. **Compute shaders.** `MyComputeShaders.Create(file, macros)` compiles `cs_5_0` with entry `__compute_shader`
   (`MyShaderCompiler.cs:449`). Its `Id` converts to a SharpDX `ComputeShader`, which is null if compiling failed.
   `rc.ComputeShader.Set`, `SetSrv`, `SetUav`, `rc.Dispatch`; the game's own example is
   `MyLightsRendering` (~line 290). The stage caches hold constant buffers b0–b7 only (`MyCommonStage`), so b11 is set
   on `rc.DeviceContext.ComputeShader` directly, as b8–b10 are on the other stages.
7. **Persistent textures.** `MyManagers.RwTextures.CreateUav(name, width, height, format)` returns an `IUavTexture`
   (SRV, RTV and UAV). The manager recreates the resource after a device reset (`OnDeviceInit`): the object stays, its
   `Resource` changes, and the contents are lost. `rc.ClearRtv(IRtvBindable, RawColor4)` clears it.
8. **Free slots.** The stage caches hold t0–t31 (`MyCommonStage.m_srvs[32]`). Flattening every permutation shows the
   water shaders declare t0–t4 and t12 (`GBuffer.hlsli`, volume pass), t20–t31, b4, b8–b10, s0–s5 and s15; t5–t7 and
   b11 are free. s3 is the game's `TextureSampler` (`MySamplerStateManager.Texture`): wrap addressing, linear or
   anisotropic by the user's setting; `SampleLevel` at mip 0 filters it bilinearly. The game binds the standard samplers
   on the vertex stage too (`MyBillboardRenderer.cs:728`).
9. **Formats.** R32G32B32A32_FLOAT (the state) and R16G16B16A16_FLOAT (the display) can be loaded as SRVs and stored as
   typed UAVs on all D3D11 hardware; the display format is also filterable.

Every game member above was compile-checked on 2026-12-08 against the publicized assemblies of game 1.210.014, through
the five pre-written files and a probe build of the edits of all four steps.

### 3. Design decisions

The numbers were checked with a numpy prototype of the exact shader maths, kept in
[tools/dynwaves/](../../tools/dynwaves/README.md).

![Prototype pictures](img/m8-prototype.png)

Top, from the left: the plain wave equation (rejected, D2; height in colour, foam in white): one smooth V; then the
fitted kernel, lit by a low sun with the foam in white: a 20 m boat at 10 m/s on the 1 m cascade, the same boat turning,
a 60 m ship at 12 m/s on the 4 m cascade. Below: a character falling in at 6 m/s on the 0.25 m cascade, after 0.3, 1, 2
and 4 s (shown 4 times larger, with a stronger vertical push than the final 0.7). The pictures span 256 texels.

- **D1. Simulate the waves; don't paint them.** A small height-field simulation around the camera on the GPU, pushed by
  the objects, rather than analytic rings and wake patterns evaluated per pixel. An analytic wake (a Kelvin pattern)
  only exists for a straight track: a turning boat would swing its whole wake round like a wiper, and the per-pixel cost
  grows with every object. In the simulation the wake stays where the hull was; the prototype's turning boat leaves a
  curved wake and trail.
- **D2. Deep-water dispersion from a fitted 13 x 13 kernel**, in the manner of Tessendorf's iWave (2004): the height's
  acceleration is `-g` times a convolution approximating the vertical derivative `|k|`, so long waves run faster than
  short ones (`w^2 = g |k|`). The plain wave equation was tried first in the prototype and rejected: a single wave speed
  gives a smooth "sonic boom" V with one crest, and a hull moving near that speed piles up a crest over a metre high.
  With the kernel, a boat leaves the curved crests of a real wake and a splash several rings with ripples inside.
  The kernel's 22 weights were fitted by least squares for this grid (`tools/dynwaves/kernel_fit.py`): its symbol is
  `|k|` within ±7 % for wavelengths of 3 to 16 texels in every direction, never negative, and the weights sum to 0; at
  60 Hz the step is stable with a margin of over 100. Waves longer than 16 texels run slower than real (accepted: the
  next coarser cascade carries those lengths).
  *Found with the hull push rework (M8 fix):* for long waves the kernel acts like water about 3 texels deep, so no
  wave runs faster than 5.48 m/s x sqrt(texel): 2.7 / 5.5 / 11 m/s on the 0.25 / 1 / 4 m cascades. A source moving near
  that speed piles up a resonant crest; faster, it makes the smooth Mach V again. The bands and the band guard of D5
  keep the pushes out of that range. The step's damping was also a spring: the iWave form `(h (2 - a) - hp) / (1 + a)`
  means `hn - 2h + hp = -a (hn + h)`, a restoring force of about 2a/dt² on every height, so at the 1 m cascade's damping
  (0.15/s) every wave longer than about 4 m swung with one ~1.4 s period (32 m waves: 1.44 s against 4.53 s in deep
  water), which squeezed any wake into a strip behind the hull. Now `hn = (2h - (1 - a) hp - ...) / (1 + a)`, a =
  damping x dt: the height decays as e^(-damping t) and nothing else changes.
- **D3. Three cascades, each on a torus around the camera.** 256 x 256 texels of 0.25 m, 1 m and 4 m (windows of 64 m,
  256 m and 1024 m). The texels are fixed in the world on a map of the sea: the gnomonic projection onto the plane
  tangent at an anchor point. Each window is centred on whole texels near the camera's foot point and moves in whole
  texels; storage wraps round (texel `w` lives at `w & 255`), and texels that wrap to the other side are read as 0. So
  nothing is resampled while the camera moves. The anchor moves to the foot point when it gets 2 km away, with one
  remap pass per cascade. The torus logic was checked against a 512 x 512 fixed grid: after several window moves the
  heights inside the window match to 5e-7 m. The outer 16 texels are a sponge that damps waves before they can wrap;
  the shaders fade a cascade out between 80 and 104 texels from its window centre.
  *Changed after the step 3 check (range):* each contact also pushes an inherited layer in every coarser cascade (a
  copy at least 2.5 texels wide that moves the same water), and a cascade's display adds that layer only where the next
  finer cascade has faded out. Waves then carry on past a window's edge: a character's rings past 26 m, a boat's wake
  past 104 m, out to about 400 m. Five simulations instead of three.
- **D4. A compute shader with shared-memory tiles** (`DynWavesCS.hlsl`): each 16 x 16 tile loads its heights and a
  6-texel apron once, then the 137-tap kernel reads shared memory. The contacts go in a constant buffer and each tile
  culls them itself, so there is no splat pass and no blend state. One shader in three modes (step, display, remap).
- **D5. What pushes the water.** Each contact is a disc of radius `r` crossing the surface with weight `s` (1 at the
  surface, 0 at 1.5 `r` above or below it). Horizontal motion `u` pushes as a dipole, `u . q e^(-2 q^2)` with
  `q = offset / r`: water piles up ahead and drops behind. Vertical motion relative to the swell surface `w` pushes as a
  ring-balanced bump, `0.7 w |w| / r (1 - 2 q^2) e^(-2 q^2)`, which moves no net water: falling in makes a crater and a
  ring, climbing out lifts the water. A hull riding the swell, or at rest, pushes nothing. Strengths from the prototype:
  a 20 m boat at 10 m/s makes a wake of about 0.4 m, a 60 m ship at 12 m/s about 1 m, a character falling in at 6 m/s
  a 0.3 m crater and rings of about 0.2 m after a second (`tools/dynwaves/scenes.py`). As tuned after the step 3
  check: `VerticalPush` 2.1, cascade 0 damping 0.05/s, character radius 1 m; at 8 m/s rings of about 0.5 m at 2 m and
  0.17 m at 5 m (`tools/dynwaves`). Heights are clamped to ±2.5 m.
  *Changed with the hull push rework (M8 fix):* the weight `s` is folded into the pushes on the CPU, and hulls no
  longer push as dipoles. A hull's piece reports the water it displaces (D6), pressed into the sea as a pressure head
  `P` (m of water: the linear free-surface condition with surface pressure): the kernel acts on `h + P`, and the
  shaders draw `h + P`, so a hull at rest leaves flat water and its dent stays hidden under it. Each contact's pressure
  is a Gaussian `p e^(-2 d²/r²)`, `p = Displaced x PressurePush (0.5) x WakeStrength / (π r² / 2)`, minus the same
  volume spread over `R² = r² + (9 dx)²` (`DYN_BAND`, zero net volume): a cascade only gets the waves it runs well, and
  the longer band goes to the coarser cascades (D7). A band in a coarser cascade is multiplied by
  `1 - 0.6 exp(-((v / (5.48 sqrt(dx)) - 1) / 0.2)²)`, v the horizontal speed (`BandGuard`): it kills the resonance of
  D2 (a frigate at 12 m/s on the 4 m cascade). Damping is 0.05/s on all five layers (was 0.05, 0.15, 0.05, 0.06, 0.05)
  with the damping form of D2. The cap of ±2.5 m and the sponge apply to `h + P`. Offline before -> after
  (`tools/dynwaves/scenes.py all`): a 10 x 7.5 m raft with 1.25 m draft at 5 m/s, wake 0.16/-0.17 -> 1.07/-0.54 m and
  bow 0.15 -> 0.77 m; the raft at 20 m/s 0.40/-0.42 m (a strip under the foam) -> 0.21/-0.37 m as a narrow V, bow 0.09
  -> 0.55 m; a 20 m boat at 10 m/s 0.38/-0.36 -> 0.36/-0.54 m, bow 0.17 -> 0.67 m, a clean V; an 80 m frigate with 5 m
  draft at 12 m/s 0.13/-0.14 -> 1.07/-1.40 m, bow 0.14 -> 1.12 m; the frigate dropped at 20 m/s, ring at 50 m 0.28 ->
  1.43 m after 3 s; a character falling in at 8 m/s about unchanged (0.34 -> 0.46 m at 2 m after 2 s).
  *Changed after the first in-game check of the rework (fast hulls, M8 fix):* a hull faster than about `sqrt(g L)`
  outruns the dent it presses, so drawing `h + P` put the water it displaces on top of it (in game a raft at 13 m/s
  sat under a mound of water; offline the mean over a 10 m raft's footprint was +0.38 m at 13 m/s, +0.46 m at 30 and
  60 m/s), and its waves faded as 1 / v (raft wake 0.29 / 0.12 / 0.06 m at 13 / 30 / 60 m/s; a 4 m craft 0.07 m at
  13 m/s, 0.01 m at 100 m/s). Now the shaders draw `h + clamp(-h, min(P, 0), max(P, 0))` (`ShownWaves`): the head hides
  the dent it presses, up to `|P|` in its own direction, and never lifts the water above its height; at rest the sea
  stays flat as before. The height cap applies to what can be shown (`h` limited to `±MaxHeight` beyond the dent). A
  grid's displaced water is multiplied by `max(1, v / sqrt(g L))`, v its horizontal speed and L its longest side, so
  fast small craft keep a wake (big ships at normal speeds unchanged: an 80 m frigate from 28 m/s). Offline with the
  windows following the boat (`tools/dynwaves/fast.py`): water over the hull about 0 from 13 m/s up; a 4 m craft's
  wake 0.15 / -0.33 m from 13 to 100 m/s, the raft's 0.4 / -0.7 m from 13 to 60 m/s and while speeding up to 14 m/s;
  the frigate at 12 m/s 1.02 / -1.13 m. A tall bow wave ahead of a fast hull is gone (part of it was the mound
  spilling forward; a fast hull throws spray instead, which is for the whitewater milestone). Tried and dropped:
  moving the water inside the footprint out across its edge each step (bow piles of 2-3 m).
- **D6. Grids as coarse cells.** Each grid is cut once into cells of `k x k x k` block positions, with `k` chosen so its
  longest side has at most 16 cells (at most 1500 cells), cached by entity id and rebuilt at most once a second when
  its block count changes. Only cells within a band of the surface cost anything per tick. Neighbouring cells' dipoles
  cancel, so only the hull's outline makes waves, while the whole waterline area churns foam; as the hull moves on, that
  foam becomes the trail.
  *Changed with the hull push rework (M8 fix):* cells have no dipole (bodies keep it). Each cell reports `Displaced` =
  c² x min(slab, draftCap), slab its part below the swell surface, counted down to `1.5 r + 1 - c/2` (r = 0.75 c, so it
  is continuous where the cell band drops the cell). Its radius grows to `sqrt(r² + (2 x slab centroid depth)²)`: deep
  water only moves long waves. `draftCap = 1.2 a² / 2g`, a the grid's speed fading over 4 s (`Agitation`, per grid,
  kept over a hull rebuild): a slow boxy hull otherwise makes steep short waves no real hull makes, a dropped grid keeps
  its push while it settles, and a grid at rest or riding the swell pushes nothing.
  Characters are one disc of 0.5 m; floating objects, bags, meteors and missiles one disc of
  0.8 x their bounding radius (0.25–3 m).
  *M8 step F0 ([m8-foam-bubbles.md](m8-foam-bubbles.md) FD15):* each cell also has its open faces (a byte, built with
  the cells). A waterline cell foams only by its open sides across the motion: most at the bow, falling to 0.2 of
  that at the stern, plus extra at the bow and stern corners. Its foam is thrown out from that side and centred half a
  cell out. A cell inside the hull makes no foam.
- **D7. Contacts go to the cascade that fits them.** Radius under 1.5 m: the 0.25 m cascade; under 6 m: the 1 m one;
  else the 4 m one. Outside that cascade's window they move to the next coarser one, blended over the fade band, with
  the radius raised to at least 2.5 texels (smaller discs excited the shortest waves of the grid, which ran slower in
  some directions and made square rings in the prototype).
  *Hull push rework (M8 fix):* a hull piece's pressure goes to its own cascade's own layer only, and the longer band of
  it to the own layer of each coarser cascade as a pressure-only contact of radius
  `rBand = sqrt(rPrev² + (9 dxPrev)²)` (no 2.5-texel raise, so the bands add up exactly), weakened by the band guard.
  The tiles cull a pressure contact at `2 sqrt(r² + (9 dx)²)`.
- **D8. Foam is part of the simulation.** Each cascade carries a foam density: churned up by the contacts (0.08 per
  second per m/s of horizontal speed over 1 m/s, 0.3 per m/s of vertical speed over 0.5 m/s) and by slopes steeper
  than 0.3 (breaking crests), spreading a little (0.3 m²/s) and fading with `FoamLife` (25 s; 10 s since the M8 step F0 fix). The shaders draw it with
  the bubble texture of the M4 shore foam (`FoamBubbles`).
  *M8 step F0 ([m8-foam-bubbles.md](m8-foam-bubbles.md) FD15, FD16):* the speed term is weighted by a hull cell's open
  sides (D6). Crests break on the waves as shown (`ShownWaves` of the neighbours), not on height + head. The foam
  moves: each layer has a second texture (RGBA16F, ping-pong) holding the foam's momentum. Foam and momentum are
  carried semi-Lagrangian by the foam's velocity (at most 0.9 texel per step), pushed by the waves' slope, and slowed
  over 3 s. A hull piece throws its foam out at `v tan(a)`, a the wake's half-angle.
- **D9. Rich whitecaps are procedural, not simulated.** Lower thresholds than Classic, the bubble texture, and the crest
  as it was 3 s ago (the swell noise at an earlier timer, the chop at an earlier phase) for foam that lingers where a
  crest passed. That works at any distance and needs no state. Classic keeps M7's crest foam exactly.
- **D10. The mod's wake sprites are hidden by a postfix on the mod's `AnimatedBillboard` constructor**, which sets the
  new sprite's colour and initial colour to 0, patched by name per session like `ModSurfaceSuppression`. Not by
  skipping `MyTransparentGeometry.AddBillboard`: that two-line method can be inlined into the mod's code, which would
  bypass the patch. Splashes, bubbles and particles stay.
- **D11. Visual only.** The mod's physics, buoyancy and the CPU's surface for the contacts never see the dynamic waves.
- **D12. The dynamic slopes join the normal, not the refraction shift.** They change reflections, lighting, foam and
  Snell's window; the refraction stays the M5 uniform shift (per-pixel shifts tore submerged objects apart in M5).
- **D13. Fixed 60 Hz steps on the simulation clock**: they follow the simulation speed and stop on pause; at most 4 per
  frame; the display is interpolated between the last two steps, so the waves move smoothly at any frame rate.
- **D14. No new pixel-shader permutations.** With `DynamicWaves` off, `DynParams.x` is 0 and nothing is sampled. The
  compute shader's three modes are permutations in `ShaderSet` and `tools/compile_shaders.py`.
- **D15. Fail alone.** `DynamicWaves` and `WaterContacts` catch their own errors and switch themselves off for the
  session; a compute shader that fails to compile switches off only the dynamic waves.
- **D16. Numbering.** This milestone is M8; hardening and release moves to [M9](m9-release.md).

### 4. Data, slots and files

| Slot | Contents | Passes |
|---|---|---|
| b11 | `DynSim`: header (10 float4) + 512 contacts × 3 float4 = 24 736 bytes (9 + 512 × 2 = 16 528 before M8 step F0; 128 contacts before the M8 fixes) | compute |
| t0 / u0 | the layer's state (read) / the next state or the display (written) | compute |
| t2 / u1 | step and remap modes: the layer's foam momentum (read / written), M8 step F0 | compute |
| t1 | display mode: the cascade's inherited layer (M8 fix) | compute |
| t5–t7 | `DynWave0..2`: the display of cascades 0–2 | surface (vertex and pixel), volume |
| s3 | the game's `TextureSampler`, also bound on the vertex stage | surface |

The constant buffers stay all different sizes: b8 grows from 720 to 880 bytes (10 float4 more), b9 is 57 344, b10
5152, b11 24 736 (since M8 step F0).

Layouts that must match:

- `cbuffer DynSim` (`DynWavesCS.hlsl`) and `SimHeader` + contacts (`DynamicWaves.cs`): `int4 Origin` (xy window centre
  now, zw at the previous step), `Step` (dt, g dt² / dx, damping × dt, viscosity), `CascadeP` (dx, 1 / dx, foam decay
  per step, foam diffusion per step), `FoamP` (breaking rate, breaking slope, foam max, max height), `Misc` (display
  interpolation, contact count), `Remap0`, `Remap1`, `int4 RemapOrigin`, `Finer`, `FlowP` (M8 step F0: momentum kept
  per step, top speed, the waves' push); then per contact `(x, y, r, p)` in metres from the corner of world texel
  `Origin`, `p` the pressure head at the centre (m of water), `(ax, ay, vz, foam)`, the pushes already scaled by the
  settings and by the weight `s` (hull push rework), and `(tx, ty, off, rf)` (M8 step F0): the foam's throw (m/s along
  the map axes), its blob's offset along it and radius (rf < 0: at the centre, r wide).
- Flow texel (M8 step F0): `(momentum x, momentum y, 0, 0)` along the map axes; the remap pass turns it by the inverse
  of the remap's linear part.
- State texel: `(height, height one step earlier, foam, pressure head)` (the head at the first height's time; the
  step's convolution acts on height + head); display texel: `(waves, dh/dx, dh/dy, foam)` along the map axes, the
  waves `ShownWaves` of the height interpolated between the last two steps and the latest head. The remap pass copies all four channels.
- The M8 block at the end of `WaterGlobals` (b8), after `ShoreFrac[3]`: `DynParams` (x on, y foam display strength,
  z FoamStyle Rich), `DynAxisX`, `DynAxisY` (map metres per metre of camera-relative offset), `DynCascadeA[3]` (storage
  texel coordinate of the foot point, texels per metre, 256), `DynCascadeB[3]` (offset of the foot point from the
  window centre, fade end 104, 1 / fade width), `FoamPast` (the swell noise step back in time, and how far back).
  `DynamicWaves.WriteConstants` writes the first nine, `WaterRenderer.WriteGlobals` the tenth.

Files:

- **Already written and checked during planning** (in the repository, unused until the steps wire them in; change them
  only to fix a real problem, and say so in the progress log):
  - `ClientPlugin/Shaders/DynWavesCS.hlsl`: the simulation. Compiled in all three modes; its torus logic checked
    against a fixed grid in numpy.
  - `ClientPlugin/Shaders/DynamicWaves.hlsli`: `DynamicWavesAt` and `DynamicHeightAt` for the water shaders. Compiled
    in all 14 permutations with the step 1 edits.
  - `ClientPlugin/Render/DynamicWaves.cs`: textures, the map, the cascades' windows, contact routing, dispatches,
    shader constants and binding (render thread).
  - `ClientPlugin/Bridge/WaterContacts.cs`: the contacts (game thread): entity query, grid cells, surface height and
    rise rate, explosions, the CPU cost log.
  - `ClientPlugin/Bridge/ModWakeHiding.cs`: the postfix that hides the mod's wake sprites.
- **Changed by the steps** ([m8-edits.md](m8-edits.md)): `Shaders/WaterCommon.hlsli`, `Shaders/WaterVS.hlsl`,
  `Shaders/WaterPS.hlsl`, `Config.cs`, `Render/WaterQualitySettings.cs`, `Render/WaterRenderer.cs`,
  `Render/ShaderSet.cs`, `Render/WaterTakeover.cs`, `Render/GpuTimer.cs`, `Plugin.cs`, `DebugView/WaterDebugDraw.cs`,
  `tools/compile_shaders.py`, and the docs listed in each step.

### 5. Settings

| Setting | Control | Default | Low / Medium / High / Ultra | Description in the dialog |
|---|---|---|---|---|
| `FoamStyle` (General, after `Foam`) | dropdown Classic / Rich | Rich | not driven | "Rich: bubbly whitecaps from lower crests, foam that lingers a few seconds after a crest passes, and foam seen from below the surface. Classic: the crest foam of earlier versions." |
| `DynamicWaves` (new group Interaction) | checkbox | on | off / on / on / on | "Waves from ships, characters and objects touching the water: bow waves and wakes behind moving hulls, rings where things fall in or come out, and the foam they churn up. Runs a small wave simulation around the camera on the GPU." |
| `WakeStrength` | slider 0–3, step 0.05 | 1 | not driven | "Height of the waves moving hulls and bodies push up: bow waves and wakes." |
| `SplashStrength` | slider 0–3, step 0.05 | 1 | not driven | "Height of the rings from things falling into or coming out of the water, and from explosions at the surface." |
| `InteractionFoam` | slider 0–3, step 0.05 | 1 | not driven | "How much foam wakes, splashes and breaking bow waves leave on the water." |
| `FoamLife` | slider 5–120 s, step 1 | 10 (25 before the M8 step F0 fix) | not driven | "Seconds the foam of wakes and splashes takes to fade to about a third." |
| `HideModWakes` | checkbox | on | not driven | "Hide the Water Mod's flat foam wake sprites behind grids while Dynamic waves draws the wakes, on the seas this plugin draws." |

- `DynamicWaves` uses `SetDriven`, is set in `ApplyPreset` and is named in the `Quality` description; it and
  `FoamStyle` are in `WaterQualitySettings` (`ForPreset` gives Rich, since `FoamStyle` is not driven).
- `CostSweep`: `High-ClassicFoam` (step 1) and `High-NoDynamicWaves` (step 2).
- Debug view: `DynamicWaves` at the end of `WaterDebugView` (`#define DEBUG_DYNAMIC_WAVES 12`): red crests and blue
  troughs of the dynamic waves (0.5 m = full), green their foam.
- The game thread reads `Config.Current.DynamicWaves` for the contacts, so the cost sweep's steps with dynamic waves
  on have no contacts when the setting is off (the simulation still runs, with flat water). Run the sweep with the
  setting on.

### 6. Steps

Every step ends the same way: `python tools/compile_shaders.py` (every line OK), `dotnet build WaterModShader.sln -c
Release` (0 errors), a commit named `M8 step K: ...`, then ask the user for the in-game check listed, and wait. On
Windows `python` may be missing while `py` works; use whichever runs.

**Step 1: Rich foam and the M8 shader constants (the whitecaps change; nothing else).**

1. Make the edits of [step 1](m8-edits.md#step-1-rich-foam-and-the-m8-shader-constants) (shaders, `Config.cs`,
   `WaterQualitySettings.cs`, `WaterRenderer.cs`, `ShaderSet.cs`). The shader edits also add the dynamic-wave
   sampling, the near-plane change and the debug view; all of it is inert while `DynParams.x` is 0, which it is until
   step 3.
2. Docs: [architecture.md](../architecture.md): t5–t7 and s3 on the vertex stage in the slot table (bound as nulls
   until step 3), `DynamicWaves.hlsli` in the code map and in the shader file list; the b8 size. Progress log here.

Check (user, in game): `FoamStyle` Classic: the sea is exactly as before (compare a fixed view). Rich, with high waves
or a storm: more whitecaps, bubbly rather than flat, patches lingering a few seconds after a crest has passed; a calm sea
keeps almost none. Dive: whitecaps show from below as pale patches. Switching the dropdown live works. Debug view
FoamMask shows the new foam.

**Step 2: the contacts (game thread; visible only with `DebugDraw`).**

1. Make the edits of [step 2](m8-edits.md#step-2-contacts-on-the-game-thread): the Interaction settings, the preset,
   `WaterTakeover.Handled`, `WaterContacts` wired into `Plugin`, the contact drawing in `WaterDebugDraw`.
2. Docs: architecture.md (game-thread table: `WaterContacts.Update`; code map: `WaterContacts.cs`; the hand-off list:
   `WaterContacts.Current`, a `ContactFrame` published by reference swap).

Check (user, in game), with `DebugDraw` on: points sit on the waterline of a floating grid (green where the cells' centres
are at the surface, red where they barely touch), along its whole outline, and move with it; a grid out of the water
has none. A swimming character has one point, a dropped item one point, with a white line along their velocity when
they move. No errors in the log. Optional: with `GpuTiming` on, the log gets `Water contacts: avg ... ms per tick` every
10 s (target under 0.2 ms with a few grids in the water).

**Step 3: the GPU simulation and the waves on the sea.**

1. Make the edits of [step 3](m8-edits.md#step-3-the-gpu-simulation-and-the-waves-on-the-sea): the compute shaders in
   `ShaderSet`, `tools/compile_shaders.py`, the update and timing in `WaterRenderer.DrawInternal`, the wider camera
   margin in `MeasureCamera`, and the dynamic-waves timing in `GpuTimer`.
2. Docs: architecture.md (frame order: the dynamic-waves dispatches at the start of `WaterRenderer.Draw`; slot table:
   b11, t0/u0 on the compute stage, t5–t7 now live; code map: `DynamicWaves.cs`, `DynWavesCS.hlsl`; shader section:
   the compute shader and its three modes, 17 compiles in all; fail-safe table: dynamic waves and contacts fail alone),
   [debugging.md](../debugging.md) (the `Dynamic waves:` and `Water contacts:` log lines, the DynamicWaves debug view),
   [performance.md](../performance.md) once measured.

Check (user, in game): (a) drive a boat or a small ship: a bow wave, a wedge of curved crests behind, a foam trail that
fades over about 25 s; turn: the wake and trail curve. (b) Jump in as a character: crater, then rings with ripples
inside and a foam ring; climb out: smaller rings. (c) Drop a cargo container or a small grid in: a bigger crater and
rings. (d) Under water: the rings and wakes move across the surface above and bend Snell's window; at the waterline a
passing wake lifts the waterline line on the screen. (e) Debug view DynamicWaves: waves in red and blue, foam in green;
fly fast along the sea: the waves stay where they were made (they do not slide with the camera) and fade out softly at
a distance, with no square edge. (f) Travel more than 2 km over the sea: the log says `re-anchored at the camera` and
the waves around do not jump. (g) `DynamicWaves` off: as after step 1. (h) With `GpuTiming` on, the log line ends with
`dynamic waves avg ... ms`.

**Step 4: hide the mod's wake sprites.**

1. Make the edits of [step 4](m8-edits.md#step-4-hide-the-mods-wake-sprites) (`WaterTakeover`: apply and remove
   `ModWakeHiding`, set `ModWakeHiding.Hide` each tick).
2. Docs: architecture.md (code map: `ModWakeHiding.cs`; the patches applied by name per session), design.md section
   5.2 (an "As built (M8)" note: the mod's wake sprites are hidden while the dynamic waves draw the wakes).

Check (user, in game): behind a moving grid the mod's flat grey foam squares are gone with `HideModWakes` on, and come
back with it off (or with `DynamicWaves` off). Splashes and their particles still show. Set off an explosion at the
surface (a warhead or a missile into the water): crater, strong rings, foam.

**Step 5: cost, tuning and closing.**

1. The user runs `GpuTiming` and `CostSweep` at two views: (a) day, 10 m above the sea next to a moving boat, rough
   weather; (b) day, under water at 5 m below a moving boat. Log the results here and in performance.md (with
   `High-NoDynamicWaves` and `High-ClassicFoam` as the baselines).
2. Tune by the user's reports: the strengths and `FoamLife` are settings; the constants that are not (`HorizontalPush`,
   `VerticalPush`, `Damping`, the foam rates in `DynamicWaves.cs`, the Rich thresholds in `WaterPS.hlsl`) change only
   with the user's agreement, each change logged with what it fixed.
3. Docs: decisions.md (the decisions of section 3 as taken), known-issues.md (section 9, and the checks not done),
   PLAN.md (status), this file's "Where it stands".

Check (user): the cost numbers are within the targets of section 8, or the user accepts them.

### 7. Rules for the implementation

1. Follow [m8-edits.md](m8-edits.md) literally. If an anchor is not found exactly once, stop and say so; do not guess a
   nearby place.
2. Do not change the five pre-written files except to fix a real problem found in game; log the problem and the fix.
3. Render side (`DynamicWaves`, `WaterRenderer`): no LINQ, no allocation, no locks per frame. The pre-written code
   reuses its arrays; keep it that way.
4. Game thread (`WaterContacts`): it may allocate (one array per tick for the published frame), never touch render
   objects, and never throw (it catches everything and switches itself off).
5. Unbind what is bound: `DynamicWaves` unbinds its compute resources after its dispatches; `UnbindCommon` unbinds
   t5–t7 on both stages. A display texture must never be bound as an SRV while the compute pass writes it.
6. Keep `DYN_N`, `DYN_MAX_CONTACTS`, `DYN_CASCADES` (shaders) equal to `DynamicWaves.Size`, `MaxContactsPerCascade` and
   `Cascades`, and the `DynSim` layout equal to `SimHeader`.
7. The kernel table in `DynWavesCS.hlsl` comes from `tools/dynwaves/kernel_fit.py`; never edit single weights by hand
   (the operator must stay positive with weights summing to 0, or the simulation grows without bound).
8. With `DynamicWaves` off and `FoamStyle` Classic, the sea must look exactly as in M7 (rule 9 of AGENTS.md).

### 8. Verification

| Scene | Expected |
|---|---|
| Boat at 5–15 m/s, from above at 10–50 m | Bow wave; wedge of curved crests, narrower the faster the boat; foam trail as wide as the hull, fading over ~25 s |
| The same boat turning | Curved wake and trail |
| Boat at rest or riding a swell | No waves, no foam from it |
| Character jumping in, swimming, climbing out | Crater and rings (ripples inside); a small wake; smaller rings |
| Container or small grid dropped from 10 m | Bigger crater and rings, foam |
| Explosion at the surface | Crater, strong rings, foam patch |
| Under water below a moving boat | The wake moves overhead, bends Snell's window; foam shows as pale patches |
| Camera at the waterline, wake passing | The waterline on screen rises and falls with it; the meniscus follows |
| Fast flight along the sea at 20–200 m | Waves stay in place in the world, fade softly at the window edges |
| More than 2 km of travel | `re-anchored` in the log, no jump |
| Pause, simulation speed below 1 | Waves freeze on pause and slow down with the simulation |
| `DynamicWaves` off, `FoamStyle` Classic | Exactly the M7 sea |
| Rich foam in a storm, and from below | More, bubbly, lingering whitecaps; visible from below |
| Device reset (change the screen mode) | The waves restart cleanly, no errors |

Cost targets (GTX 1050 Ti, 1600×900, High): the dynamic waves' compute passes at most 0.25 ms (the `dynamic waves avg`
log figure), and the surface pass at most 0.35 ms over `High-NoDynamicWaves` with a boat in view; Rich foam at most
0.2 ms over `High-ClassicFoam` in rough weather; the contacts at most 0.2 ms per tick on the CPU with a few grids in the
water. The prototype suggests the compute passes cost well under these, but nothing was measured on a GPU yet.

### 9. Known limitations after M8

- The waves exist only around the camera's foot point: fine ripples within about 20 m, ship-scale waves within about
  300 m. A wake made beyond that, or left behind when the camera moves far away, is gone.
- Waves longer than 16 texels of their cascade run slower than real deep-water waves (D2), so a fast ship's longest
  transverse waves are shorter than in reality.
- The waves pass under hulls instead of reflecting off them, and do not run up on beaches (the shore foam stays as it
  was).
- Ships do not ride the dynamic waves: the mod's physics floats them on its own surface (D11).
- A grid is seen as coarse cells: a thin hull or a float smaller than a cell makes waves as wide as a cell.
- The refraction through the water does not follow the dynamic waves (D12).
- Splashes of bullets and of the mod's own `SimulatedSplash` droplets do not push the water.
- At most 512 contacts per layer and 512 per tick; with more, the rest are left out (logged).
- The display pairs the latest step's pressure head with both interpolated heights, so a hull's edge lags by up to
  one step of its motion (about 0.3 m at 20 m/s).
- The waves' top speed is 5.48 m/s x sqrt(texel) per cascade (D2): a fast small hull spreads its wake as a narrow V
  rather than a tall bow wave.

## Progress log

- 2026-12-08, step 1 built: Rich foam (`FoamStyle`, default Rich), the M8 b8 constants (`DynParams.x` stays 0),
  the dynamic-wave sampling in `WaterVS`/`WaterPS` (inert), debug view `DynamicWaves`, cost-sweep step
  `High-ClassicFoam`. Shader check: all 14 permutations OK; build 0 errors. In-game check passed (user).
- 2026-12-08, step 2 built: the Interaction settings, `WaterContacts` on the game thread, contact drawing in
  `DebugDraw`, cost-sweep step `High-NoDynamicWaves`. Shader check OK; build 0 errors. In-game: contact lines show when things
  enter the water (user).
- 2026-12-08, step 3 built: the GPU simulation (`DynWavesCS`, three modes), its update and timing in
  `WaterRenderer.Draw`, the wider camera margin, the dynamic-waves GPU timing. Shader check: 17 compiles OK; build 0
  errors. In-game: a character's splash far too small (user). Measured offline at 8 m/s: rings 0.05 m at 2 m,
  0.003 m at 5 m; cascade 0 damping (0.3/s) killed them and the push was tuned on pictures drawn 3x tall.
- 2026-12-08, M8 fix (user agreed): `VerticalPush` 0.7 -> 2.1, cascade 0 damping 0.3 -> 0.05/s, character radius
  0.5 -> 1.0 m; offline: rings 0.52 m at 2 m, 0.17 m at 5 m, 0.06 m at 8 m. In game: looks cheap, the range limit
  far too short (user); the missing spray looks cheapest (a later whitewater milestone).
- 2026-12-09, M8 fix (user agreed): range. Contacts also push an inherited layer in each coarser cascade, shown
  where the finer cascade has faded (D3). Copy pushes scaled by own / copy radius (vertical) and its square
  (horizontal, foam); inherited damping 0.05/s. Offline, a 1 m copy of a 0.25 m splash: 0.049 / 0.019 / 0.006 m at
  10 / 15 / 20 m against 0.056 / 0.027 / 0.004 m. Shader check 17 OK; build 0 errors. In game: a frigate dropped into
  the sea makes foam but no big wave (user); the log shows 199 contacts over the 128 per layer left out.
- 2026-12-09, M8 fix: 512 contacts per layer (b11 16 528 bytes; each tile thread tests every 256th contact).
  Offline, an 80 m hull at 20 m/s: 0.33 m at 50 m with 199 of 327 cells dropped, 0.70 m with all. The offline
  model gives 2.5 m (the height cap) at 25 m either way, so the missing wave in game is not explained yet.
  Debug view DynamicWaves in game (user): a strong red crest ring round the dropped frigate, blue trough outside, so
  the waves are simulated and the drawing loses them.
- 2026-12-09, M8 fix: drawing. (1) The vertex shader switched a cascade off from a vertex spacing of 4 texels (the
  1 m cascade beyond about 250 m), so a ship's waves lifted no geometry; now each cascade is averaged over a 3 x 3 box
  as wide as the spacing (`DynamicHeightBox`). (2) The pixel shader added the waves' slope before the shore fade
  (`calm`), which flattens normals where the water in front of a solid is thin, as round a hull; now after it.
  Shader check OK; build 0 errors. In game (user, screenshot): the foam bothers most; the user went on to step 4: a dropped frigate
  leaves a huge flat grey sheet, uniform and without texture (to tune in step 5, or with the whitewater milestone).
- 2026-12-09, step 4 built: `ModWakeHiding` applied and removed by `WaterTakeover`, `Hide` set each tick (handled
  seas, `DynamicWaves` and `HideModWakes` on). Shader check OK; build 0 errors. In game (user): the patch loaded
  (log); a raft at 5.4 m/s shows no bow wave or wake, only foam; the log says more than 512 pieces touch the sea.
- 2026-12-09, M8 fix: `WaterContacts` takes entities nearest the camera first (the query's order let a big grid
  farther away use the whole budget of 512). Offline a 10 m raft at 5.4 m/s makes waves of about 0.25 m. Build 0
  errors. In-game check pending.
- 2026-12-09, M8 fix (user agreed): hulls push by the water they displace; damping without the spring. Offline
  (`tools/dynwaves`): the step's iWave damping was a spring (all long waves swung at ~1.4 s on the 1 m cascade), the
  per-cell dipoles ignored size and draft and cancelled inside the hull, and the kernel caps the wave speed at
  5.48 m/s x sqrt(texel) (D2). Now: pressure head in state `w`, drawn as height + head (D5); cells report displaced
  water with a depth spread and a speed-based draft cap (D6); bands routed to coarser own layers with a band guard
  (D7); damping 0.05/s on all layers. Offline before -> after: raft at 5 m/s wake 0.16 -> 1.07 m, bow 0.15 -> 0.77 m;
  boat at 10 m/s a clean V, bow 0.17 -> 0.67 m; frigate at 12 m/s 0.13 -> 1.07 m; dropped frigate ring at 50 m 0.28 ->
  1.43 m (D5). b11 stays 16 528 bytes. Shader check 17 OK; build 0 errors. GPU cost not measured. In game (user,
  screenshot): a raft at 13 m/s sits under a mound of water instead of pushing it aside.
- 2026-12-10, M8 fix (user agreed): fast hulls. The display draws `ShownWaves` (the head hides the dent, never lifts
  the water), the cap is on what can be shown, and a grid's displaced water grows by `v / sqrt(g L)` above its own
  wave speed (D5). New offline scene `tools/dynwaves/fast.py` (windows follow the boat, all cascades): water over the
  hull about 0 from 13 m/s up (was +0.4 m); wakes steady with speed (4 m craft 0.15 / -0.33 m at 13-100 m/s, 10 m raft
  0.4 / -0.7 m at 13-60 m/s). `scenes.py all`: raft at 20 m/s 0.42 / -0.73 m (was 0.21 / -0.37 m), bows lower (raft
  5 m/s 0.49 m, boat 0.13 m, frigate 0.39 m: part was the mound), drop and character unchanged. Shader check 17 OK;
  build 0 errors. In game: looks good (user, 2026-12-10).
- 2026-12-12, M8 step F0 built ([m8-foam-bubbles.md](m8-foam-bubbles.md)): hull foam from the open sides, most at the
  bow, thrown out and moving (D6, D8); breaking on the waves as shown; b11 24 736 bytes, flow textures at t2 / u1.
  Shader check OK; build 0 errors. In-game check pending.
