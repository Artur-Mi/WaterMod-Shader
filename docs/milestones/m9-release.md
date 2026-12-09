# M9: Hardening and release

Status: not started; not planned step by step yet. (Numbered M8 until 2026-12-08, when water interaction was put
before it as M8.)

**Deliverable:** Hardening and release: MSAA path, Linux check, compatibility checks, README with before and after
shots, PluginHub manifest and submission.

**Done when:** Passes the test matrix in [testing.md](../testing.md#settings-matrix); PR opened on PluginHub.

## Before work starts

Plan it like M7: copy [TEMPLATE.md](TEMPLATE.md) into this file and write it out step by step (see
[workflow.md](../workflow.md)). Nothing below is a plan yet. It is the list of what earlier milestones already pushed
here.

## Collected so far

- **MSAA.** With MSAA on, every planet stays with the mod's renderer (M1). The render pass needs an MSAA path, or the
  fallback stays and is documented.
- **Linux.** Check the plugin under the Linux compatibility layer (Proton, LinuxCompat). The flattened shaders exist for
  it (design 5.11), but it has never been tried.
- **Compatibility checks** with the plugins in [design.md section 9](../design.md#9-compatibility): Water Shading
  (detect it and suggest turning it off), Render Performance, Anomaly and SE-DLSS, Aurora Borealis, HDR Render.
- **Particles under water are not dimmed** (M6 TODO): ground and dust particles drawn after the volume pass keep their
  full brightness. Options are in the [M6 log](m6-underwater.md#progress-log).
- **Open in-game checks** from M1–M7: the list in [known-issues.md](../known-issues.md#not-yet-verified-in-game),
  including the 30-minute soak from M1.
- **The test matrix and lifecycle checks** in [testing.md](../testing.md).
- **README** with before and after screenshots from the fixed camera set ([testing.md](../testing.md#fixed-camera-set)).
- **PluginHub manifest** `WaterModShader.xml`: `RepoId`, `Author`, `Description` and `Commit` are still the template's
  `TODO` values. The name is still a working name.
- **Cost.** Medium, High and Ultra are over the budget in [performance.md](../performance.md); the ways to cut it that
  were found so far are listed there.
