# Testing and verification

There are no automated tests of the rendering: what the sea looks like can only be judged in game, by the user. What
can be checked without the game is checked before every commit.

## Before every commit (an agent can do these)

1. `python tools/compile_shaders.py` from the repository root. It flattens includes like `ShaderSet` and compiles all
   14 permutations with `d3dcompiler_47`; every line must say OK. It finds the game's `Content/Shaders` from `<Bin64>`
   in `Directory.Build.props.user`, or takes the folder as an argument.
2. `dotnet build WaterModShader.sln -c Release`: 0 errors.

## Numeric checks

For maths that can be tested away from the game, a throwaway harness in the scratch folder, not in `ClientPlugin/`
(Pulsar compiles everything there). Done so far:

- M2: the HLSL wave noise's C# mirror against a copy of the mod's `FastNoiseLite.cs`, radii 6–120 km, `WaveScale`
  0.5–10, timer 0 to 3.3e7: max error ≈ 2e-6 noise units.
- M5: the integer-arithmetic gradient against the original 64-entry table, all 64 entries, bit-identical.
- M7: the ray–cone clip against brute-force sampling (20 000 rays), the falloff integral against numerical
  integration (2 000 cases), the piecewise glow against brute force (160 scenes).

## In game (the user)

Each milestone's plan lists the in-game check for every step, and its verification table (M7: section 16.8) lists the
scenes and what they should look like. Two checks apply to every change:

- With the new feature switched off, the sea looks exactly as before it.
- No `[WaterModShader]` errors in the log, including while toggling `Enabled`.

Open checks from earlier milestones are collected in
[known-issues.md](known-issues.md#not-yet-verified-in-game).

## Verification plan (section 7 of the old PLAN.md)

### Dev loop

`dotnet build`, then the game through Pulsar started with `-sources`, the repo added as a local source, and a test
world (Earth-like planet plus the Water Mod).

### Fixed camera set

Saved spectator positions for before and after screenshots: shoreline at noon, open sea at sunset, a cliff's shadow, a
boat at the waterline, 10 km altitude, orbit, underwater looking up, night with ship lights.

### Parity probe

The parity probe (M2) and a debug view for every intermediate buffer. `ParityProbe` on: every 5 s the log gives the
max height error of the GPU wave function against the mod's own, at 8×8 points around the camera. The bar from M2: the
GPU surface and the mod's `GetClosestSurfacePoint` agree within 1 cm, including with a very large `WaveTimer`.
Measured: noise ≤ 0.006 mm, against the live API ≤ 0.16 mm (M5).

### GPU tools

RenderDoc captures for debugging; the plugin's own GPU timing for costs (the game's GPU profiler block is compiled out
of release builds; see [performance.md](performance.md)).

### Settings matrix

Shader quality Low, Medium, High; HDR, HDR HQ, LDR; shadows off, low, high; FXAA on and off; MSAA (fallback check);
dynamic resolution scaling; 1080p, 1440p, 4K.

### Lifecycle

Load and unload worlds repeatedly; device reset (alt-tab, resolution change); a world without the mod; several water
planets; water added or removed with mod commands while playing.
