# Docs

Start with [PLAN.md](../PLAN.md) for the goal and where each milestone stands. Agents: [AGENTS.md](../AGENTS.md)
first.

| File | What it holds | Read it when |
|---|---|---|
| [../PLAN.md](../PLAN.md) | Goal, milestones and their status, where the old PLAN.md sections went | Always, first |
| [architecture.md](architecture.md) | Frame order, threads, code map, shaders, GPU slots, fail-safe paths, run-time files (as built) | Before changing code |
| [design.md](design.md) | Why: the mod's renderer, prior art, the design of each part, compatibility, risks | Before changing how something works |
| [decisions.md](decisions.md) | What was decided, tried or dropped, and why | Before proposing an alternative |
| [conventions.md](conventions.md) | Rules for threads, GPU state, shaders, settings, comments, commits and docs | Before writing code or docs |
| [workflow.md](workflow.md) | Plan → implement step by step → in-game check → log | Starting or continuing a milestone |
| [testing.md](testing.md) | Compile check, numeric checks, in-game checks, test scenes and matrices | Verifying a change |
| [debugging.md](debugging.md) | Log lines, debug settings and views, symptoms seen before and their causes | Something looks wrong |
| [performance.md](performance.md) | Budget, how to measure, latest numbers, ideas to cut cost | Changing anything that costs GPU time |
| [known-issues.md](known-issues.md) | Accepted limitations, open TODOs, checks never done in game | Picking work; closing a milestone |
| [references.md](references.md) | Where the game's, the mod's and other plugins' sources are, and the files that matter | Looking up internals |
| [glossary.md](glossary.md) | Terms | Meeting an unknown word |
| [milestones/](milestones/) | One file per milestone: deliverable, plan (M7 on), progress log; [TEMPLATE.md](milestones/TEMPLATE.md) for new ones | Working on that milestone |

## Keeping the docs true

Update the docs in the same commit as the change:

| When | Update |
|---|---|
| A step is built | The milestone's progress log |
| The user reports an in-game check | The progress log, with the date; remove the line from [known-issues.md](known-issues.md#not-yet-verified-in-game) |
| A decision is made, or an idea is dropped | [decisions.md](decisions.md) |
| A limitation is accepted or a TODO found | [known-issues.md](known-issues.md) |
| A cost is measured | The progress log, and the latest numbers in [performance.md](performance.md) |
| A file, hook, thread or GPU slot is added | [architecture.md](architecture.md) |
| A milestone changes status | The table in [PLAN.md](../PLAN.md) |
| A rule is learned the hard way | [conventions.md](conventions.md), and the symptom in [debugging.md](debugging.md) |

Progress logs are history: fix a mistake in them, but don't rewrite what happened.
