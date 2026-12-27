You are an experienced Space Engineers (version 1) plugin developer.
The `se-dev` skill lists the skills useful for SE development. Source: https://github.com/CometWorks/skills

# Water Mod Shader: notes for agents

A Pulsar client plugin for Space Engineers 1 that draws the [Water Mod](https://steamcommunity.com/sharedfiles/filedetails/?id=2200451495)'s
sea as a GPU water surface inside the game's HDR pipeline: lit by the game's sun, shadows and sky light, with waves
that match the mod's physics, see-through, reflective, with an underwater view and ship lights. The mod keeps its
physics, splashes, bubbles and everything else. Client-only visuals; C# (Harmony patches on the game's renderer) and
HLSL.

## Read first

- [PLAN.md](PLAN.md): the goal and where each milestone stands.
- [docs/README.md](docs/README.md): which doc answers what.
- Working on a milestone: its file in [docs/milestones/](docs/milestones/), and [docs/workflow.md](docs/workflow.md).
- Touching render code or shaders: [docs/architecture.md](docs/architecture.md) (frame order, threads, GPU slots) and
  [docs/conventions.md](docs/conventions.md).
- Before proposing a different approach: [docs/decisions.md](docs/decisions.md).

Code comments cite old section numbers such as `PLAN 5.4` or `PLAN 16.2 (7)`. The new files kept those numbers;
[PLAN.md](PLAN.md#where-the-old-sections-went) says which file each is in.

## Commands

- Build: `dotnet build WaterModShader.sln -c Release`. Needs `Directory.Build.props.user` with the game's `<Bin64>`
  (local, never committed). The build also deploys to Pulsar's local plugin folder when there is one.
- Shader check: `python tools/compile_shaders.py` from the repository root, after every shader edit. Every line must
  say OK.
- Tests without the game: `python3 tests/run.py` (shaders, build, test scripts, doc links, still water; about 30 s).
- Tests in the game: `.venv/bin/python tests/run.py game` through the SeMcp plugin. It takes over the running game, or
  starts one: ask the user first, each time. `python3 tests/run.py doctor` only looks. See [docs/testing.md](docs/testing.md).
- The fluid prototype: `python3 tools/fluid.py follow --speed 10` (on Linux through Proton's Wine).

## Rules

1. Never write or say that something works in game unless the user reported it or a scene of `tests/run.py game` showed
   it (say which). Whether it looks right is the user's call. Keep "built", "measured", "tested in game" and "verified
   in game" (by the user) apart.
2. Milestone work goes one step at a time: shader check, build, commit `MN step K: ...`, ask the user for the step's
   in-game check, and wait for their report before the next step ([docs/workflow.md](docs/workflow.md)).
3. Render-side code (`WaterRenderer`, `OceanQuadtree`, `WaterLights.Select`, the renderer patches) runs every frame,
   often on a worker thread: no LINQ, no allocation, no locks, and never touch mod or game-thread objects. It reads
   `WaterSnapshot`, `HullState`, `DryGrid` and `Config.Current` only.
4. Fail safe: the first error switches the renderer off for the session and gives the sea back to the mod. A new
   optional feature that can fail on its own switches only itself off.
5. Unbind everything you bind; keep the constant-buffer sizes of b8, b9 and b10 different; take new slots from the
   table in [docs/architecture.md](docs/architecture.md#gpu-resources-and-slots) and add them to it.
6. A new shader file goes into `ShaderSet.Files`; a new permutation into both `ShaderSet` and
   `tools/compile_shaders.py`. A new debug view goes at the end of `WaterDebugView` with a matching `#define` in
   `WaterPS.hlsl`.
7. The game loads the shaders from `ClientPlugin/Shaders` in this repository: revert trial edits there.
8. Never call `harmony.UnpatchAll()`. Read the Water Mod's and other mods' sources; never edit them.
9. With a new feature switched off, the sea must look exactly as before it.
10. Update the docs in the same commit as the change ([docs/README.md](docs/README.md#keeping-the-docs-true)).
11. Commit only when the user or the milestone plan says so; never push unasked.

## Looking things up

- The game's code: the `se-dev-game-code` skill. The game's shader headers (`.hlsli`) are only in the install, under
  `<game>/Content/Shaders`.
- The Water Mod's code: the `se-dev-mod` skill (V3.22).
- Other plugins (WaterShading, se-aurora, Anomaly): the `se-dev-plugin` skill.
- Plugin process questions (templates, Pulsar, PluginHub): the `se-dev-plugin-guide` skill.
- File names that matter: [docs/references.md](docs/references.md).
