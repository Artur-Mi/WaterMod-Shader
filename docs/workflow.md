# Workflow

How work moves from an idea to a logged in-game result. Every milestone from M7 on follows this; M0–M6 were built the
same way with lighter plans.

## Who does what

- **The user** decides what to build, runs the game, does every in-game check and reports what they saw. Only the
  user can say something works in game.
- **A planning session** (high effort) writes the milestone plan, works out the hard parts and checks them before
  handing over.
- **An implementing session** (often low effort) follows the plan literally, one step at a time.

An agent runs Space Engineers only through the tests ([testing.md](testing.md)), and only after asking. It can build, run the offline shader compile, read logs the user points it to,
and read the game's and the mod's code through the se-dev skills.

## 1. Plan

1. Copy [milestones/TEMPLATE.md](milestones/TEMPLATE.md) to `docs/milestones/mN-<slug>.md` and add a row to the table
   in [PLAN.md](../PLAN.md).
2. Write down the facts the plan relies on, each with its source (decompiled class and method, game shader, mod file).
   Read the game's code with the se-dev-game-code skill and the mod's with se-dev-mod
   ([references.md](references.md)).
3. Settle the design decisions and say why. Check [decisions.md](decisions.md) first so a rejected idea is not
   proposed again without new information.
4. Write the steps: numbered, each naming its files and the exact place of each edit, with the code written out for
   anything tricky (maths, game internals, buffer layouts). The implementer follows the text literally and is weak at
   deriving maths or game API details on its own.
5. Check before handing over:
   - game internals the plan uses compile against the publicized assemblies (a throwaway probe build);
   - shader code in the plan compiles: put it in place, run `python tools/compile_shaders.py`, then revert, or ship it
     as a file the plan says is "already written and checked";
   - maths checked numerically where it can be (M7 checked its cone clip and falloff integral against brute force).
6. Commit the plan (`MN plan: ...`).

## 2. Implement, one step at a time

For each step, in order:

1. Make the step's changes, exactly as written. If the plan is wrong, stop and say so rather than improvising a
   different design.
2. `python tools/compile_shaders.py`: every line says OK.
3. `dotnet build WaterModShader.sln -c Release`: 0 errors.
4. Commit: `MN step K: <what>`.
5. Ask the user for the step's in-game check, quoting what to look at. Then wait: do not start the next step before
   the user has reported.

## 3. In-game check

- The user loads the build through Pulsar dev mode ([README](../README.md#load-it-in-pulsar-dev-mode)) and looks at the
  scenes the step names. Debug views and log lines help ([debugging.md](debugging.md)).
- A bug they find becomes a fix commit (`MN step K fix: ...` or `MN fix: ...`). Write the cause and the fix in the
  progress log, not only the fix.
- If a fix changes a design decision, update the plan text where it was decided and note the change and why, as M7's
  D3 does.

## 4. Log

After each step and each in-game check, update the milestone's progress log:

- what was built, and where it differs from the plan;
- what the user saw, with the date;
- measured costs, with the GPU, resolution and scene;
- what is still unverified.

Also update, when they change: the status in [PLAN.md](../PLAN.md), [known-issues.md](known-issues.md),
[decisions.md](decisions.md), [performance.md](performance.md) and [architecture.md](architecture.md).

## 5. Close the milestone

A milestone is done when its "done when" is met in game and its open checks are either verified or moved to
[known-issues.md](known-issues.md) by agreement with the user. Mark it ✅ done in [PLAN.md](../PLAN.md) with the date.
