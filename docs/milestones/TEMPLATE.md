# MN: <short name>

<!--
Copy this file to docs/milestones/mN-<slug>.md and add a row for it to the table in PLAN.md.
The plan is written in a high-effort session and implemented step by step, often by an agent working at low effort,
which follows the text literally. So: name every file, give the anchor for every edit ("after the line ..."), write the
code for the hard parts out in full, and check before handing over that it compiles (see docs/workflow.md).
M7 (m7-local-lights.md) is the worked example of this shape.
-->

Status: planned YYYY-MM-DD.

**Deliverable:** <one sentence: what the player gets>

**Done when:** <what the user sees in game that proves it>

## Where it stands

<One paragraph, kept up to date: which steps are built, which were checked in game, what is left.>

## Work plan

Planned YYYY-MM-DD. Do the steps in order, and do not start a step before the user has reported on the previous one.

### 1. What the player sees when MN is done

- <scene>: <what it looks like>.
- With the new feature switched off, the sea looks exactly as in M(N−1).

### 2. Facts this plan relies on

<How the game or the mod does the thing this milestone touches, with the source for each fact: decompiled class and
method, game shader file, mod file. Say which internal members were compile-checked against the publicized assemblies,
and on which date and game version.>

1. ...

### 3. Design decisions

- **D1. <decision>.** <what, and why this rather than the obvious alternative>.

### 4. Data, slots and files

| Slot | Contents | Passes |
|---|---|---|
| | | |

<C# and HLSL layouts that must match field for field. Free slots: check the table in docs/architecture.md and update it.>

Files:

- Already written and checked during planning: ...
- New: ...
- Changed: ...

### 5. Settings

| Setting | Control | Default | Low / Medium / High / Ultra | Description in the dialog |
|---|---|---|---|---|
| | | | | |

<Preset-driven settings use SetDriven and go into WaterQualitySettings; others use SetField. New debug views go at the
end of WaterDebugView, with a matching #define in WaterPS.hlsl. New CostSweep entries.>

### 6. Steps

Every step ends the same way: `python tools/compile_shaders.py` (all OK), `dotnet build WaterModShader.sln -c Release`
(0 errors), a commit named `MN step K: ...`, then ask the user for the in-game check listed, and wait.

**Step 1: <name> (<what changes on screen, or "nothing visible changes">).**

1. <file>: <exact change, with its anchor>.

Check (user, in game): <what to look at, and what it should look like>.

### 7. Rules for the implementation

1. <the things a literal implementer could get wrong: threads, allocation, unbinding, clamping, ...>

### 8. Verification

| Scene | Expected |
|---|---|
| | |

Cost targets: <per preset and scene, on the GTX 1050 Ti at 1600×900; see docs/performance.md>.

### 9. Known limitations after MN

- ...

## Progress log

<Filled while building. Per step: what was built (files, the parts that differ from the plan and why), what the user
saw in game and when, bugs found with cause and fix, measured costs. Mark plainly what was not verified in game.>
