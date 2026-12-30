# Contact: where the water meets people, ships and land

Asked for by the user on 2026-12-30: "improving the contact between water with characters, grids and voxel. This white ribbon
foam does not cut anymore." No milestone of its own number: like [the sea's surface](sea-surface.md) it goes beside
[M8](m8-hull-water.md), before the release (M9).

**Status:** planned 2026-12-30. The waves and foam of ships without the simulation (step 3) are built offline; nothing is in the game.

**Deliverable:** No white ribbon. Foam at an edge comes and goes with the water that makes it: it runs up a beach and stays behind as
lace, slaps at a wall, and gathers where somebody wades. A person and a small craft make ripples.

**Done when:** The user says a beach, a boat at rest, a pillar and a wading person look right in the game, the cost is within
section 5, and with `Contact` off the sea looks exactly as before.

![Today, in the game: a shore, and two test boats at rest](img/contact-today.jpg)

## 1. What is wrong today

`ShoreFoam` in `WaterPS.hlsl` makes all of it, for land, ships, trees and people alike, from **one number: how deep the point behind the
water lies**.

1. **It is always there.** Its line (`line0`) is `exp(-depth / 3.5 cm)`, at least a third white on a dead calm sea. A boat at
   rest wears a white belt.
2. **It is as wide everywhere.** 3.5 cm of depth is a thin stripe on a wall and 30 cm of ground on a beach that rises 12 in 100. Only its
   bubbles vary along the shore; the line does not.
3. **It is painted on the wall, not on the water.** The depth is that of the hull's face seen through the water, so the foam climbs the
   face. Foam floats: it belongs on the surface, beside the wall.
4. **It does not know that the water moves.** The mod's swell lifts and drops the sea, and the waterline runs up and down a beach with
   it. The foam is the same on the way up and on the way down; a sine of 7 s stands in for the waves.
5. **It does not know that the thing moves.** Somebody who wades has the same thin line round the legs as a post. The Water Mod only
   makes a splash as a character goes under or comes up, and D27 (M8) one as they fall in.
6. **The water begins softly at a wall.** It fades in over 60 cm of view through the water. That suits a beach; at a steel hull it looks like
   mist.

Low has none of this: no refraction, no shore foam, a hard edge. That stays.

## 2. Facts this plan relies on

1. **How fast the sea rises at a point costs nothing to know.** The mod moves its noise by the same amount along all three axes, by
   `WaveSpeed` each tick (`WaterSnapshot.WaveTimerAt`). So the rise in m/s is `(Swell.x + Swell.y + Swell.z) * WaveParams.x * rate`, with
   `rate = WaveSpeed * ticks per second * WaveScale * 0.01`. The pixel shader has `Swell` already, and `WaterParams.z` is free: it is
   written, but no shader reads it.
2. **How fast that is.** With waves 1 m high, speed 0.04 and scale 3, worked out offline with noise of the same kind (2026-12-30, not
   measured in the game): the sea rises at 0.09 m/s (root mean square), 95 % of the time below 0.16; one rise and fall takes about
   12 s, and in 20 s it covers 0.7 m. On a beach that rises 12 in 100 the waterline then runs at 0.7 m/s and over some 6 m of
   sand. **The waves on the beach are there already; the foam does not show them.**
3. **How steep the thing behind is** comes from the derivatives of the point behind (`bed0`), without another texture. Wrong for a pixel or two along
   an outline.
4. **Who is near the water** is known: `SplashWatch` follows people and grids up to 6 m within 120 m, with place, speed and how far
   they are in. Ships from 6 m get the simulation (D7, D8 in M8), one at a time, and only while they move, fall in or go under.
5. **Slots:** all of b0 to b13 are taken in one stage or another. On the pixel stage t1 is free while the sea is drawn (searched in
   the shaders 2026-12-30; check the table in [architecture.md](../architecture.md#gpu-resources-and-slots) again when building).

## 3. Design decisions

- **C1. One measure drives all of it: how fast the waterline runs along the thing.** `run = (rise of the sea - rise of the thing) /
  steepness`, plus how fast the thing pushes into the water. A wall in a slow swell gives 0.1 m/s: next to nothing. A beach gives
  0.7: foam. Someone wading gives 1 to 2 on the side they walk to. So walls, beaches and people need no rules of their own.
- **C2. Running up makes foam, running down leaves it.** On the way up a front goes with the waterline, thick at its edge and ragged. On the way down
  there is no line, only lace that opens and thins until the next wave. The waterline itself stays the mod's: an independent
  swash made it drift and was dropped (M4), and is not coming back.
- **C3. Foam lies on the water.** At a wall it goes by the distance to the wall along the surface, not by the depth of the wall.
- **C4. At rest there is nothing.** No line, no belt. No dark line either: the user saw M6's as a fault.
- **C5. At a wall the water begins at once** (about 5 cm), on a beach softly as now, and in between by the steepness.
- **C6. What moves tells the shader.** A list of up to 16 people and grids at the surface: place, size, velocity. Without it a boat that rides the swell would
  get the foam of a pier.
- **C7. Ships, people and small craft get waves and foam without the simulation** (decided by the user, 2026-12-30: "You can add ripples and foam for ships, no
  problem. This will be used for people without power for hull volumetric sim. But, they need to look similar to the hull simulation."). On 2026-12-13 waves in a height
  map had been dropped, because they cannot overturn or throw spray. They still cannot: this is the cheaper level of the same thing, for graphics cards that cannot pay for
  the simulation, and the simulation stays what High and Ultra have. How it works: [below](#ships-without-the-simulation).
- **C8. Beside a ship with simulated water, the simulation wins:** the new foam gives way where the box's foam map is.
- **C9. Wet sides** (a hull or a suit dark and shiny for some seconds where the water was) are the last step and the user's choice. Wet *sand* was built twice in M4 and the
  user took it out, so sand is left alone.

## 4. Steps

Each ends as in [workflow.md](../workflow.md): shader check, build, tests, docs, a commit `Contact step K: ...`. Only step 1 is
laid out in full; the others are fixed in what they build and how they are checked, and get written out once its look is accepted.

**Step 1: the look, offline.** No game run.

1. New `ClientPlugin/Shaders/Contact.hlsli` (into `ShaderSet.Files`): the foam by C1 to C5, with the noise and bubbles
   `ShoreFoam` has. `ShoreFoam` stays as it is, for `Contact` off.
2. `WaterPS.hlsl`: the steepness beside `bed0`; the call and the soft edge (`edgeT`) choose between the old and the new way.
3. `WaterRenderer`: `WaterParams.z` = the rate of fact 1, negative with `Contact` off. No new constants.
4. `tools/fluidbox/SurfaceScene.cs`: `surface --contact 1`: a beach, a flat beach, a pillar, a boat at rest and a swimmer's eye near a beach, each at six
   moments of one wave, before and now. The tool must move its swell and fill in the rate as the game does.
5. Cost against the old foam on the same views.

*Gate:* the user judges the pictures. If the look is wrong it is changed here, where a try costs no game run.

**Step 2: in the game.** The setting `Contact`, the list of C6, the debug view `Contact` (the measure of C1 as colours, last in
`WaterDebugView`). New scene `contact` in `tests/wms`: films of a beach, a pillar, a boat at rest and one riding the swell, with the setting on and
off; checks that off is the sea of before and that a boat at rest has no foam.

**Step 3: ships without the simulation** (C7). The look is built offline and waits for the user's word (progress log). Then in the game: `HullWater` gets three
values, off, light and simulated; light runs the kernels of `HullLightCS.hlsl` in `HullFluid`'s place on the same hull volume, box, height patch, foam map and spray list.
Which preset gets it is decided by its cost there; planned is Medium, and Low if it stays within 2 fps. The scenes `boat` and `openboat` with it, beside the simulation. If it fails it
switches off alone, like the simulation.

**Step 3b: people and small craft.** The same waves on a finer grid round the camera, pushed by the list of C6. First only the cost, then the look offline (a person who
wades, swims and stands still; a craft of 4 m); then the scene `contact` with the same.

**Step 4: wet sides** (C9), if the user wants them.

**Step 5: every preset, the cost and the docs.**

## Ships without the simulation

Built offline 2026-12-30: `tools/fluidbox/Shaders/HullLightCS.hlsl`, `LightWater.cs`; `fluid.py follow --light 1 --look top,bow,side --draw game`.

- **It fills what the simulation fills:** the raw heights of the height patch and the pool of drops. Everything drawn from them is the same code.
- **Waves:** a grid of 256 x 256 cells (0.5 m, as the simulation's) as a sum of waves. Each goes at its own speed as in deep water, worked out exactly in the spectrum, 30 steps a
  second, so the wake has the right shape at every speed. The grid follows the ship by a turn of each wave, which blurs nothing.
- **What pushes it:** the hull's draft over each cell. The sea is raised 4 m ahead of the bow, falls behind the corner of a blunt bow, and falls in at the stern. The three strengths were
  fitted to the simulation's heights; they go by speed and draft, not by the boat.
- **Foam:** drops thrown where the hull pushes water and where the stern tears it. Before a blunt bow they go with the ship for a moment, white up to a round edge; at a pointed one they leave
  along its sides. Some fly up as spray, some go under as bubbles, the rest lies on the sea and gathers into streaks.

Tried first and dropped: a layer of shallow water (one speed for all waves gives a wedge like a shock and no trough at the sides; agreement under 0.1).

How well it agrees with the simulation, where 1 is the same (heights: the mean over 4 s; foam: smoothed over 1 m, one moment):

| | Heights | Foam | Foam on the sea, simulated and light |
|---|---|---|---|
| Boat, 10 m/s | 0.83 | 0.82 | 592 and 468 m2 |
| Boat, 5 m/s | 0.78 | 0.73 | 66 and 58 m2 |
| Boat, 10 m/s, turning | 0.77 | 0.65 | 543 and 473 m2 |
| Launch with a pointed bow, 10 m/s | 0.92 | 0.88 | 170 and 173 m2 |
| Raft, 13 m/s | 0.82 | 0.76 | 906 and 672 m2 |
| Skiff, 8 m/s | 0.84 | 0.59 | 283 and 208 m2 |
| Frigate, 12 m/s (not used for the fit) | not compared | not compared | 1452 and 1475 m2 |

GPU time on the GTX 1050 Ti, the boat at 10 m/s, both measured offline the same day: a step 3.38 ms simulated and 0.24 ms light, 30 a second; for each picture 0.67 and 0.16 ms. Worked out from that, not
measured in the game: at 73 fps the light water takes 1 to 2 fps where the simulation takes about 11. Drawing the waves, foam and spray comes on top and is the same for both.

What it cannot do, against the simulation: the bow wave never curls over and its foam lies flat, like a carpet, where the simulation's is a heap; less spray stands at the bow; in a turn the inner side is
too white; the skiff's foam gathers elsewhere; nothing for ships that sink, fall in, or have a hole. On film it is steady where the simulation surges and settles, and a small white lump stands at
the stern.

![Left the simulation, right without it: the boat from above and from its bow, a pointed bow, a big ship](img/contact-light-ships.jpg)

## 5. Cost and settings

- **Budget:** at most 2 fps on High on the user's GTX 1050 Ti (76 fps on the open sea, 2026-12-30: 0.35 ms), and nothing more on the open sea with nobody
  near. Steps 1 and 2 replace foam that is paid for already, so they should cost close to nothing; the map of step 3 is the part to
  watch. These are goals, not measurements.
- **Setting:** `Contact` under "Transparency", on from Medium, off on Low. The existing `Foam` slider scales it.
- **If it fails** it switches off alone and the old foam comes back.

## 6. Verification

| Scene | Expected |
|---|---|
| Boat at rest, calm sea | A clean line where hull and water meet; no white, no black, no mist |
| Boat riding the swell | The same |
| Pillar or pier in the swell | A little broken foam as the water slaps up, gone as it falls |
| Beach, 3 m up, 20 s | Foam runs up with each wave, stays as lace, thins, and the next wave comes over it |
| Shore 100 m off | No ribbon; patches that change |
| A person standing in the water | Nothing but the water's own slap |
| A person wading or swimming | Foam in front, ripples spreading, a short trail |
| A ship under way | As before: the simulation's foam, no second line |
| `Contact` off | The sea of `8bb3ad7`, to the pixel offline |

## 7. Known limitations

- The far side of a hull gets no foam at its foot while the hull hides that edge from the view: the shader only knows what lies behind the water.
- Ripples will not bounce off hulls or the shore at first. The light waves know no shore: they go on as over deep water.
- No foam at the shore from under water, as today.
- One ship at a time gets waves, simulated or light; the others only foam.

## Progress log

- **2026-12-30, planned.** Read: `ShoreFoam` and the soft edge in `WaterPS.hlsl`, the mod's `WaterPhysicsComponentCharacter`, `SplashWatch`, and the game pictures
  of the scenes `shore`, `openboat`, `boat`, `shipshadow` and `boatwindow`. The pictures of people show splashes, not somebody standing or wading: that part goes by the code.
- **2026-12-30, ships without the simulation, offline.** C7 decided by the user. Built and compared as told [above](#ships-without-the-simulation). On the way: `follow` had not compiled since the falling ships of M8 step 7e (`FELL` was
  only known to real hulls); mended, and the offline tests now run it. The big ship's foam stopped dead along her side at first: she threw so many drops that the pool overwrote them after 1.5 s; now a drop stands for more
  area on a bigger ship. Two runs of the simulation itself differ as much as before and after these changes, so those left it alone. Asked whether it looks realistic, the answer was: from above and from afar yes, close up not yet.
