# Interaction volumes: the hull prototype

Status: passed on its look (the user, 2026-12-27); continued as [M8](m8-hull-water.md), where its cost in the game is measured first.

**Question it answers:** can a small 3D fluid simulation that follows a hull ("an interaction volume") make a bow wave,
spray, side wash and stern white water that look real, at a cost the GTX 1050 Ti can pay?

**Passes when:** the user, looking at the prototype's pictures, says the hull scenes look real (section 2), and the
measured cost of one volume is within the budget the user sets (section 2, proposed 1.5 ms per 60 Hz step).

## Where it stands

Planned 2026-12-13 on branch `volumetric-interaction`, made from `main` at the end of M7. The first interaction
attempt (height-field waves, M8 on branch `dev`) was scrapped by the user on 2026-12-13. P1 and P2 are built and
measured (2026-12-13): still water stays still, a released hump keeps its volume, and the water step costs 2.6–2.9 ms
on the GTX 1050 Ti for the boat-10 box with particles at full depth: about twice the proposed budget, before the
narrow band and smaller particles (P6). Settled: red-black SOR, 20 sweeps (P-E); tiles summed in group-shared memory
after a counting sort every 8 steps (P-I). P3 is built (2026-12-14): the 20 m boat as a moving solid in a fixed,
closed 100 × 36 m box with 6 m of water, at 5, 10 and 13 m/s, with a sloped bow and a flat box bow; pictures in the
progress log; the user asked about the rise ahead of the hull and the white dots (answered in the log) and went on to
P4. P4 is built (2026-12-14): the box follows and turns with the hull, its sides are open sea, and the floor is open
(settled against a solid 6 m and 12 m floor). The user judged the look good enough to go on and moved the cost part of
P6 ahead of P5. P6's cost cuts are built (2026-12-14, progress log): the boat-10 box went from 15.6 ms to 4.4 ms per
60 Hz step with the P4 box and the same look (measured offline, game closed), to 2.45 ms in a 55 × 31.5 m box and
1.75 ms in a 48 × 25.5 m box; the smaller boxes change the bow wave, badly so while turning, because of the open
sides' damping band. 1.5 ms per frame is reached only by stepping at 30 Hz (the 55 × 31.5 m box: 2.45 ms per step,
1.2 ms per frame on average), whose bow looks different. The user chose (2026-12-14) the cuts with the 55 × 31.5 m
box at 30 Hz for the next steps; they are now the defaults of `FluidBox.exe follow` (`--p4 1` gives P4's). P5 is
built (2026-12-14): spray, foam and bubbles as secondary particles classified after Ihmsen et al. 2012, about
0.45 ms per boat step (0.22 ms per 60 Hz frame), measured offline; the user's look check is pending. The
rest of P6 is built (2026-12-27): a hull at rest on a swell makes nothing, after two faults of the pressure solve were
found and fixed, and the frigate runs with a volume at its bow only. P7 is built (2026-12-27): a renderer that draws
the water as it could look in the game, with pictures and films. The user said of its first pictures that "even the
surface looks better", and after the films gave the go for the milestone plan on 2026-12-27. The cost is not settled: a
step measures about 4 ms on the current setup, 2 ms per frame. Next: [M8](m8-hull-water.md).

## 1. Why a volume, after the first attempt

The first attempt simulated a 2D height field (iWave with a fitted kernel) pushed by hull pieces. Its log
(`dev:docs/milestones/m8-water-interaction.md`) shows the fixes going round the limits of a linear height field
rather than tuning: the kernel acts like water about 3 texels deep and caps the wave speed, so hulls near that speed
resonate (band guard); a fast hull sat under a mound of the water it displaced (pressure head, `ShownWaves` clamp,
displaced water scaled by `v / sqrt(g L)`); a splash has no crown and no spray; foam had to be painted by rules (open
faces, bow and stern terms) instead of coming from water that breaks. A height field cannot overturn, throw a sheet or
carry air under. A volume can, and the foam and bubbles then come from where the simulation says water breaks or traps
air.

Lessons from the first attempt the prototype keeps:

- A hull at rest, or riding the swell, must make nothing.
- Wave speed must follow deep water; a shallow simulation floor makes the wrong wake.
- Fast hulls must push water aside, not wear it.
- Look first, then cut cost (the user's choice for M8's foam).

## 2. The scenes and what "passes" means

The hulls of the first attempt's offline scenes (`dev:tools/dynwaves/scenes.py`), blocky large-grid hulls with
2.5 m blocks, so the pictures can be set next to M8's:

| Scene | Hull | Speed | Looked for |
|---|---|---|---|
| raft-5 | 10 × 7.5 m, 1.25 m draft | 5 m/s | a low bow wave, wash along the sides, a calm V |
| raft-13 | same | 13 m/s | water thrown aside at the bow, a white stern wash, no mound over the hull |
| boat-10 | 20 × 7.5 m, 1.5 m draft | 10 m/s | the main scene: bow wave curling off the bow into spray, side wash, stern white water |
| boat-turn | same, 0.25 rad/s | 10 m/s | the wash curves with the track; no jump when the volume turns |
| jetski-30 | 4 × 2 m, 0.5 m draft | 30 m/s | a rooster tail of spray, a narrow white track |
| rest | boat, 0 m/s, then swell | 0 | flat, still water around the hull; no flicker, no pulsing |
| frigate-12 | 80 × 20 m, 5 m draft | 12 m/s | a volume on the bow only; how coarse the cells may get |

Passes when:

1. **Look (the user, from the pictures and short frame sequences):** boat-10 and raft-13 look like a real hull at speed;
   rest is calm.
2. **Cost (measured here on the GTX 1050 Ti):** one volume's step, simulation and surface extraction included, within
   the budget the user sets. Proposed: 1.5 ms per 60 Hz step for boat-10, so that two volumes fit on High.
3. **Stable** at 5–30 m/s and while turning: no blow-up, water volume kept within 2 % over a minute.

If the look only comes at a cost far over budget, the prototype has failed and that is written down in
[decisions.md](../decisions.md) as tried and dropped.

## 3. Method, and what the prototype must settle

The method is a standard one for real-time liquids: FLIP/APIC particles on a small staggered (MAC) grid, with the
spray and white water classified from the particles. The choices below are where the prototype tries alternatives
and measures them; each becomes a design decision of the milestone.

- **P-A. Frame.** The volume is a box in world space that follows the hull and turns with it. The grid is rebuilt
  from the particles every step, so the box can move and yaw freely, with no resampling of the particles. Calm water is
  seeded where the box's leading faces move into new water; particles that leave the box are dropped (or handed on as
  spray, P-F).
- **P-B. Swell.** The box simulates only the disturbance on a flat sea: each hull piece is placed by its height over
  the swell below it (as in the first attempt), and the shown surface is swell + simulated height. Tried in scene
  rest with a sinusoidal swell, to check a hull riding it makes nothing.
- **P-C. Depth.** The box holds only a few metres of water. Try: a solid floor, an open floor (zero dynamic pressure
  at the bottom face), and tall cells below the surface band. Pick the one whose waves leaving the box move at deep
  water speed.
- **P-D. Particles only near the surface** (narrow-band FLIP): particles within a few cells of the surface, grid only
  below. Cuts the particle count by a few times. Measure the look against full-depth particles.
- **P-E. Pressure solve.** Jacobi, red-black Gauss–Seidel with over-relaxation, and a geometric multigrid V-cycle;
  measure the cost to keep volume error under 2 % and the look (too few iterations look bouncy and lose water).
- **P-F. Spray, foam and bubbles.** Particles are classified each step from what they do: detached and above the
  surface → spray (ballistic, air drag); at the surface after breaking → foam; carried under with trapped air →
  bubbles. Their sources are trapped air (velocity difference with neighbours), crests (surface curvature) and
  kinetic energy, after Ihmsen et al. 2012.
- **P-G. The hull as a solid.** The hull is the union of its blocks' boxes, turned into a signed distance on the grid
  each step with fractional open areas on cell faces (Batty et al. 2007), so a hull moving by part of a cell does not
  pulse. Compare with plain voxel occupancy. The hull pushes the water; the water does not push the hull (buoyancy
  stays the mod's).
- **P-H. Resolution.** Try 0.5, 0.33 and 0.25 m cells for boat-10 (a 60 × 28 × 7 m box is about 94 000 cells at
  0.5 m and 750 000 at 0.25 m), and 1–2 m on the frigate's bow. This sets the cost and is the main risk: a coarse
  simulation looks thick and blobby, which is the cheap look this replaces.
- **P-I. GPU limits.** Everything is `cs_5_0`, as the game compiles it: no float atomics, so particles go to the grid
  either by integer fixed-point `InterlockedAdd` or by sorting the particles by cell and gathering. Try both; keep the
  faster that is exact enough.
- **P-J. What goes to the game.** Three outputs: a height and foam patch for the top of the water, blended into the
  sea's surface so the M3–M7 lighting, refraction and Snell's window still apply; spray drawn as lit particles; bubbles
  under the surface. The prototype makes the patch and the spray; how they are drawn in game is for the milestone.
  Waves leaving the box need somewhere to go (a cheap height field far from the hull, or just a foam trail): also for
  the milestone, once the box's own look is known.

## 4. The prototype

A small console program, `tools/fluidbox/`, outside `WaterModShader.sln` so the plugin's build does not change.

- .NET Framework 4.8 like the plugin, referencing the game's SharpDX DLLs through `$(Bin64Dir)` from
  `Directory.Build.props.user`. Creates its own D3D11 device; no window.
- Compiles its compute shaders from `tools/fluidbox/Shaders/` with `d3dcompiler_47` as `cs_5_0`, the profile the
  game's `MyComputeShaders.Create` uses, so the shaders can later move into `ClientPlugin/Shaders`.
- Times each stage with D3D11 timestamp queries, as `GpuTimer` does in game, and prints the cost per stage.
- Renders frames to PNG with a plain look (sky, sun, Fresnel, white foam, spray dots): enough to judge shapes and
  motion, not the final look. The frames go to `tools/fluidbox/out/` (ignored by git); the pictures picked for the
  user go to `docs/milestones/img/`.
- Runs with `dotnet run --project tools/fluidbox -c Release -- <scene>`.

## 5. Steps

The agent builds and runs each step on this machine and shows the user the pictures and numbers. The user's verdict on
each step's look goes into the progress log before the next step.

1. **P1. The harness.** Device, shader compiling, timestamp queries, PNG output; one test shader. Shows: the GPU's
   name and a timed empty dispatch.
2. **P2. Still water.** A box of water at rest: particles to grid, pressure, grid to particles, 3600 steps. Passes
   when the surface stays within 1 cm and the volume within 1 %. Settles P-E and P-I; cost per stage.
3. **P3. The hull.** The boat's hull as a moving solid (P-G) in a fixed box, at 5, 10 and 13 m/s. Pictures of the
   bow, the sides and the stern; the bow height and the side wash height. First look check by the user.
4. **P4. The box follows the hull** (P-A, P-C), with the boat turning; the scenes raft-5, raft-13, boat-10,
   boat-turn, jetski-30. Frame sequences. Look check by the user.
5. **P5. Spray, foam and bubbles** (P-F). The same scenes with the classified particles drawn. Look check by the user.
6. **P6. Rest, swell and cost.** Scene rest with a swell (P-B); the narrow band (P-D); the resolution sweep (P-H)
   and frigate-12. A table of look against cost; the user decides go or no-go.
7. **P7. The look** (added 2026-12-27; the user asked for dynamic water that looks convincing). A GPU renderer for the
   same scenes: surface from the particles, see-through water, textured foam, spray, the open sea around the box.

After a go: the milestone plan (renumbering release to M9), written from what the prototype settled.

## 6. References

- Zhu and Bridson 2005, *Animating sand as a fluid* (FLIP for graphics); Jiang et al. 2015, *The affine
  particle-in-cell method* (APIC).
- Batty, Bertails and Bridson 2007, *A fast variational framework for accurate solid-fluid coupling* (fractional
  face areas).
- Chentanez and Müller 2011, *Real-time Eulerian water simulation using a restricted tall cell grid*; Chentanez,
  Müller and Kim 2014, *Coupling 3D Eulerian, heightfield and particle methods for interactive simulation of large
  scale liquid phenomena* (the hybrid this follows: 3D near the action, a height field elsewhere, particles for
  spray).
- Ferstl et al. 2016, *Narrow band FLIP for liquid simulations*.
- Ihmsen et al. 2012, *Unified spray, foam and air bubbles for particle-based fluids*.
- The first attempt: branch `dev`, `docs/milestones/m8-water-interaction.md` and `m8-foam-bubbles.md`,
  `tools/dynwaves/` (its scenes and numbers).

Naming: the mod has its own `Volumetric` water setting (planets the plugin leaves to the mod). This work is called
"interaction volumes" so the two are not confused.

## Progress log

- 2026-12-13: planned. The user chose the hull at speed as the first case.
- 2026-12-13, P1 built (`tools/fluidbox`, [README](../../tools/fluidbox/README.md)): a .NET 4.8 console program on
  the game's SharpDX 4.2.1, its own D3D11 device, kernels compiled from `Shaders/Fluid.hlsl` as `cs_5_0` with entry
  `__compute_shader` and one define per kernel, timestamp timers, PNG output. On the GTX 1050 Ti: all kernels compile;
  a 1M-int test dispatch is correct and takes 0.046 ms (about 90 GB/s).
  **Measuring with the game running is useless:** Space Engineers (Pulsar's `Interim.exe`) was open and held the GPU
  at 100 %; the first water step measured about 300 ms. Every cost below was taken with the game closed.
- 2026-12-13, P2 built: APIC on a MAC grid in a closed box (walls and floor solid, top open). Per step: particles to
  grid (fixed-point integer atomics, as cs_5_0 has no float atomics), velocity = momentum / weight, gravity, walls;
  divergence; pressure (`q = p dt / rho`, warm-started from the last step); gradient on faces next to water; two
  layers of velocity extrapolation; grid to particles with the APIC affine part; walls stop the particles. Box: boat-10
  at 0.5 m, 120 × 14 × 56 cells (60 × 7 × 28 m, 4 m of water), 8 particles per cell, 430 080 particles at full depth,
  291 424 faces.
  Measured (still water 60 s, a 1.5 m Gaussian hump of σ 2 m released and run 8 s; volume = the mean water level
  from the highest particle of each column, in % of the 4 m depth):

  | Run | Still: surface moved | Still: volume | Hump: volume after 8 s | Pressure | Step |
  |---|---|---|---|---|---|
  | Jacobi 40 | 12.9 mm | −0.31 % | −0.50 % | | 4.0–4.3 ms |
  | Jacobi 100 | 4.3 mm | −0.10 % | −0.31 % | | 5.0 ms |
  | SOR 10 sweeps | | | −0.29 % | ≈ 0.35 ms | 3.7 ms |
  | SOR 20 sweeps | 1.2 mm | −0.03 % | −0.23 % | 0.70–0.82 ms | 4.0 ms |
  | SOR 40 sweeps | 0.2 mm | 0.00 % | −0.21 % | 1.3–1.4 ms | 4.4–4.7 ms |

  (Step times in this table are with the first, atomic particles-to-grid.) **P-E settled: red-black SOR with
  over-relaxation 1.7, 20 sweeps**; Jacobi is worse at every cost; multigrid not needed at this box size (it may be for
  bigger or finer boxes). The hump collapses into a trough and spreads as rings that reflect off the walls; flat again
  by 8 s ([picture](img/proto-p2-hump.png), side view of the middle slab, colour = speed 0–2 m/s). A first volume
  measure, cells counted as min(particles / 8, 1), showed −7.9 % for the hump: that measures uneven spacing of the
  particles, not lost water (the mean level moved −0.23 %). The density fix (over-full cells pushed apart, 0.5) is
  broken: +47 % volume, the water inflates; left off, not needed so far.
  **Particles to grid (P-I):** one global atomic per particle and face took 2.1–2.75 ms. Shuffling the particles'
  order in memory made it 12.2 ms (and grid to particles 0.86 → 1.89 ms): memory locality matters far more than
  atomic contention, so particles must stay sorted in space. **Settled: a counting sort by tile of 4 × 4 × 4 cells
  (count, three-pass scan, scatter), then one group per tile sums its particles in group-shared memory and adds the
  sums to the grid** (a particle that drifted out of its tile since the sort adds the overflow straight to the grid):
  0.64 ms. The sort costs 1.23 ms (it copies the 80-byte particles); every 8 steps it averages 0.15 ms. The results are
  bit-identical whichever way and however often it sorts (fixed-point sums do not depend on order).
  Cost with the defaults now (SOR 20, tiles, sort every 8), GTX 1050 Ti, game closed: particles to grid 0.65, grid and
  divergence 0.07, pressure 0.70–0.82, gradient and extrapolation 0.18, grid to particles 0.85–1.01, sort 0.15–0.16:
  **2.6–2.9 ms per step**, against the proposed 1.5 ms. Not tried yet (P6): particles only near the surface (P-D,
  about a third of them for this box), 48-byte particles (the affine part in half floats; grid to particles and the sort
  are bound by the particles' size), pressure on water cells only, 10 sweeps.
- 2026-12-14, P3 built (`FluidBox.exe hull`, `HullScene.cs`, `Hull.cs`, `Render.cs`):
  - **The hull (P-G).** A union of boxes and wedges (a wedge is an armour slope at the bow), as a signed distance in the
    shaders (`HullSdf`) and in C# for seeding. A new pass each step (`K_SOLID`) gives every face its open part from
    4 × 4 samples of the distance (Batty et al. 2007) and the hull's velocity across it; the walls are faces with
    open part 0. Divergence counts the hull's velocity through a face's closed part; pressure weighs each face by its
    open part; closed faces take the hull's velocity. Grid to particles pushes particles out of the hull to a tenth of
    a cell and stops their motion into it. The water never pushes the hull. Not tried: plain voxel occupancy.
  - **Water cells (new, `K_FLUIDMARK`).** After a few seconds of motion, cells deep in the water end up with no
    particle; treated as air (pressure 0) they acted as bubbles the water rushed into, and the surface came out
    cratered (5 m/s run). Now an empty cell with at least 5 of its 6 sides water or closed, and at least 3 water,
    counts as water. Still water and the hump unchanged (hump volume −0.23 → −0.17 %). Under the surface 0.6 % of
    cells hold fewer than half their particles (1.3 % for the flat bow at 10 m/s).
  - **The density fix is removed** from the divergence (it inflated the water, P2).
  - **The scene.** Boat: 20 × 7.5 m, 5 m tall, 1.5 m draft, 2.5 m blocks; "bow": the lowest block row at the bow is a
    slope; "box": a flat bow. Box: 100 × 10 × 36 m (6 m of water, 4 m of air), 0.5 m cells, 200 × 20 × 72,
    1.37 million particles, walls and floor closed. The hull starts near the back wall, speeds up over 1 s, and runs
    until its bow is 10 m from the far wall. The hull is held at its height: no squat or trim (the mod's physics would
    move it).
  - **The pictures** (a software renderer: the surface is the highest particle of the unbroken run of water cells in
    each column, smoothed; spray is particles above a gap; plain sky and sun). Each row: a chase view, the bow, a
    height map (red up, blue down, full at 1 m), and the particles in a slab 1 m off the port side coloured by speed.
    Rows at 60 % of the run and at the end. Two earlier surface measures were wrong and are written down so they are
    not used again: summing min(particles / 8, 1) per column reads about 8 % of the depth low once the water moves,
    and "the highest particle in a half-full cell" drops a cell where the particles thin out.

  | Run | Bow wave | Side wash | Stern (low / high) | Spray at the end | Picture |
  |---|---|---|---|---|---|
  | Sloped bow, 5 m/s | +0.34 m | +0.14 m | −0.78 / +0.04 m | 10 particles | [5 m/s](img/proto-p3-boat-bow-5.png) |
  | Sloped bow, 10 m/s | +2.57 m | +1.39 m | −1.93 / +0.39 m | 358, up to 2.4 m | [10 m/s](img/proto-p3-boat-bow-10.png) |
  | Sloped bow, 13 m/s | +4.00 m | +2.76 m | −1.79 / −0.05 m | 3322, up to 4.0 m | [13 m/s](img/proto-p3-boat-bow-13.png) |
  | Flat bow, 10 m/s | +3.62 m | +2.84 m | −1.79 / +0.49 m | 2191, up to 3.6 m | [flat 10 m/s](img/proto-p3-boat-box-10.png) |

  What the pictures show (the agent's reading; the user's look check is pending): at 5 m/s the hull sits in its own
  drawdown with a small bow crest and a wide V of low ridges behind. At 10 m/s the bow wave climbs the bow and sheds
  spray, with a deep trough along the sides and a V wake. At 13 m/s, and with the flat bow at 10 m/s, the bow plows a
  wall of water to deck height; the side slices show a crest curling over and a jet thrown off at about the hull's
  speed (a plunging breaker), and with the flat bow water washes onto the deck. None of this was possible with the
  height field.
  Limits of these pictures: the box is closed, so by the end the bow wave reaches the far wall and the side waves
  reflect; 6 m of water on a solid floor is shallow for these speeds (the shallow-water wave speed is 7.7 m/s), so
  the wake arms are straight and the 10 and 13 m/s runs are above it (P4 settles the floor); 0.5 m cells make the
  surface faceted; the fine speckle over calm water is the surface measure (one particle per column), not waves;
  spray is drawn as square dots; there is no foam yet (P5).
  Cost of this larger box (1.37 million particles, not the budget scene): about 9 ms per step (hull faces 0.26 ms).
- 2026-12-14, the user asked why the water rises ahead of the hull and what the white dots are. Checked with a
  breakdown of the white-dot particles (`HullScene` prints it) and the 10 m/s run in 20 m of water
  ([picture](img/proto-p3-boat-bow-10-deep20.png)):
  - **The white dots are spray, not particles stuck on the water.** None lies still: their mean speed is about the
    hull's (9.8 m/s at 10 m/s, 14.6 m/s at 13 m/s); at 10 m/s most are under 1 m over the water and rising (water
    thrown off the bow wave), at 13 m/s more fall than rise, up to over 2 m high; at 13 m/s 2132 of the 3322 are on or
    next to the hull (water running up the bow and onto the deck). They look like floating dust because the renderer
    draws each particle as a square of one size, and because each particle is a lot of water: at 0.5 m cells and 8 per
    cell, about 16 litres. Real spray is many small drops; that is P5 (spray particles of their own, seeded where
    these leave the water) and the game's drawing, not this simulation's particles.
  - **The rise ahead of the hull has four parts.** (1) The real bow wave: a blunt, blocky bow pushes water up and
    forward. (2) Shallow water makes it bigger and reach further ahead: in 20 m of water the bow wave at 10 m/s is
    +1.89 m instead of +2.57 m, and at 60 % of the run the crest hugs the bow. (3) The closed box: by the end the
    bow is 10 m from the far wall and the water it pushes piles against it (the red up to the wall in the last row,
    at both depths); the start, when the hull speeds up, also sends a surge ahead that reflects off that wall. (4) The
    hull is held at its height: a real hull at speed rises and trims bow-up, which pushes less. P4 removes (2) and
    (3): the box follows the hull with open sides, and the floor is settled.
- 2026-12-14, P4 built (`FluidBox.exe follow`, `FollowScene.cs`):
  - **The box follows the hull (P-A).** The hull sits still in the box, heading along +x; each step the box moves and
    turns with it in the world, and a new pass (`K_TRANSFORM`) re-expresses every particle in the new box:
    position `x' = R x + t`, velocity turned by `R`, APIC matrix `R C R^T` (the water does not move, only the frame).
    The hull's velocity in the box is its world velocity in the box's axes.
  - **Open sides (and floor).** A cell outside an open side is the calm sea: hydrostatic pressure below the calm level,
    air above, in the pressure solve, the gradient and the water marking (`GhostQ`). Within a band along the open sides
    (2.5 m) velocities are damped towards rest (a sponge, 4/s at the edge), so waves leave instead of coming back.
    Particles that leave the box die. **The particle pool:** dead particles stay in the buffer; the sort packs the
    living ones at the front (`K_SORTTOTAL` counts them, `K_MARKTAIL` marks the rest dead) and the refill revives slots
    after them; the sort now runs every step when a side is open. Pool = 1.3 × the particles seeded at the start.
  - **The refill (`K_SEED`).** (1) Where the box has just moved into new sea: one random point per sub-cell (8 per
    cell), kept if it was outside the box before this step's move: new water at exactly 8 per cell, for any move or
    turn. (2) Elsewhere in the band, a cell below the calm level holding under half its particles is filled up.
  - **Bugs found and fixed while building**, so they are not made again:
    1. The calm sea's pressure must be measured from half a cell above the calm level, as inside the box (zero
       pressure at the first air cell's centre): measured from the level itself, water drained out until the top
       layer of cells emptied (the level fell about 0.47 m with the hull at rest).
    2. The tile pass ran its last tile to the pool's end, over the dead slots with their old positions: the water
       emptied out of the box within 9 s (a raft at 13 m/s ended with 24 000 of 715 000 particles).
    3. Topping up every band cell under 8 particles packed the water ever tighter (the count scatters around 8 in
       moving water and nothing takes from the cells above it): the pool filled in 4 s while the level fell.
    4. Topping up only cells under half full still packed the incoming water to about 9.5 per cell: the new
       particles were spread over the part of the cell that still held old ones, and that part moves in first.
       Rule (1) above fixed it: 8.07–8.15 per cell inside the box at 13 m/s; the living particles stay at the count
       seeded at the start.
    A closed box keeps its water (P3 boat at 13 m/s: mean level −68 mm, of which about −50 mm is the surface measure;
    8.02 particles per cell), so the losses were all from the open sides.
  - **The floor (P-C), settled: open** (the calm sea's hydrostatic pressure below the floor; particles that sink out
    die; the floor band is refilled like the sides). The boat at 10 m/s:

    | Floor | Bow wave | Side wash | Level, middle / back third | Picture |
    |---|---|---|---|---|
    | Solid, 6 m | +2.90 m | +1.63 m | −0.77 / −0.58 m | [solid 6 m](img/proto-p4-boat-10-solid6.png) |
    | Solid, 12 m | +2.06 m | +1.13 m | −0.61 / −0.07 m | |
    | Open, 6 m | +1.56 m | +0.86 m | −0.33 / −0.15 m | [open](img/proto-p4-boat-10-open.png) |

    With the solid 6 m floor a mound builds ahead of the hull and a hollow spreads behind it until half the box is low
    by 12 s: shallow-water flow (the hull is faster than the 7.7 m/s waves of 6 m of water), not a boat at sea. The
    open floor gives a bow wave close to the bow, a trough along the sides and a V of diverging arms, steady from 6 to
    12 s. Known error of the open floor: waves much longer than the water in the box (here over about 12 m) run
    faster than in deep water; the solid floor makes them slower. Open question: the sponge band also covers the
    bottom 2.5 m when the floor is open.
  - **Runs** (open floor, 0.5 m cells; jetski 0.25 m cells, 4 substeps; 12 s, jetski 6 s; the turn starts at 3 s):

    | Scene | Box | Bow wave | Side wash | Stern (low / high) | Picture |
    |---|---|---|---|---|---|
    | raft-5 | 50 × 37.5 m | +0.17 m | +0.12 m | −0.56 / +0.12 m | |
    | raft-13 | 50 × 37.5 m | +2.03 m | +1.18 m | −1.59 / +0.15 m | [raft-13](img/proto-p4-raft-13.png) |
    | boat-10 | 70 × 43.5 m | +1.56 m | +0.86 m | −1.26 / +0.06 m | [boat-10](img/proto-p4-boat-10-open.png) |
    | boat-turn (0.25 rad/s) | 70 × 43.5 m | +1.83 m | +0.99 m | −1.55 / +0.63 m | [turn](img/proto-p4-boat-10-turn.png) |
    | jetski-30 | 38 × 22 m | +0.41 m | +0.58 m | −0.86 / +0.81 m | [jetski](img/proto-p4-jetski-30.png) |

    What the pictures show (the agent's reading; the user's look check is pending): the turning boat's wake curves
    with the track and does not jump when the box turns; the jetski throws a rooster tail of spray and leaves a
    narrow trough that stays open about 25 m behind it, too long: the hull is held 0.5 m deep at 30 m/s, where a
    real one planes (the mod's physics would lift it). Waves that leave the box are gone (the far field is for the
    milestone).
  - **Still open:** turning packs the water at the back to 9.3–9.4 particles per cell, and refill rule (2) packs
    the band to 8.4–8.9 (raft-5: 8.5–8.9 everywhere): more particles than the water needs, and some volume lost. A
    cull of particles in over-full cells is for P6.
  - Cost (game closed): raft box 9.6 ms per step, boat box 15.7 ms, jetski 22.9 ms per step (four steps per frame,
    so about 92 ms per frame; first written here as "per frame": the timer averages per step, corrected in P6):
    these boxes are not the budget scene (P6).
- 2026-12-14, P6 cost cuts built (moved ahead of P5 by the user, after the P4 cost). Every cut is an option of
  `FluidBox.exe follow` ([README](../../tools/fluidbox/README.md)); all costs are GPU time on the GTX 1050 Ti with
  the game closed, measured offline, averaged over steps 61 to the end.
  - **Measuring the look.** The heights at one instant are noisy: a change of rounding alone (the packed pressure
    below) moved the boat's bow wave at 12 s from +1.56 to +1.88 m and the side wash from +0.86 to +1.57 m. `follow`
    now also prints the mean over the last 4 s, 4 samples a second; two runs that differ only in rounding give
    bow +1.74 / +1.67 m, side +1.04 / +0.92 m, stern −1.57 / −1.55 and +0.34 / +0.36 m: differences under about
    0.1 m are noise. The table uses these means.
  - **Exact cuts, now always on** (the same water up to rounding): the box move is applied by the sort's scatter or
    by grid to particles, not in a pass of its own (bit-identical); the hull's faces are computed only when the hull
    moves in the box, and the solid's velocity where it is needed (bit-identical); the last tile's range ends at the
    sort's living particles instead of running over the pool's dead tail (bit-identical; this was a hidden 0.5 ms);
    grid to particles reads only the position (16 bytes), since the velocity and affine part come from the grid;
    the pressure is solved from per-cell packed coefficients (six open parts of 5 bits, right-hand side, 1 / sum),
    red-black on half the threads (`K_SORP`): the pressure after a step differs from the plain solve by 1e-6 of its
    size (`FluidBox.exe ptest`). Regression: with `--packedp 0`, still water (1.2 mm, −0.03 %), the hump (−0.17 %)
    and the P3 boat at 10 m/s (+2.57 / +1.39 / −1.93 / +0.39 m, 358 spray) give the logged numbers exactly; with the
    packed solve, still water is unchanged, the hump −0.16 %, the P3 boat +2.58 / +1.56 / −1.94 / +0.42 m.
  - **The narrow band (P-D)** (`--band CELLS`): particles live only down to that many cells under the calm level;
    every cell under the band is water with no particles. Its velocity is the grid's own, carried from the last step
    semi-Lagrangian through the box move (`K_DEEPADVECT`; calm sea beyond an open side, damped in the sponge band
    like the particles); faces at the band's bottom blend the particles' sums with it, weighted by what the
    particles leave missing of a full face. Particles that sink under the band die; water that comes up into the
    band's bottom row is seeded like the new sea at the sides: one random point per sub-cell, kept if tracing it back
    along the grid's velocity puts it under the band, with the grid's velocity. At 3 m (6 cells) the boat box holds
    557 000 particles instead of 1.2 million, the level and the look hold, and the packing improves (the back third
    of the turning box 9.39 → 8.36 particles per cell, the open issue left by P4: the cull is not needed). At 2 m the
    stern trough is clipped (−1.13 m against −1.55 m): the surface cannot go below the band.
  - **48-byte particles** (`--pbytes 48`): position and alive flag, velocity, the APIC matrix in half floats. Same
    look within the noise.
  - **Sorting less often** (`--opensort N --apron 1`): between sorts each tile's window follows the tile's centre
    through the box's moves since the sort, one cell wider in x and z for the particles' own drift; particles
    refilled since the sort go to the grid by atomics (`K_P2G LOOSE`). The water is bit-identical to sorting every
    step (fixed-point sums do not depend on order). Every 4 steps is the cheapest; at 30 Hz every 4 still beats
    every 2 (the windows spill more, the sort costs more).
  - **Pressure**: 10 sweeps instead of 20 hold the look and the level (−96 mm against −105 mm away from the hull).
  - **The cull** (`--cull N`, at most N particles per cell, applied by the sort): small gain (0.3 ms at 12) and it
    halves the white dots (spray 274 → 202): the dense spots it thins are where water is thrown. Left off.
  - **Less air** (`--air 3`, `--air 2`): 0.5–0.9 ms on the P4 box, 0.07 ms on a small one; 2 m makes more spray
    hit the top. Left at 4 m.
  - **The box around the hull** (ahead / behind / sides, m; the P4 box is 15 / 35 / 18 for the 20 m boat): straight
    runs keep their bow wave, side trough and stern down to 8 / 20 / 9, though the V wake's arms leave through the
    sides sooner, and the bow wave grows 0.1–0.2 m as it nears the front band; at 6 / 15 / 7 the bow wave piles into
    the front band as a noisy red block (spoiled). **While turning, the small boxes spoil the bow wave**: it swings
    to the outer side into the damping band, which holds the water back: bow +2.77 m at 8 / 20 / 9 and +2.01 m at
    10 / 25 / 12 against +1.67 m. With a weaker sponge (rate 1/s or none) the turning bow wave is right again
    (+1.84 / +1.67 m) but water piles up in the box (level +167 / +243 mm) and the stern changes: the small box needs
    a better open side (damping the height towards the calm sea as well as the velocity, or a far-field height
    field), not a tuned sponge. For the milestone.
  - **30 Hz** (`--hz 30`): a step costs about what a 60 Hz step costs, so the cost per 60 Hz frame halves (on average:
    the frame that steps pays it all unless the step is split over two frames). The look changes at the bow: a
    choppier bow wave with bigger bursts of white dots, and the stern trough is shallower (−1.35 m against
    −1.59 m). Left switchable for the user's look check.
  - **Coarser cells** (P-H, one point, `--dx 0.75 --band 4`, the P4 box): 1.38 ms, but the bow wave is a smooth
    mound with almost no spray (19 particles), the side wash 0.66 m: the blobby look this work is meant to replace.

  Boat at 10 m/s; "cuts" = `--band 6 --pbytes 48 --opensort 4 --apron 1 --iters 10`; heights are means over the last
  4 s (bow / side / stern low, high); ms per 60 Hz step, and per 60 Hz frame on average:

  | Run | Box (m) | Particles | Bow / side / stern | ms per step | ms per frame | Look | Picture |
  |---|---|---|---|---|---|---|---|
  | P4 as committed | 70 × 43.5 | 1.20 M | +1.74 / +1.04 / −1.57, +0.34 | 15.6 | 15.6 | reference | [P4](img/proto-p4-boat-10-open.png) |
  | Exact cuts only | 70 × 43.5 | 1.20 M | +1.67 / +0.92 / −1.55, +0.36 | 10.3 | 10.3 | same | |
  | + band 3 m | 70 × 43.5 | 557 k | +1.82 / +1.14 / −1.50, +0.38 | 7.09 | 7.09 | same | |
  | + band 2 m | 70 × 43.5 | 360 k | +1.73 / +1.05 / −1.13, +0.24 | 5.99 | 5.99 | stern clipped | |
  | + 48-byte particles | 70 × 43.5 | 1.20 M | +1.57 / +0.89 / −1.63, +0.33 | 8.74 | 8.74 | same | |
  | + sort every 4 | 70 × 43.5 | 1.20 M | identical water | 7.60 | 7.60 | same | |
  | + 10 sweeps | 70 × 43.5 | 1.20 M | +1.57 / +0.94 / −1.63, +0.37 | 9.12 | 9.12 | same | |
  | + 30 Hz | 70 × 43.5 | 1.18 M | +1.58 / +1.03 / −1.43, +0.37 | 10.2 | 5.09 | bow changes | |
  | **cuts** | 70 × 43.5 | 557 k | +1.64 / +0.99 / −1.59, +0.38 | **4.36** | 4.36 | same | [cuts](img/proto-p6-boat-10-cuts.png) |
  | cuts, turning 0.25 rad/s | 70 × 43.5 | 584 k | +1.65 / +0.99 / −1.57, +0.76 (P4: +1.67 / +0.96 / −1.57, +0.70) | 4.34 | 4.34 | same | [turn](img/proto-p6-boat-10-turn-cuts.png) |
  | cuts, 30 Hz (sort every 2) | 70 × 43.5 | 556 k | +1.56 / +1.03 / −1.37, +0.37 | 5.11 | 2.55 | bow changes | |
  | cuts, box 10 / 25 / 12 | 55 × 31.5 | 311 k | +1.64 / +0.94 / −1.59, +0.46 | **2.45** | 2.45 | wake arms cut sooner | [10/25/12](img/proto-p6-boat-10-box10.png) |
  | the same, turning | 55 × 31.5 | 330 k | +2.01 / +1.20 / −1.57, +0.77 | 2.48 | 2.48 | bow wave +20 % | |
  | the same, 30 Hz | 55 × 31.5 | 307 k | +1.66 / +0.98 / −1.35, +0.42 | 2.45 | **1.23** | bow changes | [30 Hz](img/proto-p6-boat-10-box10-30hz.png) |
  | the same, 30 Hz, turning (sort every 2) | 55 × 31.5 | 318 k | +1.53 / +1.04 / −1.58, +0.77 | 2.63 | 1.31 | bow changes | |
  | cuts, box 8 / 20 / 9 | 48 × 25.5 | 216 k | +1.80 / +1.17 / −1.55, +0.44 | **1.75** | 1.75 | bow +0.15 m, arms cut | [8/20/9](img/proto-p6-boat-10-box8.png) |
  | the same, turning | 48 × 25.5 | 230 k | +2.77 / +1.78 / −1.57, +0.82 | 1.77 | 1.77 | **spoiled** | [turn 8/20/9](img/proto-p6-boat-10-turn-box8.png) |
  | the same, 3 m of air | 48 × 25.5 | 215 k | +1.75 / +1.06 / −1.49, +0.46 | 1.67 | 1.67 | as 8 / 20 / 9 | |
  | the same, 30 Hz | 48 × 25.5 | 213 k | +2.00 / +1.19 / −1.34, +0.45 | 2.05 | 1.02 | bow changes | |
  | cuts, 0.75 m cells (band 4 cells, 3 m) | 70 × 43.5 | 170 k | +1.55 / +0.66 / −1.67, +0.28 | 1.38 | 1.38 | **blobby**, no spray | [0.75 m](img/proto-p6-boat-10-dx075.png) |

  Where the time goes, ms per step: P4: move box 2.71, solid 0.24, sort 4.05, particles to grid 2.26, grid and
  divergence 0.27, pressure 3.07, gradient and extrapolation 0.45, grid to particles 2.43, refill 0.09. Cuts on the
  P4 box: sort 0.31, deep grid 0.20, particles to grid 1.09, grid and divergence 0.28, pressure 1.11, gradient and
  extrapolation 0.43, grid to particles 0.84, refill 0.10. Cuts in the 48 × 25.5 m box: 0.12, 0.08, 0.43, 0.12, 0.48,
  0.18, 0.30, 0.05. The grid passes (pressure and the face passes) are now half the cost and scale with the box's
  cells, not its particles.

  Other scenes with the cuts (P4 box sizes): raft-13 6.22 → 2.57 ms per step (bow +1.71 → +1.44 m, side +1.13 →
  +1.07 m, stern −1.47 / −1.54 m); the raft in a 30 × 23.5 m box costs 0.97 ms, but its level away from the hull
  falls to −646 mm (the troughs fill the small box). Jetski-30 (0.25 m cells, four steps per frame; band 2 m, sort
  every 2): 15.3 → 6.9 ms per step, the same heights (+0.41 / +0.62 / −0.88, +0.76 m against +0.38 / +0.59 / −0.90,
  +0.75 m), but 28 ms per frame: the jetski's cells and steps are for the resolution sweep (P-H).

  **What it says (the agent's reading; the user's look check is pending):** with the P4 box the cuts keep the look
  and bring the boat from 15.6 to 4.4 ms per step, about three times the 1.5 ms proposed. The rest has to come from
  the box's size or the step rate. A 55 × 31.5 m box gives 2.45 ms with the straight look but a 20 % higher bow wave
  in turns; at 30 Hz it is 1.2 ms per frame on average, within the budget, if the 30 Hz bow is acceptable. A 48 ×
  25.5 m box gives 1.75 ms at 60 Hz but spoils turns until the open sides are better. So about 1.5 ms per frame
  looks reachable with 30 Hz steps (or a better open side for the small box at 60 Hz), not with the P4 box at 60 Hz.
  Pictures to look at: [cuts](img/proto-p6-boat-10-cuts.png) against [P4](img/proto-p4-boat-10-open.png) (should
  look the same), [10/25/12](img/proto-p6-boat-10-box10.png), [10/25/12 at 30 Hz](img/proto-p6-boat-10-box10-30hz.png),
  [8/20/9](img/proto-p6-boat-10-box8.png) and [8/20/9 turning](img/proto-p6-boat-10-turn-box8.png) (spoiled).
- 2026-12-14, **the user's choice after P6's cost cuts:** the next steps use the cuts (narrow band 3 m, 48-byte
  particles, sort every 4 steps, 10 sweeps), the boat's box 10 m ahead, 25 m behind and 12 m to each side
  (55 × 31.5 m), stepping at 30 Hz. They are now the defaults of `FluidBox.exe follow`: the raft keeps its P4 box,
  the jetski keeps 60 Hz with four substeps, a 2 m band and sorting every 2 substeps (30 Hz is not tried for it);
  `--p4 1` gives P4's defaults. Checked: the default boat run gives the same water as the 30 Hz row of the table
  (same heights, same 306 829 living particles); its cost measured 2.65 ms per step this time against 2.45 ms
  before (repeat runs spread by about 8 %), 1.3 ms per 60 Hz frame on average. Known costs of this choice, from the
  table: the bow wave is choppier with bigger bursts of white dots and the stern trough shallower than at 60 Hz,
  and the V wake's arms leave the box sooner.
- 2026-12-14, **P5 planned: spray, foam and bubbles (P-F)**, after Ihmsen et al. 2012, on the grid instead of SPH
  neighbours, in the step after grid to particles (`--white 1`, the default; `--white 0` gives the water of P6
  unchanged and the old white squares):
  - **Where white water starts (two passes over the cells).** (1) Per cell: the water fraction (particles / 8, a
    water cell with no particles 1, air 0), the cell-centre velocity, and for a surface cell (water with an air
    neighbour) the normal from the fraction's gradient. (2) Per water cell with particles, three potentials, each
    clamped between two thresholds to 0..1 (Ihmsen's Φ): **trapped air**, the velocity differences with the 26
    neighbour cells, weighted up where they close in (Ihmsen's ‖v_ij‖ (1 − v̂_ij·x̂_ij) W); **crest**, on surface
    cells moving out of the surface (v̂·n̂ ≥ 0.6), the curvature Σ (1 − n̂_i·n̂_j) W over convex neighbours;
    **kinetic energy** ½ v², which scales both. New secondary particles per cell and step:
    particles × Φ_k (k_ta Φ_ta + k_wc Φ_wc) Δt, the fraction drawn at random. (3) **Detached water**: a cell with
    particles but air under it or at most two water neighbours (the white squares so far) sheds spray at k_det per
    particle per second, with its velocity. New particles start at random points in the cell with the grid's velocity
    and a small random spread.
  - **The secondary particles** (32 bytes: position, life, velocity, kind), many more and much smaller than the water
    particles; the water does not feel them. A ring pool (`--whitepool`, 256 k): new ones overwrite the oldest slots,
    so the pool needs no packing; they also die when they leave the box or enter the hull. Each step they move with
    the box like the water, then are classified by the water fraction where they are: **spray** in air (ballistic,
    gravity and air drag), **foam** at the surface (carried by the water's velocity, fading over its life),
    **bubbles** under it (pulled along by the water, rising at about 0.3 m/s). Foam ages at full rate, spray and
    bubbles at a quarter.
  - **Drawing (`Render.cs`).** Spray as small soft white dots blended over the picture; foam as white in the surface
    colour from a per-column foam amount (with a little from bubbles just under the surface); a new top-down panel
    of white water (foam white, bubbles cyan, spray yellow); the side slice shows the water particles dimmed and the
    secondary particles in the slab (bubbles white, foam yellow, spray orange). The water particles are no longer
    drawn as squares.
  - **Scenes:** `follow` defaults for the boat at 10 m/s straight and turning (`--turn 0.25`), the raft at 13 m/s, the
    jetski at 30 m/s; and the closed-box `hull` scene with the flat bow at 13 m/s, where a crest curls over. Cost of
    the three passes measured with the game closed.
  - **What the user should look for:** white water at the bow and along the sides, a foam trail behind that fades,
    spray thrown from the bow wave, no foam on calm water away from the hull and its wake, nothing at rest.
- 2026-12-14, **P5 built** (`K_WHITEPHI`, `K_WHITENORMAL`, `K_DIFFUSE`, `K_WHITEEMIT` in `Fluid.hlsl`; drawing in
  `Render.cs`; every setting an option of `hull` and `follow`, [README](../../tools/fluidbox/README.md)). The water is
  unchanged: every scene gives the P6 heights to the centimetre with white water on or off (the water never reads the
  secondary particles).
  - **Setting the sources.** Each run prints the potentials' percentiles over the moving water cells. On the boat at
    10 m/s: trapped air median 11, 99 % 30; kinetic energy median 17 J/kg (5.8 m/s), 99 % 97 J/kg; crests are few
    (58 cells, the 0.5 m cells smooth them), median 0.3, 99 % 1.8. Ihmsen's clamps were set from those: trapped air
    10..30, crest 0.2..1, kinetic energy 5..30 J/kg (water slower than about 3 m/s makes nothing); 10 secondary
    particles per water particle and second from trapped air, 20 from crests, 10 from detached water; foam lives
    0.5..5 s. The first guesses (clamps from the paper's ranges, 20 per second) made 190 000 a second, whitened the
    whole wake and overflowed the pool. Now the boat makes about 15 000 a second and keeps about 60 000 alive.
  - **Fixes found while setting it up**, so they are not made again:
    1. The detached-water source fired on calm water: a lone particle poking into the cell above a calm surface is
       "detached". Every source is now scaled by the kinetic-energy factor (as in Ihmsen's formula); calm water makes
       nothing.
    2. New particles born at a random point of a surface cell often start in its air part and fall as spray: white
       dots lying on the water. Trapped air and crests now place them in the cell's water part (as Ihmsen seeds
       around the water particles); detached water anywhere in its cell.
    3. Velocities read from the grid near the hull mixed in the faces the hull closes, which carry the hull's speed
       (30 m/s for the jetski). The water's velocity is now read through the faces' open parts.
    4. Linear air drag (0.6/s) let the jetski's spray fly 30 m ahead and rain foam over the whole box. Spray now has
       quadratic drag with a terminal speed of 8 m/s (spray clumps; single drops are slower).
  - **Results** (game closed; ms per step, 30 Hz for the boat and the raft, 60 Hz with four substeps for the jetski;
    foam cover is the mean foam drawn into the surface, 0..1, along the hull, then behind the stern by 5 m bins to
    25 m, then calm water outside the Kelvin wedge from the bow):

    | Scene | Without | With | Made per s | Living (spray / foam / bubbles) | Foam cover: hull; behind 0-5 … 20-25 m; calm | Picture |
    |---|---|---|---|---|---|---|
    | boat-10 | 2.42 | 2.84–2.96 | 15 k | 3.3 k / 47 k / 11 k | 0.29; 0.42, 0.24, 0.12, 0.06, 0.04; 0.06 | [boat-10](img/proto-p5-boat-10.png) |
    | boat-turn | 2.43 | 2.87 | 16 k | 2.7 k / 39 k / 11 k | 0.23; 0.23, 0.19, 0.17, 0.14, 0.09; 0.16 (the curved wake leaves the wedge) | [turn](img/proto-p5-boat-10-turn.png) |
    | raft-13 | 2.62 | 3.07–3.11 | 20 k | 6.2 k / 41 k / 7.6 k | 0.38; 0.34, 0.28, 0.28, 0.16, 0.10; 0.05 | [raft-13](img/proto-p5-raft-13.png) |
    | jetski-30 | 6.87 | 7.71–7.78 | 52 k | 18 k / 33 k / 17 k | 0.08; 0.35, 0.35, 0.37, 0.40, 0.41; 0.04 | [jetski](img/proto-p5-jetski-30.png) |
    | hull, flat bow, 13 m/s (P3 closed box) | 7.65 | 8.33 | 35 k | 6.5 k / 66 k / 28 k | 0.38; 0.25, 0.26, 0.16, 0.10, 0.06; 0.11 | [flat bow 13](img/proto-p5-boat-box-13.png) |
    | boat at rest, 8 s | | | 0 | 0 | 0 everywhere | |

    Where the white water's time goes on the boat: the cell passes 0.13 ms, moving the 256 k pool 0.16–0.20 ms,
    sources 0.10 ms: about 0.45 ms per 30 Hz step, 0.22 ms per 60 Hz frame on average. A 128 k pool gives the same
    picture and saves 0.04 ms (the jetski needs 70 k living, so 256 k stays). The jetski pays it on all four
    substeps; once per frame would do (not tried).
  - **What the pictures show** (the agent's reading; the user's look check is pending). New panel: a top-down map of
    the white water (foam white, bubbles near the surface cyan, spray yellow); the side slice now shows the water dim
    and the secondary particles. Boat-10: white water at the bow and along both sides, spray around the bow wave, a
    foam trail behind the stern that thins over the 25 m to the box's end, bubbles under the stern; calm water stays
    clear. The turn: the trail curves with the track, the outer side whiter. Raft-13: a wide white bow, a broken foam
    trail. Flat bow at 13 m/s: the wall of water at the bow is white, bubbles carried under and along the sides.
    Jetski: a narrow white track; the spray of the plowing hull (held 0.5 m deep at 30 m/s) lands as a light speckle
    of foam over much of the box, half of it from the simulation's own thrown water (without that source the calm
    cover is 0.02). Limits: the foam is a per-column amount drawn into the surface (no thickness, no texture); spray
    is drawn as soft dots in a plain renderer; crests rarely trigger at 0.5 m cells, so most white comes from trapped air; the foam trail ends where
    the box ends (25 m behind the boat, 2.5 s at 10 m/s), so how it fades further back is for the milestone.

- **2026-12-27, the rest of P6 and P7 (on Linux, FluidBox through Proton's Wine).**
  - **Rest on a swell (P-B).** `--swell SCALE`: the hull rides seven waves as one piece (the plane that fits the swell
    under it); in the box it is cut into 2.5 m slices, each at its height over the swell below it (up to 0.13 m at
    scale 1, 0.40 m at 3). At first this failed in two ways, both there since P3–P4:
    1. **The level sank** by 0.3 m around the hull in 12 s (with or without the narrow band). A top cell weighed the
       same with one particle or eight, so any level within one cell was in balance and nothing brought stirred-out
       water back. Now the air cell above the water gets the pressure that fits the fill of the cell below it, over
       3 × 3 columns (`--surf`, `K_DIVERGENCE SURFQ`).
    2. **Jets shot out from under the hull** after 10 s or more (22.6 m/s once). A lifted slice opens a thin layer
       under its bottom; a cell there that held no particle counted as air at pressure 0, 1.5 m under water. Empty
       cells right under the hull with no open air beside them are now water (`--roof`, `K_FLUIDMARK ROOF`).

    With both (now defaults of `follow`): fastest water 0.1–0.7 m/s, no white water at scale 1 and 3, level +25 mm
    after 60 s, not growing.
  - **The fixes change the moving boat, towards the finer grid.** Boat-10 in a 50 × 31.5 m box, means over the last 4 s
    of 10 s:

    | Cells | Fixes | Bow | Side | Stern | Spray |
    |---|---|---|---|---|---|
    | 0.5 m | without | +1.54 m | +1.05 m | −1.62 / +0.55 m | 192 |
    | 0.5 m | with | +2.05 m | +1.24 m | −1.63 / +1.02 m | 544 |
    | 0.25 m, 2 substeps | without | +3.02 m | +1.61 m | −1.58 / +1.04 m | 10472 |
    | 0.25 m, 2 substeps | with | +2.81 m | +2.06 m | −1.62 / +1.24 m | 15081 |

    The bow at 0.5 m is still about 0.8 m lower than at 0.25 m.
  - **A limit found:** the sort takes 1 048 576 keys (cells rounded up to tiles). The 55 × 31.5 m box at 0.25 m has more,
    and its water silently vanished. It is an error now.
  - **Cost** (game closed, one run at a time, ms per 30 Hz step). The boat without the fixes, P5's own settings, costs
    3.70 here against 2.84–2.96 logged in P5, so compare these with each other only. Not looked into: Wine, or the
    desktop, which used 23 % of the GPU.

    | Scene | Cells | ms per step |
    |---|---|---|
    | boat-10, without the fixes | 0.5 m | 3.70 |
    | boat-10 | 0.5 m | 3.73 |
    | boat-10 | 0.35 m | 10.6 |
    | boat at rest on a swell (hull faces every step) | 0.5 m | 3.93 |
    | raft-13 | 0.5 m | 4.08 |
    | frigate-12, bow only, 38 × 64 m box | 1 m | 1.29 |
    | frigate-12, same box | 0.5 m | 8.66 |

    At 0.25 m the boat took about 50 ms per step, measured with the game open and two runs at once.
  - **Frigate-12.** 80 × 20 m, 5 m draft; the box holds the bow and the hull leaves through its back. 1 m cells give a
    broad white bow wave about 6 m high that wets the deck (7 m above the water). Seen: in a box reaching 14 m to the
    sides the wave was cut off square; 22 m is better, but its end still shows from above.
  - **P7, the look** (`Look.cs`, `Shaders/Look.hlsl`; `--look VIEWS`, `--film VIEW`). The panels drew a blurred 0.5 m
    height field, which hid most of what the simulation does. Now: the surface is the particles' isosurface at 0.25 m,
    so crests overhang; the sea of long waves and ripples goes on past the box, which fades into it over 5 m; the water
    absorbs and scatters light, mirrors the sky and the hull, and is paler where bubbles are; foam is a map in world
    axes (0.125 m), broken up into cells and threads as it thins, which stays behind when the box has moved on; spray
    is drawn as many small drops with motion blur, and mist. What was tried and left out: more smoothing of the
    surface (tears thin water). Foam that follows its particles slowly left the front of the bow wave bare (a boat at
    10 m/s is a metre further after 0.1 s): it now comes at once and goes slowly.
  - **What drawing costs:** 41 ms for a 960 × 540 picture with 4 samples a pixel (marching the rays 32 ms, spray 4.9,
    surface 3.2), and 0.55 ms per simulated frame for the foam map. This is a reference for the look, not a renderer
    for the game: there the surface has to become a mesh or a depth pass drawn by the plugin's own water shader.
  - **Pictures:** [boat-10](img/proto-p7-boat-10.jpg), [turning](img/proto-p7-boat-10-turn.jpg),
    [at rest on a swell](img/proto-p7-rest-swell.jpg), [raft-13](img/proto-p7-raft-13.jpg),
    [frigate-12](img/proto-p7-frigate-12.jpg), [jetski-30](img/proto-p7-jetski-30.jpg). The agent's reading: the bow
    wave, the wash and the wake read as water; weak are lumps at the edge of thin water, spray on the hull's sides that
    looks like dots, and the jetski's trail, which is too solid a white.
