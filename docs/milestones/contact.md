# Contact: where the water meets people, ships and land

Asked for by the user on 2026-12-30: "improving the contact between water with characters, grids and voxel. This white ribbon
foam does not cut anymore." No milestone of its own number: like [the sea's surface](sea-surface.md) it goes beside
[M8](m8-hull-water.md), before the release (M9).

**Status:** planned 2026-12-30. The waves and foam of ships without the simulation (step 3) are built offline, their foam made thicker and livelier the same day; since then they are in the plugin,
first for one ship at a time (`HullDetail` Light), now for up to eight (C10; four boats at once played in the game the same day, `fleet`). Played in the game (`lightwave`): it costs 10 fps beside a boat where the simulation costs 19. The user accepts the look ("Lgtm", 2026-12-30). Since the same day a cheap variant is on with the presets Low and Medium, and four light ships cost 6 fps instead of 12; played on those presets the same day (`presets`). The other steps are not begun.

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
- **C10. Every ship near the player gets the light water, not one** (the user, 2026-12-30: "You'll make it show for all ships?"). The simulation is one box at one ship because of what it
  costs. The light water needs no box: the grid of waves can lie round the camera, all ships push into the same one, and their waves cross. The transforms cost the same for any number of ships; each ship adds what tells
  the grid where her hull is, and her drops. For that a flat map of how deep she goes at each cell should do in place of the hull's volume, which the game reads for one ship at a time.
  Where the simulation runs, it keeps its ship and the others get the light water.
  **Built otherwise, the same day:** each ship keeps a grid, box, foam map and drops of her own, as the one ship had them, and the sea adds them up. One grid of 128 m round the camera would lose the wake of a ship that is 100 m off, a larger one the
  waves of a small ship; and what was there needed no new look. The price: a step for each ship instead of one for all. [How it is spent](#all-ships).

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

**Step 3: ships without the simulation** (C7). The look is built offline, and since 2026-12-30 it is in the plugin ("Put it ingame"): the list `HullDetail` has a third value, Light, before Normal and Fine
(planned were three values of `HullWater`; that stays a checkbox, so that settings saved before keep their meaning). Light runs the kernels of `HullLightCS.hlsl` in the simulation's place on the same hull volume, box, height patch, foam map and spray list.
No preset sets it yet.
First for one ship, beside the simulation, to see that it looks as offline; then for all of them (C10): the cost of one, three and eight ships decides how many get it. The setting `OtherShips` (0 to 7, the presets 4 and on Ultra 7) says how many
besides the first. The scene `fleet` sails four boats at once.
Which preset gets it is decided by its cost there; planned is Medium, and Low if it stays within 2 fps. The scene `lightwave` takes both in turns from the same places, with the frame rates of both and of neither. If it fails it
switches off alone, like the simulation.

**Step 3b: people and small craft.** The same waves on a finer grid round the camera, pushed by the list of C6. First only the cost, then the look offline (a person who
wades, swims and stands still; a craft of 4 m); then the scene `contact` with the same.

**Step 4: wet sides** (C9), if the user wants them.

**Step 5: every preset, the cost and the docs.**

## Ships without the simulation

Built offline 2026-12-30: `ClientPlugin/Shaders/HullLightCS.hlsl` and `Render/LightLay.cs`, which the game and the prototype share; `tools/fluidbox/LightWater.cs`; `fluid.py follow --light 1 --look top,bow,side --draw game`.
In the game `Render/LightShip.cs` runs it for one ship and `Render/Fleet.cs` for all of them.

- **It fills what the simulation fills:** the raw heights of the height patch and the pool of drops. Everything drawn from them is the same code.
- **Waves:** a grid of 256 x 256 cells (0.5 m, as the simulation's) as a sum of waves. Each goes at its own speed as in deep water, worked out exactly in the spectrum, 30 steps a
  second, so the wake has the right shape at every speed. The grid follows the ship by a turn of each wave, which blurs nothing.
- **What pushes it:** the hull's draft over each cell. The sea is raised 4 m ahead of the bow, falls behind the corner of a blunt bow, and falls in at the stern. The three strengths were
  fitted to the simulation's heights; they go by speed and draft, not by the boat.
- **The bow surges:** in the simulation water climbs the bow, leans over, falls ahead and climbs again, every 2.5 to 3 s at 10 m/s. Here a clock does it (2.7 x speed / g seconds, never quite
  regular): it moves the raised water ahead of the bow and times the jets.
- **Foam:** drops thrown where the hull pushes water and where the stern tears it. At a blunt bow they shoot up the wall, fall ahead and ride with the ship in a white heap with a round edge; at a
  pointed one (the shader measures which it is) they leave along its sides. Drops that land bounce in lumps where there is foam already, and foam on steep water hops. In a turn most of it goes to
  the outer side. Some go under as bubbles, the rest lies on the sea and gathers into streaks.
- **White water moves the sea:** it boils a little, and before a wall it holds up a lip. The sea under the hull is not shown: it takes the height beside her, or a lump stands at the stern.

Tried first and dropped: a layer of shallow water (one speed for all waves gives a wedge like a shock and no trough at the sides; agreement under 0.1).

How well it agrees with the simulation, where 1 is the same (heights: the mean over 4 s; foam: smoothed over 1 m, one moment):

| | Heights | Foam | Foam on the sea, simulated and light |
|---|---|---|---|
| Boat, 10 m/s | 0.88 | 0.85 | 592 and 522 m2 |
| Boat, 5 m/s | 0.77 | 0.87 | 67 and 53 m2 |
| Boat, 10 m/s, turning | 0.81 | 0.67 | 544 and 465 m2 |
| Launch with a pointed bow, 10 m/s | 0.90 | 0.82 | 168 and 176 m2 |
| Raft, 13 m/s | 0.88 | 0.87 | 908 and 817 m2 |
| Skiff, 8 m/s | 0.81 | 0.66 | 281 and 187 m2 |
| Frigate, 12 m/s (not used for the fit) | not compared | not compared | 1441 and 1114 m2 |

How lively it is, the boat at 10 m/s over 6 s (simulated and light): 6900 and 5400 drops drawn, 1.05 and 0.97 m up on average at the bow, going up and down by 0.23 and 0.24 m; the sea beside her
moves by 0.115 and 0.100 m, before the bow by 0.094 and 0.053 m. Before the bow surged it moved by 0.001 m and the drops stood at 0.40 m.

GPU time on the GTX 1050 Ti, the boat at 10 m/s, all measured offline the same day: a step 3.43 ms simulated and 0.40 ms light, 30 a second; for each picture 0.68 and 0.21 ms. Worked out from that, not
measured in the game: at 73 fps the light water's own work takes about 2 fps where the simulation's takes about 10. Drawing the waves, foam and spray comes on top. The spray is not the same for both: the light water had
7000 drops in the air at the end where the simulation had 4500, and the tool took 3.7 ms to draw them instead of 2.6 (at 4 samples a pixel; the game draws it differently).

What it cannot do, against the simulation: the water of the bow wave never curls over, only its drops do; at 5 m/s the drops stay low (0.05 m against 0.74); the pointed bow lacks the thick white lip the
simulation has along its sides; the skiff has a third less foam, the frigate a quarter less; nothing for ships that sink, fall in, or have a hole.

![Left the simulation, right without it: the boat from above and from its bow, a pointed bow, the skiff from above, a big ship](img/contact-light-ships.jpg)

### All ships

- **Which:** those within 200 m of the camera that touch the sea, are at least 6 m long and go faster than 2.5 m/s; of more than `OtherShips` the fastest, widest, nearest. One that stops keeps her place for 5 s, until her waves have run out. What hangs on a
  larger ship by a rotor or a connector is no ship of its own (`HullShape.Others`, `FollowedShip`).
- **The first ship** gets the simulation, or the light water with `HullDetail` Light or Simple. When another becomes the first one, her waves run out on one side while they rise on the other, and her foam stays.
- **Steps:** 30 a second for each ship, 15 when she is more than 60 m off, 10 while nothing of her water is on the screen; at most two ships step in one frame, the most overdue first. With more than that to do the steps get longer and nobody stands still.
- **The cheap variant** (`HullDetail` Simple, set by Low and Medium): the same waves and foam with 20 steps a second, without spray in the air and bubbles seen from below. On all presets a ship more than 60 m off is made that way, too. It is no grid of its own, so a ship goes from one to the other without a seam.
- **In the sea:** the waves and foam of each lie in one layer of two stacks of pictures (`Fleet.hlsli`, t32 and t33). The shader looks at a ship's layer only inside her box and her foam map, so seven ships far apart cost little more than one.
- **The mod's flat wake foam** is left out at each of these ships and stays at all others. The hiding holds on for a quarter of a second: the render side says anew in each frame which ships have foam, and a sprite the mod makes in
  the moment in between would show for a whole second.
- **Memory:** 12 MB for the stacks and 11 MB for each ship, given back 30 s after the last one is gone.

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
- At most eight ships at once get waves. The waves of two ships cross by adding up; neither hull bounces the other's off, and no ship rides on them.
- In the game the light water does nothing for a ship that sinks or falls in, and rooms that flood get their water by its level only.

## Progress log

- **2026-12-30, planned.** Read: `ShoreFoam` and the soft edge in `WaterPS.hlsl`, the mod's `WaterPhysicsComponentCharacter`, `SplashWatch`, and the game pictures
  of the scenes `shore`, `openboat`, `boat`, `shipshadow` and `boatwindow`. The pictures of people show splashes, not somebody standing or wading: that part goes by the code.
- **2026-12-30, ships without the simulation, offline.** C7 decided by the user. Built and compared as told [above](#ships-without-the-simulation). On the way: `follow` had not compiled since the falling ships of M8 step 7e (`FELL` was
  only known to real hulls); mended, and the offline tests now run it. The big ship's foam stopped dead along her side at first: she threw so many drops that the pool overwrote them after 1.5 s; now a drop stands for more
  area on a bigger ship. Two runs of the simulation itself differ as much as before and after these changes, so those left it alone. Asked whether it looks realistic, the answer was: from above and from afar yes, close up not yet.
- **2026-12-30, thicker and livelier foam, offline.** The user: "improve the foam first, make it thicker and livelier". The simulation was measured over time first, not only at one moment: that showed the surging bow, which the light water
  did not have at all. On the way: with more drops the pool of 65536 overwrote the wake's foam after 3 s, so it has 131072 now. A lip meant for the water before the bow pressed the sea down wherever it was white, and the waves agreed less
  than before (the launch 0.92 to 0.74) until that was found. The offline test now also counts the drops in the air. The user asked whether all ships will get it: C10.
- **2026-12-30, in the plugin, not played.** The user: "Put it ingame". `HullFluid` runs either water and gives back the buffers of the other; each has its own kernels, compiled only when wanted, and its own failure. New against the
  prototype: a ship that goes sideways is as long as she is wide, the grid comes round softly when she turns back, and nothing shows of a ship whose deck is well under. Checked offline: all 187 shaders compile; with the shared code the six
  boats agree with the simulation as before (the boat at 5 m/s 0.76 instead of 0.77); with the hull stored as the game stores it the waves are the same (`--field 4`; the tool had not given the light kernels that volume at first and showed
  other waves); `field` checks where the ship lies in her box and that the waves stay with the still water (5 mm in 20 s of turning). The scene `lightwave` is written and has not run.
- **2026-12-30, played once (`lightwave`, passed, but it proved less than it should).** The light water runs in the game: nothing at rest, waves and foam under way, a step 0.61 ms where the simulation takes 3.78, the water's time right,
  11 MB instead of 61, no error in the log. At the same place of the course the pictures look close to those of `bowwave` from the same day; the simulation's foam is wider beside the bow. **The test itself was wrong:** it sailed the boat
  round a flat circle of 300 m while the planet curves away, so she hung up to 1.5 m too high on its far side, out of the water. The pictures taken in turns show the light water with the boat nearly in the air and the simulation with her deep,
  and the frame rates in turns (light 73.2, simulated 63.2, none 74.8) mean nothing. A single reading, with her still 0.3 to 0.4 m deep: 69 fps with the light water, 81 a moment after it was switched off. The sea took 5.3 ms a frame instead of
  3.0 then: drawing the foam and spray costs far more than the light water's step, and that part is the same for both kinds. The 2 fps worked out above leave it out. Since then the test boat follows the planet, `lightwave` and `presets`
  fail when she leaves her waterline, and `lightwave` also measures the light water without its spray.
- **2026-12-30, played again, the boat 1.5 m deep all the way (`lightwave`).** Four turns each, 9 s of foam before each, 1440 x 900 on the GTX 1050 Ti, settings as High:

  | Water at the ship | fps, the middle of four | each | the sea's GPU time a frame |
  |---|---|---|---|
  | none | 74.4 | 73.6 to 76.0 | 3.98 ms |
  | light | 64.2 | 59.6 to 65.2 | 5.50 ms |
  | light, without spray | 63.4 | 62.0 to 66.8 | 5.77 ms |
  | simulated (Normal) | 55.2 | 54.4 to 59.2 | 5.63 ms |

  The light water costs 10 fps, the simulation 19. Its own work is a small part of that: 0.72 ms a step against 3.95, 30 a second, so 0.3 ms a frame against 2.1. The rest is the sea, which takes 1.5 ms more to draw where there are waves and foam, as
  much as with the simulation. The spray costs nothing that shows. So Low cannot have it within 2 fps as it is; what could make it cheaper is drawing the sea around a ship.
  The run failed on one check, wrongly: "a nearly black strip along the hull" counted the seams of the boat's armour in its shade, in a picture without any ship's water. It counts only what touches the water now, with a lower limit: 0.02 % where clean
  pictures have up to 0.008 and a strip painted in, 2 px high along half the hull, has 0.032. Not played with that yet; the pictures of all three runs of today pass it.

![In the game, left the simulation, right the light water: from ahead, from behind, from above](img/contact-light-game.jpg)

- **2026-12-30, foam and waves cheaper to draw, offline, not played.** The user: "make it cheaper first, but keep the look". `fluid.py surface --ship` draws the game's own sea shader with a boat's water that `follow --dump 1` wrote down, light
  or simulated: both go through the same code, so both gain. Over six views at 1440 x 900 on the GTX 1050 Ti the ship's share of the sea was 0.98 to 3.0 ms a frame, most where one looks along the wake.

  | The sea's drawing, ms | no ship | before | now |
  |---|---|---|---|
  | beside her, 5 m up | 2.50 | 4.83 | 3.41 |
  | astern, 4 m up | 2.50 | 5.51 | 3.59 |
  | near her side, 2.5 m up | 2.32 | 4.89 | 3.14 |
  | over her, 26 m up | 3.74 | 6.84 | 5.31 |
  | 60 m off, 8 m up | 2.31 | 3.29 | 2.95 |
  | in her wake, 1.8 m up | 2.18 | 5.03 | 3.24 |

  Of what the ship adds, 59 % is gone (14.8 to 6.1 ms over all six). What did it, by size:
  - *The pattern of foam is made once* (`Render/FoamPattern.cs`): cells, threads, heaps, grain and ripples were about 70 random numbers for each pixel, now four looks into a texture of 20 m that repeats. Every scale of the old pattern goes into 20 m a
    whole number of times, so it is the same foam with other random numbers. Read as finely as a pixel is wide and long on average: by its length alone the threads went soft at a flat angle.
  - *What falls into the sea* has its own shaders (`NO_FALLS`, `SeaParts.Falls`): the code for rings of splashes and falling ships cost 0.1 to 0.3 ms on every frame without any. The pictures are the same to the pixel.
  - The wave heights are read by the card's own filter, not blended by hand (0.09 ms).

  Without a ship the sea costs the same as before and its seven pictures are the same to the pixel; a splash and a room the sea bursts into, which draw the same foam, look as before. Worked out from the game's numbers above, not measured there: 64 fps beside the boat should become about 68 with the light water, 55 about 58 with the simulation. On the way: the test
  scene had never told the shader how large a texel of the foam map is, so its foam had no pattern at all; the smaller cost it had shown until now was not that of real foam.

![Offline, left before, right now: beside her, astern, low in her wake](img/contact-foam-baked.jpg)

- **2026-12-30, the cheaper foam played once (`lightwave`, passed): it works in the game, the gain in fps is not proven.** Same boat, place and turns as the run before it:

  | Water at the ship | fps before | fps now | each now | the sea's GPU time before | now |
  |---|---|---|---|---|---|
  | none | 74.4 | 70.6 | 68.0 to 74.0 | 3.98 ms | 4.68 ms |
  | light | 64.2 | 63.8 | 58.8 to 66.4 | 5.50 ms | 5.60 ms |
  | light, without spray | 63.4 | 64.6 | 63.6 to 67.6 | 5.77 ms | 5.39 ms |
  | simulated (Normal) | 55.2 | 56.2 | 55.6 to 58.0 | 5.63 ms | 5.37 ms |

  Beside the boat the frame rate is the same as before within what it wanders by. What the ship costs against no ship fell from 10 to 7 fps (light) and from 19 to 14 (simulated), but this time the sea *without* a ship was 0.7 ms slower, and that is
  most of it. Why is not known: offline that sea costs the same in the old and the new shaders, also with the dry rooms' code, and the run before also had one stretch of 4.55 ms between others of 3.8 to 4.0. Two runs cannot tell a gain of 3 to 4 fps
  from that; old and new would have to take turns within one run, and the plugin has no switch for it. No error in the log; the pattern of foam was ready after 0.9 s, on its own thread. The check for a black strip at the hull, mended after
  the last run, passed (0.007 %). How the foam looks is for the user to say.

- **2026-12-30, every ship, offline** ("All ships, make foam and waves show at every ship", and "Don't forget to remove the watemrod foam from them"). Built as told [above](#all-ships): `HullShape.Others`, `FollowedShip`, `LightShip`, `Fleet`, `Fleet.hlsli`; `HullFluid` is only the
  simulation again. GTX 1050 Ti, 1440 x 900, the sum of six views at a boat under way:

  | Ships with light water | 1 | 2 | 4 | 8 |
  |---|---|---|---|---|
  | the sea's drawing | 22.64 ms | 23.11 ms | 24.28 ms | 25.88 ms |

  - With one ship the picture is that of before (0 to 3 pixels of 1.3 million differ by more than 8 steps of 255), at the same cost; without any it is the same to the pixel. Eight ships cost at most 0.94 ms more in one view, from above. A first version went through the ships twice, once for the
    waves and once for the foam, and cost 0.35 to 0.6 ms in each view with one ship.
  - Ships that lie far apart on the screen make the shader with a ship's code cover most of it: that costs 0.4 to 0.55 ms on a sea with no ship in it, about 2 to 3 fps at most.
  - A step costs 0.47 ms offline and, as measured in the game for one ship, about 0.7 there. Worked out from that, not measured: each ship within 60 m takes about 2 % of the frame rate, further off 1 %; four others near a simulated one 5 to 7 fps at 55, drawing included.
  - Half as many steps for ships far off change little (the boat at 10 m/s for 6 s, 30 and 15 a second): heights -0.85 to 0.49 m in both, foam 437 and 447 m2, drops in the air 8600 and 9600.
  - Found on reading the code again: the mod's wake sprites would have come through now and then, as the render side takes back which ships have foam for a moment of every frame. The hiding holds on for 15 ticks now. Whether it does what it should at every ship is for the game to show (`fleet`).

![Offline, left only one ship with waves and foam, right all of them: from above, and 60 m off](img/contact-all-ships.jpg)

- **2026-12-30, every ship, played in the game (`fleet`, passed at the first run).** Four boats of 22 x 8 m in one circle at 8 to 12 m/s, seen from 52 m up, 1440 x 900 on the GTX 1050 Ti; three turns, the middle one:

  | Water at the ships | fps | each turn | the sea's GPU time |
  |---|---|---|---|
  | none | 60.8 | 56.8 to 61.2 | 6.73 ms |
  | one light | 53.6 | 51.6 to 56.4 | 7.51 ms |
  | all four light | 48.8 | 48.4 to 51.2 | 7.97 ms |
  | one simulated | 48.4 | 48.4 to 48.8 | 7.57 ms |
  | one simulated, three light | 43.6 | 41.6 to 44.8 | 8.35 ms |

  - Three more ships cost 5 fps, with either kind at the first; four light ships cost what one simulated ship costs. The view from high up is a dear one: compare within the table.
  - Each boat had the water the settings say. The light water kept the game's time (1.006, 30 steps a second). No error in the log.
  - One of the mod's own wake sprites, made at each boat, was gone wherever a boat had our foam, and as the mod made it at the others and 700 m off. That was one sprite for each setting; `fleet` has since a check of every tick for five seconds, which has not run. The boats are moved by the test, not by
    thrusters, so the mod makes no wakes there by itself: a ship under her own power at over 10 m/s has not been looked at.
  - Not a fault: with one ship only, the picture from above also has a little foam at another boat's bow. The camera had just moved, and she had become the first ship 0.2 s before.
  - How it looks is for the user to say.

![In the game: no water of ours at the ships, one ship, all four from above and from near](img/contact-fleet-game.jpg)

- **2026-12-30, cheaper, and a cheap variant** ("test a fast ship and see if it's possible to optimize", "If it continues expensive, make a cheap variant for low settings, and use it on [...] distant ships too").
  - *The same picture for less, offline:* a step of a light ship costs 0.28 ms, 0.40 to 0.45 before: only cells near a pushing hull are gathered, noise is made only where water churns, and half of the columns are mirrored. A ship's code is drawn only where her foam can lie: 34 % of the
    screen for a boat that goes almost straight, 54 before; nothing is won in a tight turn. Heights and foam are the same.
  - *Fewer steps* change nothing one can measure: 30, 20 and 10 a second give 435, 443 and 438 m2 of foam and the same heights.
  - *The cheap variant* (`HullDetail` Simple): 20 steps a second and no spray. Low and Medium have it now, where ships had no water of ours at all. Ships over 60 m off have it on every preset, with 15 steps, and 10 while nothing of them is on the screen.
  - *Tried and dropped:* a pass that gathers all ships' waves and foam before the sea ([decisions.md](../decisions.md)).
  - *In the game* (`fleet`, passed; the same view as in the table above, three turns, the middle one):

  | Water at the ships | fps | each turn | the sea's GPU time | fps lost, and in the run before |
  |---|---|---|---|---|
  | none | 58.8 | 56.4 to 60.8 | 6.77 ms | |
  | one light | 56.4 | 56.0 to 56.8 | 7.18 ms | 2, before 7 |
  | all four light | 54.8 | 52.4 to 54.8 | 7.33 ms | |
  | all four simple | 52.8 | 52.8 each | 7.38 ms | |
  | all four light, no spray | 52.0 | 52.0 to 57.2 | 7.33 ms | |
  | those three together (nine turns) | 52.8 | 52.0 to 57.2 | | 6, before 12 |
  | one simulated | 48.8 | 48.4 to 53.2 | 7.21 ms | 10, before 12 |
  | one simulated, three light | 48.0 | 46.4 to 48.8 | 7.45 ms | 11, before 17 |

  - The three ways with four ships draw nearly the same thing from up there, as most boats are over 60 m off: what they differ by is chance, 3 to 5 fps from turn to turn. The GPU's clock says the same of the gain: the steps of four ships take 0.75 ms a frame, 1.41 before, and
    they add 0.6 ms to the sea, 1.2 before. That is worth 4 to 5 fps; the rest may be the spray that is no longer drawn at far ships, or chance.
  - With one ship near the camera the steps took 0.38 ms a frame light and 0.20 ms simple (`fastship`).
  - Steps a second in the game: 30 near, 15 far off, 10 out of view, and the water kept the game's time in each (1.01, 1.01, 1.02). None of the 1200 wake sprites made in five seconds showed at the boats.
  - *A fast ship* (`fastship`, 15 m/s, a ship of the game's physics): the mod made 8 to 15 wake sprites of its own at a time; none showed with light, simple or simulated water, 6.7 without ours. **But the test was wrong:** the game's physics had her going sideways while she moved ahead, so our water was made
    for a ship that slides, and those pictures say nothing about the look. Mended, with a check that both agree; **not played since**. Offline at 15 m/s she makes 786 m2 of foam, 488 at 10 m/s, and waves as high.

![In the game: four light ships, and the same with the cheap variant](img/contact-cheap-game.jpg)

- **2026-12-30, the fast ship again, and all presets, in the game** (`fastship`, `presets`: both passed).
  - *At 15 m/s*, now going the way her physics say (0.5 m/s apart at most): foam round the bow and a wide trail, alike in light, simple and simulated. Of the mod's own wake (2 to 9 sprites at a time) none shows with any of the three; without ours 6 do.
  - *Low and Medium* have waves and foam at the ship now. They cost 6 fps on Low (96 to 90) and 11 on Medium (74 to 63).
  - *The spray that vanishes* some 80 m off is a few pixels at the bow there.
  - *11 fps on Medium were too many*, and the reason holds for all presets: the unused code for water in a flooding room, at each boat with a hold. It is left out now while nothing floods ([performance.md](../performance.md)). Offline a ship's water adds 0.8 ms on Medium, 2.4 before, with the same picture.
    Played the same day (`presets`, `flooding`: both passed): beside the moving boat 78 fps on Medium, 63 before, 57 on High (55), 48 on Ultra (42), 91 on Low (90). A room that begins to flood, for which the shader changes, drains and fills again looks as the day before.

![In the game at 15 m/s: the mod's own wake, light, simple, simulated; from above, near, astern](img/contact-fast-game.jpg)
