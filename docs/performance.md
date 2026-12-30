# Performance

The budget, how to measure against it, and the latest numbers. The full measurements, with their scenes, are in the
milestone logs.

## 8. Budget (targets)

(Section 8 of the old PLAN.md; code comments cite it as `PLAN 8`.)

| Preset | GPU at 1440p (RTX 3060 class) | Contents |
|---|---|---|
| Low | ≤ 0.5 ms | Swell, lighting, shadows, IBL; no scene copies (only an eighth of its depth a side), no SSR |
| High | ≤ 1.2 ms | Plus refraction, absorption, shore foam, caustics |
| Ultra | ≤ 2.0 ms | Plus screen-space reflections, more detail |

CPU: at most 0.2 ms per frame, and the mod's own billboard building is skipped, which saves CPU. The pass is skipped
entirely when no handled water is in view.

Medium sits between Low and High (0.8 ms, as `GpuTimer` reports it). M7 set its own targets for local lights: at most
0.3 ms over the same preset without them, above and under the water, and no difference with no lights near the sea.

## How to measure

1. Settings, group Debug: `GpuTiming` on. Every 5 s the log gets `GPU WaterSurface: avg ... ms, max ... ms`, the
   resolution, the scale to 1440p and the verdict against the budget; under water also the volume pass, and with local
   lights the local-light copy's stand-in.
2. Keep the camera still and turn `CostSweep` on. It steps through Low, Medium, High, Ultra, then High with one feature
   changed at a time (no refraction, no SSR, no caustics, no ripples, no glow, mesh 3, no local lights, lights on the
   surface only, no light shadows, no dry rooms, and at last without the ship's spray and without her water, which show only beside one under way with
   `HullWater` on), 3 s per window with the first window after each change discarded. It logs each step
   and turns itself off, without touching the saved settings.
3. Compare High with `High-again` in the same sweep: that is the noise. It was up to 0.7 ms in one M7 sweep and
   0.14 ms in another.

The game's own GPU profiler block (`BeginProfilingBlock`) is compiled out of release builds, so it shows nothing. The
CPU-side `Present` wait is only a rough proxy (M4) and a frame limiter distorts it.

All numbers so far are from one machine: GTX 1050 Ti at 1600×900. The 1440p RTX 3060 estimate multiplies by 2.56
(pixels) and divides by about 3 (GPU), which is rough.

## Latest numbers

Surface pass by preset, beach view ~11 m above the sea, after the M5 optimisations
([M5 log](milestones/m5-reflections-presets.md#progress-log)):

| | Low | Medium | High | Ultra |
|---|---|---|---|---|
| GTX 1050 Ti, 1600×900 | 0.54 | 1.56 | 2.42 | 3.32 |
| Estimate, RTX 3060 at 1440p | 0.46 | 1.33 | 2.06 | 2.83 |
| Budget | 0.5 | 0.8 | 1.2 | 2.0 |

At High, the refraction set costs ~1.44 ms of that (SSR ~0.37, caustics ~0.39, the rest ~0.7); glow and mesh density
are within noise.

Local lights ([M7 log](milestones/m7-local-lights.md#progress-log)), GTX 1050 Ti, 1600×900:

| Scene | Without local lights | Surface only | Full (High) |
|---|---|---|---|
| (a) night, 2 m above the water at a base, 4 lights; surface pass | 3.07 | 3.23 | 3.99–4.66 |
| (b) night, 20 m under water, headlamp and a lit grid; volume pass + local-light copy | 0.69 | 0.68 | 3.35–3.49 |
| (c) day, open sea, no lights | not measured yet | | |

Hull water ([M8 log](milestones/m8-hull-water.md#progress-log)), the simulation alone with nothing drawn, GTX 1050 Ti,
in game 2026-12-27: 4.5–4.9 ms per step at 30 steps a second, about 2.4 ms per frame at 60 frames per second. It does not
depend on the resolution. Measured then with a made-up boat, a probe that is gone since M8 step 8; `tests/run.py game bowwave` measures it with a real one.

These times move with the GPU's clock: in that run the sea's own pass got faster (6.7 to 4.9 ms) when the simulation gave
the GPU more to do. Compare numbers only at the same load, or record the clock.

**The table by preset is from before 2026-12-28.** Since then the sea's pass has got dearer (FFT waves, light, mirror) and then, on 2026-12-28, much cheaper:
at High 7.5 to 2.9 ms on the open sea in the game, 64 to 84 fps, and 34 to 45 fps with a boat under way ([sea-surface.md](milestones/sea-surface.md#the-sea-itself-cheaper-2026-12-28)).

**Ultra's finer ship's water** (`HullDetail` Fine, 2026-12-28), offline only, GTX 1050 Ti, the test boat at 10 m/s: 8.0 ms a step at 35 steps a second
against 3.6 at 30 for High, and 3.0 ms a picture for its patch and drops against 1.8. Worked out from this: about 10 fps less than High on this card while a ship is under way,
nothing with no ship under way. **In the game** the same day, a boat under way, in turns: High 55.2 fps, Ultra 44.2, without the ship's water 65.4.
Later that day, seen from astern, with Ultra's foam as rich as High's: High 44 to 47, Ultra 34 to 37.

**Water bursting into a room** (D22), **in the game** on 2026-12-28, GTX 1050 Ti, 1440 x 900, High, a hold of 37 x 15 m: 76 fps dry, 51 when the water comes in, falling to 35 as the hold fills; 54 in the same view with the
level only. A step grew from 4.4 to 9.2 ms. Made cheaper and played again the same day: 5.4 to 5.6 ms a step all the way (offline 3.7 and 1.8 for the surface), 30 times a second; 48 fps when the water comes in, 37 at the
least after 10 to 15 s, 42 to 46 at the end instead of 35. Ultra, offline only: 7.6 and 3.3 ms. Drawing: views into the room take 5 to 14 ms, 2.4 without the burst. A window seen from under water (D23), a quarter of the picture: 0.2 to 0.3 ms offline, without the game's part. For as long as the room fills, two minutes at most; nothing before or after.

**The sea that closes over a ship** (D26, 2026-12-29), offline, GTX 1050 Ti, a ship of 27.5 x 12.5 m: 3.4 ms a step, 25 steps a second. Worked out from this: about 5 fps of 60 for the 10 to 25 s it takes, as beside a ship under way; nothing before or after. In the game 1.9 ms a frame (6 fps of 60); after an explosion, with the water taken over from the hold, 0.9 to 3 ms (3 to 9 fps). In the game (`filmsinking`, the same day, 1440x900): 3.3 to 3.8 ms a step, 1.7 to 1.9 ms a frame, about 6 fps of 60; the game stayed at its limit of 60.

**By preset, in the game** on 2026-12-30 (scene `presets`, GTX 1050 Ti, 1440 x 900, by day, frame rate free), in fps, with the sea's own GPU time:

| View | Low | Medium | High | Ultra |
|---|---|---|---|---|
| Open sea, no lamp near | 104 (1.4 ms) | 82 (4.0) | 78 (4.3) | 76 (4.7) |
| The same view in the range of a boat's four lamps | 103 (1.5) | 71 (5.5) | 67 (5.6) | 62 (7.0) |
| Beside that boat at 10 m/s, no lamp, the simulation on High and Ultra | 100 (1.3) | 79 (3.4) | 60 (5.5) | 40 (8.0) |

From Medium up lamps cost 11 to 14 fps even by day, the ship's water about 19 on High and nearly 40 on Ultra. The middle one of three turns each. The whole game was slower in a run an hour before (Low 95 in the second view, High 62, and 51 beside the boat with her lamps on): compare within a run.
Since then Low has the soft shade in the water, too: 0.2 to 0.35 ms offline. In the game (the same scene again, the same day) the sea took 1.61 ms on the open sea and 1.44 beside the boat, 0.15 to 0.18 more: about 2 fps. That run gave 99, 76, 76, 72 fps on the open sea,
95, 65, 62, 66 near the lamps and 100, 73, 56, 40 beside the boat, Low to Ultra: it was slower on the unchanged presets, too.
**Beside the boat all of these are probably too good for High and Ultra:** the test boat hung up to 1.5 m too high for part of each round ([testing.md](testing.md)), where she makes little foam. With her in the water all the way (`lightwave`, 2026-12-30, High): 74 fps without the ship's water, 55 with the simulation, 64 with the light water.
Since then the foam and waves at a ship cost 59 % less to draw offline ([contact.md](milestones/contact.md#progress-log)); worked out: 3 to 4 fps more beside the boat, on every preset with ship water. Played once since (`lightwave`): 71 fps without the ship's water, 56 with the simulation, 64 with the light water. The sea without a ship was slower in that run too, so the gain is not proven in the game.

**More ships** (`OtherShips`, 2026-12-30): offline, drawing eight ships' light water costs 0.94 ms more than one ship's at most, and a step of each about 0.7 ms in the game, 30 a second near the camera and 15 beyond 60 m. In the game (`fleet`, four boats seen from above): 61 fps without ships' water, 54 with one light ship, 49 with four, 48 with one simulated, 44 with one simulated and three light ([contact.md](milestones/contact.md#all-ships)).
Made cheaper the same day and played again: 59 without, 56 with one light ship, 53 with four, 49 with one simulated, 48 with one simulated and three light. So four ships cost 6 fps, 12 before. Single turns wander by 3 to 5 fps.
**Low and Medium** have ships' water since then, too (`HullDetail` Simple, at most 2 and 3 more ships). In the game (`presets`, twice on 2026-12-30, the middle one of three turns, fps; before the shader below / with it):

| | Low | Medium | High | Ultra |
|---|---|---|---|---|
| open sea | 102 / 104 | 86 / 83 | 78 / 79 | 74 / 76 |
| by day beside the boat's lamps | 92 / 101 | 64 / 86 | 62 / 72 | 60 / 68 |
| beside the boat at 10 m/s | 90 / 91 | 63 / 78 | 55 / 57 | 42 / 48 |
| the same without ships' water | 96 / 98 | 74 / 82 | | |

**What Medium showed: the code for a flooding room.** One ship's water cost 11 fps there, 2.3 ms of the sea's drawing, more than twice what it costs offline. The test boat has holds, so the sea was drawn with the dry rooms' code, and in it is how the water *in* a room is lit: unused,
as nothing floods, but beside a ship's code it made the shader so much dearer that it cost as much again as her waves and foam. Since then that code is left out while no water stands in a room (`NO_FLOOD`, `SeaParts.Flood`). Offline, 1440 x 900, all of the sea with a ship's code, ms:

| | Low | Medium | High |
|---|---|---|---|
| the sea near a dry room, before / now | 1.68 / 1.59 | 2.94 / 2.70 | 3.27 / 2.70 |
| with a ship's water, before / now | 2.40 / 2.11 | 5.31 / 3.76 | 5.61 / 3.95 |

The same picture to the pixel, through a window, over open holds and in a flooding room. In the game a ship's water costs 4 fps on Medium since then, 11 before, and 6 on Low as before. High gained least beside the moving boat, 2 fps, where 5 were worked out; why is not known, and single turns wander by 3 to 10 fps. The open sea, where no room is near, shows how much two runs differ by themselves: up to 3 fps. It holds for every boat with a room or a hold;
while a room floods nothing is won.

## Where the time goes, and what could cut it

From M5: two full-screen copies every frame (LBuffer and depth, ~0.3–0.4 ms on the 1050 Ti); the full-resolution
refraction-set pixel shader on every water pixel; SSR and caustics ~0.4 ms each. Ideas not tried yet:

- copy only the sea's screen rectangle when SSR is off;
- ~~SSR at half resolution in its own pass~~: built 2026-12-28 as a small copy to look into, not a pass of its own; in the game
  1.0 to 1.6 ms at the High preset, 2.4 to 4 before ([sea-surface.md](milestones/sea-surface.md#the-mirror-in-a-small-copy-2026-12-28));
- ~~a depth-only water pre-pass~~, ~~a cheaper caustic pattern~~: built 2026-12-28;
- ~~a cheaper pattern of foam at ships~~: built 2026-12-30. What a ship still adds is spread thin (0.4 ms the waves, 0.3 the foam's light, astern of the boat).
- ~~a ship's code only where foam can lie, not on the whole foam map~~: built 2026-12-30 (`HullBox.Leave`, `SeaParts.Mark`): offline 34 % of the screen instead of 54 for a boat that goes almost straight, no less in a tight turn;
- a small pass that gathers all ships' waves and foam before the sea is lit: tried offline 2026-12-30 and taken out again ([decisions.md](decisions.md)).

From M7: the glow in the water is the expensive part (~0.9–1.6 ms above, ~2.6 ms under water). Fewer pieces and
shadow taps per ray would cut it at the price of coarser shadow shafts. The half-resolution glow was tried and rejected
for its look ([decisions.md](decisions.md)).
