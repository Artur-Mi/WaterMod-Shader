# Water Mod Shader: plan

Status (2026-12-28): M0–M7 built. M7 has a few cost checks left before it is closed. M8 (hull water) has begun:
the bow wave is drawn (`HullWater`, on from High since 2026-12-28, on Low and Medium in a cheap variant since 2026-12-30); so are the foam trail and the spray; the user has not confirmed the look. M9 (hardening and release) is not planned step by step yet.
Targets: Space Engineers 1.210.014, the Water Mod (Steam Workshop 2200451495; the copy studied here is V3.22), a Pulsar
client plugin.

This file is the roadmap: the goal, the milestones and where each one stands. Everything else is in
[docs/](docs/README.md).

## Goal

Replace how the Water Mod's sea is **drawn** (not how it behaves) with a real water surface rendered inside Space
Engineers' own HDR pipeline, so that it:

- is lit by the same sun, shadows, sky reflections, fog and atmosphere as terrain and ships;
- has per-pixel waves whose large swell matches the surface the mod's physics floats ships on;
- is see-through near the shore (seabed visible, colour going from turquoise to deep blue with depth), reflective at
  grazing angles, with foam at shores and wave crests;
- looks right from a boat deck, from 10 km up, from orbit, and from underwater;
- has a bounded GPU cost with quality presets, and never leaves a player without water if something breaks.

Not in scope: buoyancy or physics, anything server-side, network sync (this is client-only visuals), and the mod's
splashes, bubbles, fish and sounds, which stay as they are (but for its puffs where the plugin draws a splash, M8 step 7d).

Why the mod's sea looks the way it does, the prior art and the design: [docs/design.md](docs/design.md).

## Milestones

Each milestone ends with something visible in game. "Built" means the code is in and compiles; "verified" means the
user checked it in game. Each file holds the milestone's deliverable, its "done when", its plan (M7 on) and its
progress log.

| # | Deliverable | Status | Details |
|---|---|---|---|
| **M0** | Scaffold, logging, settings, water data bridge and snapshot, debug drawing | ✅ done 2026-12-03, verified in game | [m0-scaffold.md](docs/milestones/m0-scaffold.md) |
| **M1** | Water pass hook, CDLOD mesh, flat sea with depth, the mod's sea hidden, on/off setting | Built 2026-12-03, verified in game except the 30-minute soak | [m1-flat-sea.md](docs/milestones/m1-flat-sea.md) |
| **M2** | HLSL port of the mod's waves with the lattice split, analytic normals, smooth timer | Built 2026-12-03, parity verified in game | [m2-waves.md](docs/milestones/m2-waves.md) |
| **M3** | The game's sun, shadows, sky light, Fresnel and fog; detail waves; crest foam | Built 2026-12-03, partly verified in game | [m3-lighting.md](docs/milestones/m3-lighting.md) |
| **M4** | Scene copies, refraction, absorption and scattering, shore fade and foam, caustics | Built 2026-12-04, partly verified in game | [m4-transparency.md](docs/milestones/m4-transparency.md) |
| **M5** | Screen-space reflections, sub-surface glow, quality presets, GPU timing | Built 2026-12-04, cost measured in game; visuals not yet confirmed | [m5-reflections-presets.md](docs/milestones/m5-reflections-presets.md) |
| **M6** | Underwater: surface from below, Snell's window, underwater volume pass | Built 2026-12-04, partly verified in game | [m6-underwater.md](docs/milestones/m6-underwater.md) |
| **M7** | Ship, station and character lights on and under the water | Built 2026-12-04, each step checked in game; cost sweep (c) and the underwater glow cost still open | [m7-local-lights.md](docs/milestones/m7-local-lights.md) |
| **M8** | Hull water: bow wave, wash, foam and spray from a fluid simulation that follows the hull | Step 1 measured in game, step 2's look accepted by the user, step 3 (real ships' hulls, a debug view) tested in game 2026-12-27 (scene `hullshape`), not yet confirmed by the user; step 4 (dry rooms) tested in game 2026-12-27 (scene `dryroom`), not yet confirmed by the user; step 5 (the bow wave in the sea, `HullWater`, on from the High preset) played in game 2026-12-27 (scene `bowwave`), over its cost budget, look not yet confirmed by the user; steps 6 and 7 (foam trail, spray) played in game 2026-12-27 by the same scene, look not yet confirmed by the user; step 7b (rooms that flood through a hole) played in game 2026-12-28 as a rising level (scene `flooding`); its simulated burst passes the same scene since that day; window glass in water (D23, D24) played the same day, canopies and tint included, look not yet confirmed by the user; so were the fixes for a full, dark room; step 7c (the sea closes over a ship that goes under, D26) played in game 2026-12-29 (scenes `filmsinking`, `filmblast`, and `filmliner` with a ship of 200 m, played again with her three faults fixed), its look confirmed by the user the same day; foam and bubbles seen from under water played in game 2026-12-29 (scenes `filmdiver`, `filmsinking`): they showed, but the user did not like the look; the bubbles are drawn anew since (each of the simulation's own, with streams of air off the ship) and played the same day by the same scenes, look not yet confirmed by the user; step 7d (splashes of small things and characters, D27) and step 7e (a ship falls into the sea, D28) played in game 2026-12-30 (scenes `splash`, `shipfall`), the user found nothing strange left in the films by day; at night by lamps (scene `splashnight`, the same day) three faults in the light, gone when played again the same day; step 8 (presets, cost, clean-up) played in game 2026-12-30 (scenes `presets`, `bowwave`) | [m8-hull-water.md](docs/milestones/m8-hull-water.md) |
| **M9** | Hardening and release: MSAA path, Linux check, compatibility checks, README with before and after shots, PluginHub manifest and submission | Not started; not planned yet | [m9-release.md](docs/milestones/m9-release.md) |

The open sea's surface (FFT waves, light, reflections) was reworked on 2026-12-27 beside M8; played four
times; a strip of sea in a window's waterline is still too dark: [sea-surface.md](docs/milestones/sea-surface.md).

Next, asked for by the user on 2026-12-30: the contact of the water with people, ships and land, in place of the white
ribbon of foam, and waves and foam at ships without the simulation, for weaker graphics cards. The second is in the
plugin, now for up to eight ships at once (`OtherShips`; four light ones at once cost 6 fps in the game), in a cheap variant on Low and Medium and far off, and in place of the simulation at the first (`HullDetail` Light): 10 fps beside a boat where the simulation costs 19 (drawing it was made cheaper since: it works in the game, a gain in fps is not proven there); the first is not begun: [contact.md](docs/milestones/contact.md).

Every check that is still open, from all milestones, is collected in
[docs/known-issues.md](docs/known-issues.md#not-yet-verified-in-game).

Interaction (wakes, splashes, spray): a first attempt with height-field waves (M8 on branch `dev`) was dropped on
2026-12-13. The new approach, a small 3D fluid simulation that follows a hull, was tested as a prototype on branch
`volumetric-interaction`: [interaction-volumes-prototype.md](docs/milestones/interaction-volumes-prototype.md). The user
gave the go on 2026-12-27: it is M8 now, and the release is M9.

Wanted by the user (2026-12-29): **splashes** of things that fall into the sea, with M8's spray, foam and bubbles. Two kinds:

- Small things (rocks, wreckage, a person) are smaller than the simulation's cells: a ready-made burst of spray, bubbles and a ring of foam, by size and speed, many at once. Built ([M8](docs/milestones/m8-hull-water.md#4-design-decisions), D27, step 7d) and played in the game.
- Ships: the simulation itself, started just before the hull meets the sea, one ship at a time. Built (D28 and D29, step 7e) and played in the game.

The Water Mod draws splashes of its own; where ours play, those have to go ([design 5.2](docs/design.md#52-hiding-the-mods-sea-but-not-its-effects) keeps them so far).

Other track: support for Nascente, a friend's second water mod with rivers and lakes, is planned and partly built on
branch `nascente-plan` (its plan is `PLAN-NASCENTE.md` on that branch). It is not merged into `main`.

## Where the old sections went

Until 2026-12-05 this file held the whole design, every progress log and the M7 work plan. Code comments still cite
its section numbers (`PLAN 5.4`, `PLAN 16.2 (7)`). The files below kept those numbers as headings.

| Old section | Now |
|---|---|
| 1. Goal | [Goal](#goal), above |
| 2. Why it looks bad today, 3. Prior art, 4. The approach in one picture, 5.1–5.14 Design | [docs/design.md](docs/design.md), same numbers |
| 6. Milestones | [Milestones](#milestones), above |
| 7. Verification | [docs/testing.md](docs/testing.md) |
| 8. Performance budget | [docs/performance.md](docs/performance.md) |
| 9. Compatibility, 10. Risks and mitigations | [docs/design.md](docs/design.md), same numbers |
| 11. Known limitations accepted for v1 | [docs/known-issues.md](docs/known-issues.md) |
| 12. Open decisions | [docs/decisions.md](docs/decisions.md) (all settled) |
| 13. Proposed repository layout | [docs/architecture.md](docs/architecture.md#code-map) (the layout as built) |
| 14. References | [docs/references.md](docs/references.md) |
| 15. Progress log | the "Progress log" section of each file in [docs/milestones/](docs/milestones/) |
| 16. M7 work plan, 16.1–16.9 | [docs/milestones/m7-local-lights.md](docs/milestones/m7-local-lights.md), same numbers |
