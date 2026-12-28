# Conventions

How code, shaders, settings, comments, commits and docs are written in this repository. Most rules here exist
because breaking them once cost a debugging session; the milestone logs tell those stories.

## Build and language

- C# `LangVersion` 14, built for `net48` and `net10.0` (Pulsar's Legacy and .NET 10 editions). Pulsar compiles the
  plugin on the player's machine from `ClientPlugin/`, so a game update that changes an internal shows up as a compile
  error there.
- Game internals come from the publicized `VRage.Render11` (Krafs.Publicizer, `Tools/GameAssembliesToPublicize.cs`). Its internal *virtual* methods stay closed, as in Pulsar's own compile on the player's machine: call
  those through a delegate (`GlassMap.end`). `ClientPlugin.csproj` says the same (`IncludeVirtualMembers="false"`), so that the build stops where Pulsar would; before 2026-12-28 it did not.
- The build needs `Directory.Build.props.user` with `<Bin64>`; never commit that file. A build also deploys to Pulsar's
  local plugin folder when it exists.

## Threads

- The game thread may read the mod and the game. The render side may not: it reads `WaterSnapshot`, `Config.Current`
  and render objects only. New data for the renderer goes into the snapshot (built in `WaterModBridge.Update`) or a
  new immutable object published by a reference swap.
- Code that runs every frame on the render side (`WaterRenderer`, `OceanQuadtree`, `WaterLights.Select`, the
  render-side patches): no LINQ, no allocation, no locks. Reuse arrays that only ever grow.
- Anything that could run in the mod's parallel loop (the `AddBillboards` fallback filter) must be thread-safe.

## Failing safely

- Every entry point catches everything. The first error in the renderer switches it off for the session and gives
  the sea back to the mod; the player always has water. See [architecture.md](architecture.md#fail-safe-paths).
- A new optional feature that can fail on its own (like `LocalLightSplit` or `GpuTimer`) catches its own errors,
  logs once, and switches only itself off.
- Reflection on the mod: only for what its API lacks, looked up once per session by type and member name; a missing
  member is logged once and switches off only the feature that needs it.

## Harmony

- Patches of the game go in `Patches/` with `[HarmonyPatch]` and are applied by `PatchAll` at start-up.
- Patches of the mod are applied by name at run time, once the mod's script assembly is known, and removed on session
  unload (`ModSurfaceSuppression`).
- Never call `harmony.UnpatchAll()`: it removes other plugins' patches too.
- Only read the game's lists and objects from patches unless changing them is the point; never change the mod's own
  properties (the fog patch rewrites the game's copy, not the mod's values).

## GPU state

- Unbind every SRV, RTV and constant buffer you bind; restore what the transparent stage expects. The slot table is in
  [architecture.md](architecture.md#gpu-resources-and-slots): take new slots from there and add them to it.
- Constant buffers at b8 and up are set on `rc.DeviceContext` directly; the game's stage caches only cover b0–b7.
- Keep every constant-buffer size the plugin uses different (`GetObjectCB` returns one buffer per size), and map a
  buffer again in each pass that needs it.
- The game renders camera-relative with reversed-Z and an infinite far plane. Compute world positions in double on the
  CPU, relative to the camera; the GPU only adds small offsets.
- Wave and noise inputs grow without bound (the timer, planet size): split them into an integer lattice cell (double,
  on the CPU) and a small float offset. Any new world-anchored noise needs its own split (the M4 caustic jumps).

## Shaders

- Entry points `__vertex_shader` and `__pixel_shader`. Includes are flattened by `ShaderSet` and by
  `tools/compile_shaders.py` the same way: keep the two in step.
- A new shader file goes into `ShaderSet.Files`. A new permutation goes into both `ShaderSet` and
  `tools/compile_shaders.py`. Prefer constants and branches over new permutations.
- After every shader edit run `python tools/compile_shaders.py`; nothing goes into the game that the offline compiler
  rejected.
- Shaders load at run time from `ClientPlugin/Shaders` in this repository (the Pulsar asset folder), so a trial edit
  there changes what the game loads. Revert trial edits.
- Debug views: append the new value at the end of `WaterDebugView` and add the matching `#define DEBUG_<NAME> <n>` in
  `WaterPS.hlsl`; existing values keep their numbers.
- Results that the game would clamp in its own unorm targets must be clamped by us too (the M3 shadow `saturate`).
  Values that are meant to be signed must not be (the M7 `localFix`).
- Keep `WaveNoiseMirror.cs` identical to `WaveNoise.hlsli`; the parity probe depends on it.

## Settings

- Every setting is a property in `Config.cs` with a plain-sentence `description`.
- A setting the quality preset drives uses `SetDriven`, is set in `ApplyPreset`, and is added to
  `WaterQualitySettings` (field, `FromConfig`, `ForPreset`, `ToString`) and named in the `Quality` description. Other
  settings use `SetField`.
- With a new feature switched off, the sea must look exactly as before it.

## Comments

- Explain why, not what. Name the milestone in new comments (`M7: ...`) and say what went wrong when a line exists
  because of a bug.
- Existing comments cite old section numbers (`PLAN 5.4`, `PLAN 16.2 (7)`); [PLAN.md](../PLAN.md#where-the-old-sections-went)
  maps them to files, which kept the numbers. New comments can cite the same numbers or a doc file.

## Commits

- One step per commit. Messages: `M7 step 4: <what>`, `M7 step 4 fix: <what>`, `M7 fix: <what>`, `M7 plan: <what>`.
  Doc-only changes name the file (`PLAN.md: ...`) or the milestone they log (`M7 step 6: log ...`).
- Commit only when the user asks or the milestone plan says so; never push unasked.

## Writing docs

- Plain English, short sentences, no marketing. Units and sizes with numbers (`0.54 ms`, `1600×900`, `8 m`).
  Dates as YYYY-MM-DD.
- Keep "built", "measured" and "verified in game" apart, and never write that something works in game unless the
  user reported it. Say what is still unverified.
- Record what was tried and dropped, and why, so nobody tries it again blind ([decisions.md](decisions.md)).
- Update the docs in the same commit as the change they describe ([docs/README.md](README.md#keeping-the-docs-true)).
