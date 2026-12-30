# Known issues

What is accepted as it is, what is still to do, and what was built but never checked in game. Collected from the
milestone logs on 2026-12-05. When an item is fixed or checked, remove it here and log it in its milestone.

## Known limitations accepted for v1

(Section 11 of the old PLAN.md.)

- Airtight rooms and the inside of open boats are dry since [M8 step 4](milestones/m8-hull-water.md#progress-log) (tested in the
  game with one room and two open boats). The sea still shows inside a hull with a gap wider than a quarter of a block under the
  waterline, and in one made of several grids (a rotor, a piston or a connector between them): each grid is looked at alone.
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

- **The sea's new surface:** played four times on 2026-12-27. Through a window the strip of sea above the waterline was darker than
  the water below it (0.69 of it); since 2026-12-28 it is as bright, only bluer; in the open air it never was darker ([sea-surface.md](milestones/sea-surface.md#still-open)).
- **The eye just under the surface:** the dark strip at eye level and the straight edge above it (seen in the game on 2026-12-28) are fixed and
  did not show again in the scene `waterline` the same day ([sea-surface.md](milestones/sea-surface.md#the-eye-at-the-surface-2026-12-28)).
- **A white line at eye level,** one pixel high and up to 200 long, now and then, with the eye a few centimetres over the water: fixed and played on 2026-12-28, not seen again
  in 50 pictures ([sea-surface.md](milestones/sea-surface.md#the-white-line-at-eye-level-2026-12-28)).
- **The sun's shadow maps cost more than they should:** `ShadowCascadeSkipPatch` has the game draw all of them while the sea is drawn, for the shadows on it. In the game that took
  about 6 fps on the open sea and 8 under water, nothing in a dry room (2026-12-28). Not looked into yet: some of them may not be needed, above all under water.
- **Clouds are not mirrored:** the game keeps them out of its sky maps.
- **Particles and billboards under water are not dimmed** (M6, candidate for M9). Ground and dust particles (for
  example the debris kicked up when walking on the seabed) are drawn after the volume pass and keep their full
  brightness and colour. Options: run the volume pass after particles (it would then also dim the mod's bubbles and god
  rays, which are meant to stay), or tint and darken GPU and billboard particles under water with a patch on their
  shading. Glare and light beams are already handled (M7).
- **M7 is not closed** ([still to do](milestones/m7-local-lights.md#still-to-do)): cost sweep (c) in daylight with no
  lights; a decision on the underwater glow's cost (~2.6 ms over M6); the auto-exposure question below.
- **Shore foam look**: a white ribbon, the same everywhere, on ships and people too. The user wants it replaced (2026-12-30): planned in [contact.md](milestones/contact.md).
- **Cost over budget** for Medium, High and Ultra ([performance.md](performance.md)).
- **Watch item from M1**: the G-buffer SRV slots are reset before the atmosphere pass, which rebinds them. No visible
  problem so far.
- **PluginHub manifest** values are still the template's `TODO`s (M9).

## Not yet verified in game

Built, but the user has not reported on these yet. Check them, then log the result in the milestone and remove the
line here.

- **The sea drawn in two steps** (2026-12-28, [sea-surface](milestones/sea-surface.md#the-sea-itself-cheaper-2026-12-28)): played on open sea, beach, a boat, a dry room, with lamps at
  night and from below. Still to see: a second planet's sea in view.
- **Splashes of small things** (2026-12-29, [M8, D27](milestones/m8-hull-water.md#progress-log)): played in the game the same day and on 2026-12-30 (scene `splash`); passed the second time, without the mod's puff; the user found
  nothing strange in the films. At night by lamps (scene `splashnight`, 2026-12-30): dark bars in the spray, black drops and dirty foam against the lamps; gone when played again the same day. By hand: a meteor, a body, another player, a splash beside a ship's bow wave.
- **Choosing another preset** for the first time stands still for one or two seconds (2026-12-30, scene `presets`); most likely the graphics driver making the shaders ready. Afterwards it does not, nor after a restart of the game with the same shaders.
- **On Low a ship's shadow on the sea** was a dark blue patch with a hard edge (2026-12-30, scene `presets`). Soft since the same day, as from Medium up ([why](milestones/sea-surface.md#the-same-on-low-2026-12-30)): gone in the game, over deep water (`presets`) and over 5 and 8 m (`shallowlow`).
- **Bubbles under water do not show from above** (2026-12-30, scene `fromabove`): the clouds under a splash and beside a ship are only drawn for an eye in the water (`HullBubbles`). From above one sees the foam that lies on the sea, and where bubbles are only paler water, painted on the surface: a flat, milky patch
  without depth, plainest some two seconds after a person fell in, when the foam is gone and the column of bubbles is still there. Beside a ship under way the foam covers most of it.
- **A ship newly found in a swell taken for a falling one** (2026-12-30): she got the water of a fall instead of her bow wave for some seconds. Fixed; the scene `presets` found the boat anew 11 times the same day and never took her for a falling one.
- **A ship that falls into the sea** (2026-12-29, [M8, D28](milestones/m8-hull-water.md#progress-log)): played in the game three times on 2026-12-30 (scene `shipfall`, passed). The user found one thing strange: the
  mod's particles that fall from her before she touches. They came of the test's lifting and are gone. Her wave beyond the box (D29) cannot be told from the sea's own there.
- **Water bursting into a room** (2026-12-28, [M8, D22](milestones/m8-hull-water.md#progress-log)): played in the game, `flooding` passes; the dark shapes over the sky at the top of a
  window that water splashes up were gone in the last runs, with the window's clear
  side in and with its dark side in. The user has not judged it yet.
- **A gap between the sea and the water of a flooding room** (2026-12-29, reported by the user, [M8, D25](milestones/m8-hull-water.md#progress-log)): played in the game the same day (scene `waterhole`: a stationary grid with
  a hole at the waterline, from inside and outside, while the sea runs in and once it is calm). The sea and the jet met in the middle; flat pale panels were left at the hole's sides during the burst, over the whole hole while it
  calmed, and a flat band under a sharp line once it was calm. The first two are gone in the second run. The band is the
  shadow of the wall on the water: worked out from the sun and the wall's height, its edge lies on the line in the picture. Not a fault.
- **Foam in the shade is too dark** (2026-12-29, seen in the shadow of `waterhole`'s wall): darker than the water around it and purple, where foam should be paler than water in any light. It takes the sky's light from the game's
  map of it, times the game's factor for that; the water mirrors the sky at the strength one sees it. Not fixed.
- **Inside the hold of a ship that sinks** (2026-12-29, scene `sinking`, [M8](milestones/m8-hull-water.md#progress-log)): the dry floor under a black ceiling is gone in the second run. That run showed the full hold turn from dark to bright
  at once and the sky in the water's underside: both gone in the third run. That one showed a full hold dry for some seconds once the simulation had ended, and still the jagged teal piece over the hole:
  both gone in the fourth run. Still there: up through a hold's churned water bright plates show several times over, in torn layers. Cause not known.
- **Holed ships do not sink in the Water Mod by how full they are**: a room that is not airtight loses all of its lift at once. That is the mod's physics, which this plugin leaves alone; the scene `sinking` adds it for the test only.
- **An explosion that takes a large part of a ship** (2026-12-29, asked by the user, [M8](milestones/m8-hull-water.md#progress-log)): found by reading the code, fixed and checked offline: a part that
  broke off, or a ship whose middle moved by more than 3 m, was full of sea at once; a second hit made the rushing water vanish in one frame. The scene `blast` was played three times the same day. In the last
  the second hit came while she flooded, took 155 blocks and broke her in two, and a part of 28 blocks kept its rooms. But as she broke, the rushing water and all foam were gone within 0.2 s: now they run out over what is left
  of her (played the same day). The foam that leaves stood too long, as one white sheet with straight edges: it fades sooner now (played). In one picture of that run
  a black octagon stood over the wreck for less than 0.3 s: the game's glow around a pixel without a number in it. Its source is not found; the plugin's shaders cannot put one out any more. Left: after a later hit, a room that is more than an eighth full only rises; one room at a
  time is simulated, the others only rise; parts of less than 20 blocks have no rooms. At the hole's edge the sea has thicker foam than the water inside.
- **A ship went down through a flat sea** (2026-12-29, asked by the user, [M8, D26](milestones/m8-hull-water.md#progress-log)): only the water at a hole was simulated, nothing once the holds were full. The sea around all of her is
  now, while she goes under. Played the same day (`filmsinking`, `filmblast`), look not yet confirmed by the user. It started anew when she nearly stopped half way, and came too late after an explosion:
  both fixed and played the same day.
- **Straight edges and teeth in the churned sea** (2026-12-29, seen in the films): fixed. The teeth did not show in the next film (`filmblast`); dense foam right before a hole has not come up in the game since, so its edge is checked offline only.
- **The sea before a holed hull boiled up white once** (2026-12-29, `filmsinking`), all over the simulation's box within 0.25 s, just as the hold was full. The cause is not known; it did not happen offline, in the scene `sinking` or when `filmsinking` was played again; if it does, compare `frames/steps.csv` of that run with the calm one's ([M8](milestones/m8-hull-water.md#progress-log)). It no longer ends in a straight line, and its heights fade as she sinks.
- **A very long ship that sinks** (2026-12-29, `filmliner`, 200 m): as the water around all of her takes over, the sea draws back from the deck it already covered and runs in anew; white stains lie on the dry deck ahead of it; and her stern goes under with hardly any foam ([M8](milestones/m8-hull-water.md#progress-log)). Fixed; none of the three showed when `filmliner` was played again the same day, and the user confirmed the look.
- **No foam from under water** (2026-12-29, reported by the user): the sea's underside showed no foam at all, and the water no bubbles. Both are there now ([M8](milestones/m8-hull-water.md#progress-log)); played the same day (`filmdiver`, `filmsinking`). Shore foam still does not show from below: it lies on 10 to 35 cm of water.
- **The bubble cloud under a sinking ship looks drawn** (2026-12-29, seen in `filmdiver`): upright curtains before her hull and straight upright edges, as every spot of the flat map was drawn straight down; a fine grain of dots near the surface; and the foam on the underside was pale behind it. Drawn anew the same day from the simulation's own bubbles ([M8](milestones/m8-hull-water.md#progress-log)) and played (`filmdiver`): none of the three came back. Left: streams a little like balls of cotton on her shaded side, and a soft, rather straight edge at the cloud's side for a second.
- **The sea before a hole looked flat** (2026-12-29, reported by the user): foam now drifts in with the current. Checked offline, not played yet.
- **Glass and water** (2026-12-28, [M8, D23 and D24](milestones/m8-hull-water.md#progress-log)): played three times. The tint of a window from under water in a closed room, a cockpit's canopy
  under water, windows turned either way and a transparent LCD were right in the last run's pictures; the user has not judged them yet. Daylight on the ceiling of a dark room that is
  full to the sea's level, and a pale slab on its water when the window's dark side is in, were gone in the last run. Not looked at in the game since: a flooded room that is open to the sky (its water must stay bright).
- **A ship's shadow on the sea was several shifted copies of itself** (2026-12-29, reported by the user, [sea-surface](milestones/sea-surface.md#one-shadow-of-a-ship-2026-12-29)): fixed; one shadow in the scene `shipshadow`
  (2026-12-29). Its sharp, still edge on the seabed (the user, 2026-12-29) is soft now and moves with the waves ([sea-surface](milestones/sea-surface.md#a-soft-shadow-on-the-seabed-2026-12-29)):
  played in the game, and the user finds both good (2026-12-29). Left: on the floor of a dry hold below the sea's level the edge of the sunlight moves a little, too, which it should not.
- **The sea's underside ended in a straight edge** 20 to 30 m off, with the eye about 2 m under water (2026-12-28, [M8](milestones/m8-hull-water.md#progress-log)): fixed, checked offline only. Look at it from 1 to 5 m under.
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
