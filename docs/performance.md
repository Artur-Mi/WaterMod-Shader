# Performance

The budget, how to measure against it, and the latest numbers. The full measurements, with their scenes, are in the
milestone logs.

## 8. Budget (targets)

(Section 8 of the old PLAN.md; code comments cite it as `PLAN 8`.)

| Preset | GPU at 1440p (RTX 3060 class) | Contents |
|---|---|---|
| Low | ≤ 0.5 ms | Swell, lighting, shadows, IBL; no scene copies, no SSR |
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
   surface only, no light shadows), 3 s per window with the first window after each change discarded. It logs each step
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
depend on the resolution. Measure with `HullWaterProbe` or `tests/run.py game hullcost`.

These times move with the GPU's clock: in that run the sea's own pass got faster (6.7 to 4.9 ms) when the simulation gave
the GPU more to do. Compare numbers only at the same load, or record the clock.

**The table by preset is from before 2026-12-28.** Since then the sea's pass has got dearer (FFT waves, light, mirror) and then, on 2026-12-28, much cheaper:
at High 7.5 to 2.9 ms on the open sea in the game, 64 to 84 fps, and 34 to 45 fps with a boat under way ([sea-surface.md](milestones/sea-surface.md#the-sea-itself-cheaper-2026-12-28)).

**Ultra's finer ship's water** (`HullDetail` Fine, 2026-12-28), offline only, GTX 1050 Ti, the test boat at 10 m/s: 8.0 ms a step at 35 steps a second
against 3.6 at 30 for High, and 3.0 ms a picture for its patch and drops against 1.8. Worked out from this: about 10 fps less than High on this card while a ship is under way,
nothing with no ship under way. **In the game** the same day, a boat under way, in turns: High 55.2 fps, Ultra 44.2, without the ship's water 65.4.

**Water bursting into a room** (D22, 2026-12-28), offline only, GTX 1050 Ti, 1440 x 900, a room of 37 x 15 m: 3.0 ms a step and 2.1 ms for its surface, 30 times a second. Looking for its surface takes about
2.4 ms a picture, and shading it what a room's water costs anyway: views into the room take 5 to 12 ms, 2.4 without the burst, and 18 with the eye under its water. Worked out from
this and the 62.8 fps the test room's window had in the game: about 46 fps while the water bursts in and is in view. For as long as the room fills, two minutes at most; nothing before or after. Ultra: 6.6 and 3.7 ms a step.
Not measured in the game.

## Where the time goes, and what could cut it

From M5: two full-screen copies every frame (LBuffer and depth, ~0.3–0.4 ms on the 1050 Ti); the full-resolution
refraction-set pixel shader on every water pixel; SSR and caustics ~0.4 ms each. Ideas not tried yet:

- copy only the sea's screen rectangle when SSR is off;
- ~~SSR at half resolution in its own pass~~: built 2026-12-28 as a small copy to look into, not a pass of its own; in the game
  1.0 to 1.6 ms at the High preset, 2.4 to 4 before ([sea-surface.md](milestones/sea-surface.md#the-mirror-in-a-small-copy-2026-12-28));
- ~~a depth-only water pre-pass~~, ~~a cheaper caustic pattern~~: built 2026-12-28.

From M7: the glow in the water is the expensive part (~0.9–1.6 ms above, ~2.6 ms under water). Fewer pieces and
shadow taps per ray would cut it at the price of coarser shadow shafts. The half-resolution glow was tried and rejected
for its look ([decisions.md](decisions.md)).
