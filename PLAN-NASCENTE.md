# Nascente support: plan

Planned 2026-12-05 on branch `nascente-plan`, after M7. Targets: Space Engineers 1.210.014, this plugin as of M7, and
Nascente (Water Source, github.com/fastpt2025/WaterModSpace): commit `901be9a` plus the local work of 2026-12-05 in
`%APPDATA%\SpaceEngineers\Mods\Nascente`.

Written like PLAN.md section 16: to be implemented step by step by an agent working at low effort. Every step names its
files and ends with a compile check, a commit and an in-game check by the user. Do not start a step before the user has
reported on the previous one. The hard parts are already written and checked (section 9). The steps mostly wire them in.

N2 and N3 were planned the same way on 2026-12-05, after N1's in-game test (section 12), with their code written and
checked as patches (section 10).

## 1. Goal

Draw Nascente's rivers, ponds and lakes with this plugin's GPU water instead of Nascente's billboards, so they look like
the sea: lit by the game's sun, shadows and sky light, reflective, refractive, with depth colour, a terrain-cut shoreline
and foam. Flowing water should look like it flows: ripples carried by the current, white water on rapids.

Nascente keeps everything that is not the water surface: the simulation, buoyancy, pumps, propellers, cascades (the
vertical waterfall sheets), jets, wakes, hoses and leak markers. Players without the plugin see no change.

Not in scope: anything server-side, physics, or changing how Nascente simulates.

## 2. Nascente, as far as this plan relies on it

Source: `Data/Scripts/Nascente/Nascente.cs`. Line numbers move daily, so methods are named instead.

1. **A shallow-water heightfield per spring.** A `Nascente` (spring) has a flat frame: `Origem`, `Dir`, `Frente`, `Centro`
   (the planet centre), `R0 = |Origem − Centro|` and a cell size `Cs` (2 m). The point (x, y, h) is
   `Mundo(x, y, h) = Centro + normalize(Origem + Dir x + Frente y − Centro) · (R0 + h)`. So the plane is projected
   radially onto the planet (rivers follow its curvature), and heights are metres above `R0`.
2. **Chunks (`Bloco`) of 32 × 32 cells (64 m)**, keyed by (BX, BY), at most 400 read cell by cell plus 4000 still-lake
   chunks per spring. Per cell: ground `G`, water depth `W`, four fluxes `FE/FW/FN/FS`, flags `Mar` (inside the Water
   Mod's sea), `Bl` (the floor is a block, for example a dam) and `Amostrado` (ground read).
3. **A chunk's state** (`Estado`): 1 = still lake not read cell by cell (`LagoNivel` plus a 16-bit `LagoMask` of 4 × 4
   groups of 8 × 8 cells, bit `gi + gj·4`); 2 = cells, resting (`Dorme`); 3 = cells, moving; 0 = nothing to draw. A lake
   chunk near a player turns into cells (`DistLerLago` 100 m).
4. **What Nascente draws** (`DesenharTudo`, all billboards through `MyTransparentGeometry.AddBillboards`, lit on the CPU in
   `Pintar`):
   - water cells whose `AguaVisivel` is true (more than 3 mm deep, not sea, not a thin film running down a steep slope),
     as quads whose corners are the mean surface (`G + W`) of the visible cells around them (`Superficie`, cached in `HC`),
     lifted 4 cm;
   - margin cells capped at the neighbouring water (`Desenhar`: `h = min(h, topoAgua)`), banks hidden by the terrain
     (`BordaVoxel`);
   - lake planes per 16 m group at `LagoNivel + 0.03` (`DesenharLago`, up to 8 km);
   - cascades where water drops 1.2 m or more (`DesenharCascatas`, which needs the `Molh` cache), cave water planes
     (`DesenharCaverna`), jets, wakes, hoses, and a blue underwater overlay (`Mergulho`).
5. **The surface boats float on** (`SuperfDe`, also the existing API's `Altura`) is the cell's own `G + W`, flat per
   2 m cell. The drawn surface (corner means) matches it on still water and differs by up to half a cell's slope on rivers.
6. **Multiplayer.** Only the server simulates. Clients receive `W` in centimetres for at most 24 chunks per message every
   30 ticks, read the ground themselves (`Amostrar` runs everywhere) and have no fluxes. So the plugin derives flow from
   the surface slope, the same way on every machine (D6).
7. **Threads.** Nascente's update (`UpdateAfterSimulation`, including its parallel step `MyAPIGateway.Parallel.For`,
   which returns before the update ends) and its `Draw` run on the game thread. The plugin's `Update` also runs there,
   never during them, so reading Nascente from it is safe.
8. **Drawing caches.** `HC`, `Molh` and `Plano` are only refreshed by the drawing code (`AtualizarCache`). The render API
   therefore works out visibility itself (`AguaVisivel` per cell in `CopyChunk`).
9. **It already has an API**: on mod message 2026112801 it sends a dictionary with `"Altura"` (and answers `"pedir"`).
   The render API adds to that dictionary.

## 3. Design decisions

- **D1. A render API in Nascente, not reflection.** Nascente changes daily and its names are internal, so reflection
  would break constantly. One extra file (`integration/nascente/NascenteRenderApi.cs`, a part of the partial class) and
  7 one-line hooks give a small, versioned contract: `GetSprings`, `GetChunks`, `CopyChunk`, `SetExternalLayers`. Its
  README holds the contract.
- **D2. Layers with a heartbeat.** The plugin tells Nascente every tick which layers it draws (1 sheets, 2 underwater
  overlay, 4 caves). Nascente ignores the setting after 2 s without a call. A crashed or removed plugin can never leave
  a world without water, and players without the plugin are untouched. The cascades keep working because Nascente
  still refreshes its cache.
- **D3. The plugin builds its own surface from the cells** (`Bridge/NascenteSurfaceBuilder.cs`):
  - Water cells use Nascente's own `AguaVisivel`. Corners take the mean surface of the water cells around them, as
    `Superficie` does.
  - Bank cells are cells next to water whose ground is at or above that water (5 cm tolerance), or block cells. They are
    drawn flat at the highest neighbouring water level, so the terrain or the block cuts the shoreline per pixel instead
    of at the 2 m cell edge. This is Nascente's own margin rule (`min(h, topoAgua)`), extended flat. A dry cell below
    the water next to it (a crater rim) is not a bank and is not drawn.
  - Corners touching neither get the mean of their known neighbours, so slopes are flat at the edge.
  - Each chunk carries one texel of border, so slopes are continuous across chunks. A changed chunk rebuilds only the
    neighbours within 3 cells of the change.
- **D4. Exact placement without double precision on the GPU.** For each chunk the CPU computes, in double, the camera-
  relative point of its centre on the sphere of radius R0 (`Pc`), the length and direction of `(Origem − Centro) +
  Dir·xc + Frente·yc` (`Lc`, `dirC`). The vertex shader rebuilds each corner's direction from offsets of at most 16
  cells without cancellation. Checked against `Mundo` in double: 0.01 mm near the camera, 0.36 mm at 4 km, and
  neighbouring chunks meet within the same (section 9).
- **D5. One shared pass and pixel shader.** Nascente's chunks are drawn in the sea's water pass, after the sea, with their
  own vertex shader (`NascenteVS.hlsl`) and the sea's pixel shader. Lighting, shadows, IBL, refraction, absorption, SSR,
  caustics, shore foam and the M7 local lights all come for free, because they work from the depth buffer and a normal.
  A river meets the sea with the same shading.
  - The pixel shader gets two new interpolators, `BaseGrad` (the heightfield's slope) and `Flow`. The sea writes 0 to both.
  - It also gets `RiverParams` in b8 (0 for the sea).
  - Nascente's water is fed to `WriteGlobals` as a pseudo-sea `WaterSnapshot`: no swell, no tide, the river colour, chop
    × 0.3.
- **D6. Flow is visual and comes from the slope.** Manning's formula, `v = 30 · d^(2/3) · √S`, capped at 6 m/s, downhill.
  It behaves the same in single player and on multiplayer clients. The pixel shader carries the ripples along the flow
  with the two-phase flow-map method (period 2 s, which divides the detail clock's 3584 s wrap). Fast or steep water
  turns into white water.
- **D7. GPU data.** One `Texture2DArray` of 512 slices, 35 × 35 `R32G32B32A32_Float`, created through
  `MyManagers.ArrayTextures.CreateRtvArray` (so the game handles device resets). Each upload covers one whole slice
  (`UpdateSubresource` without a box), which avoids the D3D11 deferred-context box-offset bug on drivers without command
  lists. A new device is detected by its `Resource` changing, and everything is uploaded again. At most 64 uploads a
  frame.
- **D8. Culling and distance.** CPU frustum culling per chunk, cell chunks up to `NascenteDistance` (default 3000 m), lake
  chunks to 8 km (Nascente's `DistPlanos`). No level of detail in N1 (32 × 32 cells each); add it in N2 only if the cost
  measured in N1 asks for it.
- **D9. Undrawn cells are dropped in the vertex shader.** A vertex whose own cells are all undrawn is output as NaN,
  which culls its triangles, so the pixel shader stays free of `discard` (no early-Z loss for the sea). A cell enclosed
  on all four corners by drawn cells is drawn; with banks counted as drawn this is in practice a cell already under
  terrain or a block.
- **D10. Lift.** Like Nascente's 3–4 cm, the surface is lifted `0.04 m + 0.0002 × distance`. The 2 m grid misses the
  terrain's detail, and the depth buffer loses precision far away. At 1 km that is 0.24 m, a fraction of a pixel.

## 4. Data, slots and files

| Slot | Contents | Passes |
|---|---|---|
| b8 | `WaterGlobals` plus `RiverParams` (after `UnderwaterColor`): x flow period (s, 0 = sea), y white-water strength (`Foam`), z lift (m), w lift per metre | surface, volume |
| b9 | instances, `NASCENTE_STRIDE` 7 float4 per chunk (layout in `NascenteVS.hlsl`), 512 per draw, same buffer size as the sea's | surface |
| VS t20 | `NascenteSurface` texture array | surface (Nascente draws only) |

Texel (corner −1..33) = (surface height above R0, flow along Dir, flow along Frente, code of the cell whose lower-left
corner it is: 0 none, 1 water, 2 bank).

Files:

- **Already written and checked during planning** (compiled in the build, unused until wired):
  - `ClientPlugin/Bridge/NascenteSurfaceBuilder.cs`: cells to texels (D3, D6). Unit test: `tools/NascenteBuilderTest`.
  - `ClientPlugin/Bridge/NascenteBridge.cs`: API handshake on 2026112801, chunk mirror and polling, rebuilds, the
    `NascenteFrame` publish, the layers heartbeat, `HandBack`, `DrawDebug`, its own cost log.
  - `ClientPlugin/Render/NascenteRenderer.cs`: `Select` (culling, slots, per-chunk instance maths in double), `Draw`
    (uploads, the two instanced draws).
  - `ClientPlugin/Shaders/NascenteVS.hlsl`.
  - `integration/nascente/`: the render API for Nascente, its hook script and README.
  - `docs/nascente/n0-plugin.patch`, `docs/nascente/n1-plugin.patch`: the exact edits of steps N0.2 and N1.1 to the
    existing files.
  - `docs/nascente/n2-1-plugin.patch`, `n2-2-plugin.patch`, `n3-1-plugin.patch`: the edits of steps N2.1, N2.3 and N3.1,
    to apply in that order on top of N1 (commit `5a0aadc`).
  - `tools/nascente_vertex_precision.py`: the D4 check (needs numpy).

  Change these only to fix a real problem found in game.
- **Changed by the patches:** `Plugin.cs` (N0); `WaterCommon.hlsli`, `WaterVS.hlsl`, `WaterPS.hlsl`, `ShaderSet.cs`,
  `WaterRenderer.cs`, `WaterTakeover.cs`, `WaterOptics.cs`, `Config.cs`, `Plugin.cs`, `tools/compile_shaders.py` (N1);
  `NascenteBridge.cs`, `GpuTimer.cs`, `NascenteRenderer.cs`, `WaterRenderer.cs`, `Config.cs` (N2.1); `WaterCommon.hlsli`,
  `WaterVS.hlsl`, `NascenteVS.hlsl`, `WaterPS.hlsl`, `NascenteSurfaceBuilder.cs`, `NascenteBridge.cs`, `NascenteRenderer.cs`,
  `WaterRenderer.cs`, the builder test (N2.3); `NascenteSurfaceBuilder.cs`, `NascenteRenderer.cs`, `WaterRenderer.cs`,
  `WaterTakeover.cs`, the builder test (N3.1).

## 5. Settings (N1)

New separator `"Nascente"`, before `"Debug"`:

| Setting | Control | Default | Description in the dialog |
|---|---|---|---|
| `NascenteWater` | checkbox | true | "Draw the rivers and lakes of the Nascente mod with the GPU water surface (needs Nascente with its render API). Off gives them back to Nascente." |
| `FreshWaterColor` | colour | (25, 80, 75) | "Deep colour of Nascente's rivers and lakes" |
| `NascenteDistance` | slider 500–8000, step 250 | 3000 | "How far Nascente's rivers, and lakes near players (read cell by cell), are drawn (m). Still lakes are drawn up to 8 km." |

`DebugDraw` also draws the N0 markers. White water uses `Foam`, ripples use `DetailWaves` and `Ripples`, transparency
uses `Clarity`, as on the sea.

N2 adds `NascenteCostProbe` under `"Debug"` (checkbox, off): "With GpuTiming on: draw Nascente's water a second time with
every pixel rejected by the depth test, and log that draw's GPU time, the cost of its vertices alone. Nothing changes on
screen." The N2 foam is scaled by `Foam` like the sea's.

## 6. Milestones

| # | Deliverable | Done when |
|---|---|---|
| **N0** | The render API in Nascente; the bridge in the plugin (nothing drawn by it yet); debug markers. | The log shows the API and each spring; with `DebugDraw` on, yellow points sit on Nascente's water and orange ones on its banks; the bridge costs under 0.3 ms a tick on average with a flowing river in view; Nascente looks exactly as before. |
| **N1** | Nascente's rivers, ponds and lakes drawn by the plugin in the water pass; flow ripples; white water; settings. | The checks in step N1.2 pass; with `NascenteWater` off, Nascente's own water is back at once; no errors over 10 minutes with water flowing. |
| **N2** | Costs and foam: the bridge under a time budget; the GPU cost split into Nascente's draws and their vertices; foam on shores (more where the water runs), along dams and on rapids; level of detail only if the split asks for it. | The bridge averages under 0.3 ms a tick and stays under ~1 ms while a lake fills; the GPU split is logged and acted on (step N2.2); the foam checks in step N2.4 pass. |
| **N3** | Under Nascente's water: the camera's level from the published surfaces, the underside and Snell's window, the M6 volume pass with the river's optics, the underwater layer taken from Nascente while the plugin draws its own; local lights on Nascente water in a world with no sea. | The checks in step N3.2 pass: diving into a lake or a deep river looks like the sea's underwater, crossing the surface does not pop, Nascente's blue overlay is gone only while the plugin draws its own, lamps light the water with no sea. |
| **N4** | Water in tunnels and caves (render API v2: the cave quads Nascente already builds); the cave layer. | Flooded tunnels show the plugin's water; underwater in a cave works like N3. |
| **N5** | Boat hulls: no water inside a hull below its waterline, for the sea and Nascente alike (also lifts PLAN.md 11's first limitation). | A boat with a hold, on the sea and on a Nascente lake, shows no water inside; water around the hull is untouched. |
| **N6** | Hardening and release: API version handling agreed with Nascente's author, dedicated-server multiplayer test (and the 0.5 s update smoothing if it shows), the river–sea junction, README, a PluginHub update. | Passes PLAN.md section 7's matrix with Nascente added; Nascente's release carries the render API. |

N0 and N1 are detailed in sections 7 and 8, N2 and N3 in section 10. N4 to N6 are outlined there: write their steps the
same way before starting each.

## 7. N0 steps: the render API and the bridge

**Step N0.1 (the user, with Nascente's author): add the render API to Nascente.**

1. In the copy of Nascente the game loads (`%APPDATA%\SpaceEngineers\Mods\Nascente`, a clone of the author's
   repository with local work in progress: do not commit there without the author), copy
   `integration/nascente/NascenteRenderApi.cs` into `Data/Scripts/Nascente/`.
2. Run, from the repository root:

   ```powershell
   python -I integration\nascente\apply_hooks.py "$env:APPDATA\SpaceEngineers\Mods\Nascente\Data\Scripts\Nascente\Nascente.cs"
   ```

   It prints `Render API hooks added` or names the edit it could not place and writes nothing. In that case make the
   edits by hand from `integration/nascente/README.md`.
3. Load a test world with Nascente and a spring (and the Water Mod, for the sea checks later). Check the game log has no
   script compile errors for Nascente, and that Nascente behaves exactly as before. Without the plugin's bridge,
   nothing calls the new API.
4. Send the two files and the README to Nascente's author. The API only adds members, so it can ship in Nascente before
   the plugin does.

**Step N0.2: wire the bridge (nothing visible changes except the debug markers).**

1. `git apply docs/nascente/n0-plugin.patch`. It edits `Plugin.cs` only:
   - `NascenteBridge.Init()` / `Dispose()` next to `WaterModBridge`'s;
   - in `Update`, `NascenteBridge.Update()` right after `WaterTakeover.Update()` (so the layers the takeover picks reach
     Nascente in the same tick);
   - `NascenteBridge.DrawDebug(camera, 60)` when `DebugDraw` is on;
   - `NascenteBridge.HandBack()` in `Update`'s failure path.

   If the patch does not apply (the file changed since 2026-12-05), make those four edits by hand. The patch shows the
   exact text.
2. `dotnet build WaterModShader.sln -c Release` (0 errors). Commit: `N0: the Nascente render API and bridge`, including
   `integration/`, `docs/nascente/`, the pre-written files and this plan.
3. **In-game check (user):** with `DebugDraw` on, in the test world:
   - the log has `Nascente render API received: version 1, 32 cells per chunk; ready`, one `Nascente spring ...` line
     per spring, and every 10 s `Nascente bridge: x ms per tick (peak y), n chunk copies, m surface builds in 10 s`;
   - yellow points at the water cells' surfaces within 60 m of the camera, all on Nascente's own water. Orange bank
     markers are usually hidden: a bank cell has ground at or above the water level − 0.05 m (`BankTolerance`) and its
     marker is drawn at the water level, so it sits flush with or under the terrain and the depth test hides it;
   - Nascente looks exactly as before (the plugin asks for no layer yet).
   Report the bridge's ms per tick with a flowing river in view.

## 8. N1 steps: draw it

**Step N1.1: the shaders, the pass and the takeover.**

1. `git apply docs/nascente/n1-plugin.patch`. If it does not apply, redo each hunk by hand; every change is shown with its
   context. It makes these changes:
   - `WaterCommon.hlsli`: `float4 RiverParams` in `WaterGlobals` right before `ChopK`; `BaseGrad : TEXCOORD4` and
     `Flow : TEXCOORD5` in `WaterVertexOut`.
   - `WaterVS.hlsl`: writes 0 to both new outputs.
   - `WaterPS.hlsl`:
     - `grad += input.BaseGrad` after the swell gradient;
     - before the ripple loop, the flow set-up (`flow`, `flowing`, `flowPhase`, `flowWeight`);
     - in the loop, the two-phase ripple sample when `flowing`;
     - after the crest foam, the white-water block.
   - `tools/compile_shaders.py`: compiles `NascenteVS.hlsl` too.
   - `ShaderSet.cs`: `NascenteVS.hlsl` in `Files`, `NascenteVertexShader` compiled with the others and counted in `ok`.
   - `WaterRenderer.cs`:
     - `RiverParams` in `Globals` after `UnderwaterColor`, in the same place as in HLSL;
     - `PublishNascente` and its volatile flag, cleared in `ResetForSession`;
     - in `DrawInternal`: Nascente-only frames allowed; the detail clock from `NascenteBridge.TicksPerSecond` when no
       sea is handled; glare dimming and local lights only with a sea (N2 extends the lights);
       `NascenteRenderer.Select` before the pass; after the sea loop, the Nascente block (`Begin` if needed,
       `WriteGlobals(..., fresh: true)` with `FreshWater(...)` and `FreshCameraState`, `NascenteRenderer.Draw`, then
       the sea's vertex shader set back);
     - in `WriteGlobals`: a `fresh` flag (river colour, `RiverParams`, chop × `FreshChopScale` 0.3);
     - `WriteDetailVectors(..., chopScale)`.
   - `WaterOptics.cs`: `FreshColorLinear(config)`.
   - `Config.cs`: the three settings of section 5.
   - `WaterTakeover.cs`:
     - `WantShaders` also when Nascente is ready;
     - `nascenteHandled` (enabled, `NascenteWater`, no MSAA, renderer healthy, shaders ready, API ready with springs);
     - `NascenteBridge.WantedLayers = LayerSheets` when handled, else 0;
     - `WaterRenderer.PublishNascente`;
     - the state log line names Nascente;
     - session unload clears both.
   - `Plugin.cs`: `WaterRenderer.PublishNascente(false)` in the failure path.
2. Checks, all must pass:
   - `python -I tools/compile_shaders.py`: all 15 permutations OK, `NascenteVS.hlsl` included;
   - `dotnet run -c Release --project tools/NascenteBuilderTest`: `ALL PASSED`;
   - `dotnet build WaterModShader.sln -c Release`: 0 errors.
   Commit: `N1 step 1: draw Nascente's water`.

**Step N1.2: in-game checks (user).** Test world: a spring making a river down a slope into a pond, a still lake made with
`/nascente encher`, a dam of blocks, a boat on the lake, and the Water Mod's sea where the river ends if possible. Turn on
`GpuTiming`.

1. The sea looks exactly as in M7. `RiverParams` is 0 for it, and so are its new interpolators.
2. Nascente's flat billboard water is gone; the plugin's water is in its place, on rivers, the pond and the lake, the
   far lake planes included. The log says `Sea renderer: ...; Nascente drawn (1 spring(s))`.
3. Sun, cliff shadows, sky reflection and refraction work on it as on the sea. The shoreline follows the terrain, not the
   2 m cells. The dam's face cuts the water cleanly, with no water on its dry side.
4. Nascente's cascades, jets, wakes and hoses are still there.
5. With `DebugDraw` on, the yellow points lie on the surface on still water (within a few cm). On a slope they sit up to
   half a cell's drop above or below it (section 2, fact 5).
6. Rivers: the ripples run downstream; rapids and steep drops show white water; still water shows none.
7. `NascenteWater` off: Nascente's own water is back within a tick, and the plugin draws none. On again: swapped back.
   The same with `Enabled`.
8. Costs: `GPU WaterSurface` lines with the river in view, against the same view with `NascenteWater` off; and the
   `Nascente bridge` lines.
9. If possible, the same world as a multiplayer client: the water appears and follows the server's updates.

Report what looks wrong with a screenshot. These are the tuning knobs, so that fixes are small:
- the lift `LiftBase` / `LiftPerMetre`;
- `BankTolerance`;
- the white-water thresholds in `WaterPS.hlsl` (1.5 m/s, slope 0.15);
- `FreshChopScale`, `FlowPeriod`;
- the default `FreshWaterColor`.

**Step N1.3: fixes from N1.2, one commit each (`N1 fix: ...`), then log N1 in section 12.**

## 9. What was checked while planning

- **Nascente side:** `NascenteRenderApi.cs` and the 7 hooks, applied by `apply_hooks.py` to a copy of the current
  scripts, compiled with all of Nascente's other scripts at C# 6 (the game's mod compiler version) against the game's
  assemblies: 0 errors, 0 warnings. A C# 7 probe was rejected, so the version limit really applied. A second run of the
  script refuses to write. Every type the API uses is on the whitelist (`MyTuple` up to 6, `List`, `Dictionary`,
  `Array.Copy`, `Func`, `Action`).
- **Builder unit test** (`tools/NascenteBuilderTest`, 11 checks):
  - a pond: 100 water + 44 bank cells, flat, no flow;
  - a river on a 5 % slope, 0.3 m deep: 3.01 m/s downstream, as Manning gives;
  - one bank cell each side;
  - sea cells never drawn;
  - a dry cell below the water next to it not drawn;
  - two chunks sharing a pond: shared corners and border texels identical.

  Speed on .NET 10: 69–78 µs per surface build, 11 µs per change check. Hence at most 8 builds and 16 copies per tick.
- **Vertex placement** (`tools/nascente_vertex_precision.py`): the shader's maths emulated in float32 against
  `Nascente.Mundo` in double, on three planets (19, 60 and 120 km), chunks up to ~10 km from the spring. Vertex error
  0.009 mm with the camera 5 m away, 0.04 mm at 300 m, 0.36 mm at 4 km. The gap between neighbouring chunks is the same
  size.
- **Shaders:** the N1 edits plus `NascenteVS.hlsl` compiled in all 15 permutations with `d3dcompiler_47` (through
  `tools/compile_shaders.py`).
- **C#:** the pre-written files build for net48 and net10 against the publicized `VRage.Render11`. The two patches apply
  in order with `git apply` on `9fcf3a1`, and the result builds with 0 errors and 0 warnings. The game internals used:
  - `MyManagers.ArrayTextures.CreateRtvArray`;
  - `MyRenderContext.UpdateSubresource(DataBox, IResource, int)`;
  - `rc.VertexShader.SetSrv`;
  - `IArrayTexture.Resource`;
  - `MyManagers.Buffers.CreateIndexBuffer`;
  - `MyTransparentGeometry.AddPointBillboard`.
- **Game facts:** `MyAtmosphereRenderer.RenderGBuffer` is called every frame by `MyTransparentRendering.Render`; its
  early-out without atmospheres comes after the plugin's prefix, so airless worlds are drawn too.
  `CreateRtvArray` creates `Default`-usage slices with an SRV over the whole array, and re-creates them on a new device.

Not checked: anything in game. Not checked: cost on the GPU and on the game thread with real rivers (N0.2 and N1.2
measure them), or the look.

## 10. N2 and N3 steps; N4 to N6 outlines

N1's in-game test (section 12) set the agenda: the bridge ran at 2.4 ms a tick while a lake filled; the GPU cost of the
water pass was 3.2–3.6 ms with no sea in the world, about the sea's own cost per screen of water, with no way yet to
tell vertices from pixels. Shore foam was nearly invisible on Nascente's water: `ShoreFoam` scales the surf with the
sea state, which is at its minimum without swell, and Nascente's own foam along block faces went away with its sheets
(section 11). Under its water the plugin drew nothing of its own, since `FreshCameraState` always says "above".

The code of these steps was written and checked while planning: each patch applies on top of the last (N1 is commit
`5a0aadc`), and with all three applied `python -I tools/compile_shaders.py` compiles all 15 permutations,
`NascenteBuilderTest` passes (17 checks) and the build has 0 errors and 0 warnings. Nothing was tested in game.

### N2: costs and foam

**Step N2.1: the cost probe and the bridge's time budget.**

1. `git apply docs/nascente/n2-1-plugin.patch`. If it does not apply, redo each hunk by hand from the patch text. It
   changes:
   - `NascenteBridge.cs`:
     - copies stop once the bridge has used 0.15 ms of the tick (`CopyBudgetMs`), builds once it has used 0.35 ms
       (`WorkBudgetMs`); at least one of each still runs per tick, and a due chunk stays next in line;
     - the 10 s log line also gives the time per tick of the chunk lists, copies, builds and publish, and the number of
       ticks the budget stopped due work;
     - a `Nascente spring ...` line for every spring 5 s after it appears (a spring made later in the session had none).
   - `GpuTimer.cs`: timestamps around Nascente's draws and around the probe draw. The `GPU WaterSurface` line gains
     `Nascente draws avg x ms, max y ms (c cell + l lake chunks last frame)` and, with the probe on,
     `Nascente vertex probe avg z ms`.
   - `NascenteRenderer.cs`: `LastCellChunks`, `LastLakeChunks`.
   - `WaterRenderer.cs`: the timer calls around `NascenteRenderer.Draw`; with `NascenteCostProbe` on and a frame being
     timed, the same draw again under a depth state that never passes (made once with
     `MyManagers.DepthStencilStates.CreateResource`), so early-Z rejects every pixel and only the vertices and triangles
     cost anything.
   - `Config.cs`: `NascenteCostProbe` (section 5).
2. `dotnet build WaterModShader.sln -c Release`: 0 errors. Commit: `N2 step 1: cost probe and bridge budget`.

**Step N2.2: measure (user).** The N1 test world, `GpuTiming` on, nothing else changed.

1. Camera still over the lake, looking across it, `NascenteCostProbe` off: three `GPU WaterSurface` lines. Then on:
   three more.
2. The same along a flowing river.
3. Break the dam or start a fill (`/nascente encher`): the `Nascente bridge` lines while the water moves, and for 30 s
   after. Watch whether the drawn water visibly lags behind Nascente's (its cascades and buoyancy show where it really is).

Report the lines. What they decide:
- **Bridge:** fine if it averages under 0.3 ms and stays under ~1 ms while the water moves, and the drawn surface catches
  up within a few seconds once it settles. If the surface lags too long, raise `WorkBudgetMs` to 0.5 and measure again.
  If a phase other than builds dominates (chunk lists or publish with thousands of chunks), say so: that needs a plan.
- **GPU:** if the probe is at least 0.5 ms, or at least a third of the Nascente draws, the vertices matter: do step N2.5.
  Otherwise the cost is the shading of each water pixel, the same as the sea's, and the quality preset is the control
  (PLAN.md section 8); nothing to do. If the probe is about as long as the Nascente draws, early-Z did not reject its
  pixels and the probe tells nothing: report it.

**Step N2.3: foam.**

1. `git apply docs/nascente/n2-2-plugin.patch`. It changes:
   - `WaterCommon.hlsli`: `float4 FreshParams` in `WaterGlobals` right after `RiverParams`; `float BlockEdge : TEXCOORD6`
     in `WaterVertexOut`.
   - `WaterVS.hlsl`: writes 0 to `BlockEdge`.
   - `NascenteVS.hlsl`: `BlockEdge` = 1 at a corner touching a cell of code 3 (read across the chunk border, so the band
     is continuous), else 0; interpolated, it fades over the next cell.
   - `WaterPS.hlsl`:
     - `SeaSurf(seaState)`, the surf formula, split out of `ShoreFoam`;
     - `ShoreFoam(P, vertical, footprint, surf, extraDensity)`: the foam density is the larger of the shore band's and
       `extraDensity`, then patches, pulse and bubbles as before. For the sea the call passes `SeaSurf(seaState)` and 0,
       which gives exactly M7's foam;
     - Nascente water (`RiverParams.x > 0`): surf = `FreshParams.x + FreshParams.y × saturate(speed / 3 m/s)`, and
       `extraDensity` = `FreshParams.z × BlockEdge²`.
   - `NascenteSurfaceBuilder.cs`: bank cells on a block get code 3 (`CodeBlockBank`); banks are counted as code ≥ 2.
   - `NascenteBridge.cs`: `DebugDraw` marks block bank cells in pink-red.
   - `WaterRenderer.cs`: `FreshParams` in `Globals` right after `RiverParams`, in the same place as in HLSL; for Nascente
     it is set from `NascenteRenderer.ShoreSurf` (0.35), `ShoreSurfFlow` (0.5) and `BlockFoam` (0.8), 0 for the sea.
   - `tools/NascenteBuilderTest/Program.cs`: the dam check.
2. Checks, all must pass:
   - `python -I tools/compile_shaders.py`: all 15 permutations OK;
   - `dotnet run -c Release --project tools/NascenteBuilderTest`: `ALL PASSED`;
   - `dotnet build WaterModShader.sln -c Release`: 0 errors.
   Commit: `N2 step 3: foam on Nascente's water`.

**Step N2.4: foam in game (user).**

1. The sea, if the world has one, looks exactly as in M7, shore foam included.
2. A pond or lake shore: a thin, gently pulsing foam band at the waterline, broken into patches, weaker than a rough
   sea's.
3. River banks: more foam where the water runs fast.
4. A dam: a foam band about 2 m wide along the block face, on the water side. With `DebugDraw` on, pink-red points on
   the dam's cells.
5. Rapids and steep drops: white water, as in N1.
6. `Foam` at 0: all of it gone.

The knobs, if it looks wrong: `ShoreSurf`, `ShoreSurfFlow`, `BlockFoam` in `NascenteRenderer.cs`. The band along a dam
follows the 2 m cells: if the dam is diagonal to the spring's grid, the band shows steps under the bubbles.

**Step N2.5 (only if step N2.2 asks for it): level of detail.** Far cell chunks drawn on a coarser grid (step 2 or 4,
the mechanism the still lakes already use through `i4.z`), with a CDLOD-style morph by distance like `WaterVS.hlsl` so
neighbouring chunks of different steps meet without cracks, and `keep` taken over the step × step block of cells. Write
its code and checks in a planning session first, like the other patches.

**Step N2.6: fixes from N2.2 and N2.4, one commit each (`N2 fix: ...`), then log N2 in section 12.**

### N3: under Nascente's water, and lamps without a sea

How it works (all in `n3-1-plugin.patch`):
- **The level at the camera.** `NascenteRenderer.WaterAt(frame, point, ...)` projects the point on each spring's plane
  as Nascente's `Grade` does and finds its chunk in the published frame:
  - a cell chunk: `NascenteSurface.LevelAt` gives the height of the drawn triangle at the point (the index buffer's
    diagonal, so it matches the mesh exactly), the cell's ground (new: `NascenteSurface.Ground`, filled by the builder)
    and its code. The camera counts if the cell is drawn and the camera is above its ground less 1 m (not in a tunnel
    under the water). In a block bank cell the ground is not checked, as Nascente's `Mergulho` does next to walls: a
    swimmer against a dam is in the wall's 2 m cell;
  - a still lake (no cells read): the lake level if the camera's 16 m group is wet, down to `LakeDepth` (50 m) below it.
- **The camera state.** That level plus the lift is a flat water sphere through the camera's column, measured with the
  sea's own `MeasureCamera` (no swell, no tide): `Side` 1 above, −1 below, 0 at the waterline (per pixel). The Nascente
  surface pass gets it, so seen from below it draws the underside with Snell's window (M6). Over no Nascente water the
  state is "above", as in N1.
- **The volume pass.** When no sea needs it and the camera is in or at Nascente's water, the M6 volume pass runs for it
  with Nascente's colour and optics (`volumeFresh`), and the scene copies are made. Fully under, the atmosphere pass is
  skipped as under the sea. Glare dimming and the beam tint stay off in Nascente water: their sphere model would count
  the whole planet shell below the level as water.
- **Nascente's overlay.** The render thread publishes `FreshUnderwater` while it draws that volume. The takeover then also
  takes `LayerUnderwater`, unless `UseModUnderwaterFog` is on. Only while the plugin draws its own: in caves (N4) Nascente
  keeps its overlay.
- **Lamps without a sea.** With no sea handled, the frame's local lights are selected against Nascente's water: the level
  in the camera's column, else that of the nearest chunk (`NascenteRenderer.NearestSpring`, `NearestLevel`, from
  `Select`, which now runs before the light selection).

**Step N3.1: underwater and lamps.**

1. `git apply docs/nascente/n3-1-plugin.patch`. It changes:
   - `NascenteSurfaceBuilder.cs`: `NascenteSurface.Ground` and `LevelAt`; the builder fills `Ground`.
   - `NascenteRenderer.cs`: `LakeDepth`, `WaterAt`, `NearestSpring` and `NearestLevel`.
   - `WaterRenderer.cs`:
     - `FreshUnderwater`, cleared each frame;
     - in `DrawInternal`: `NascenteRenderer.Select` moved up; the Nascente camera state (`freshWater`, `freshCamera`,
       `freshVolume`); `LogCameraSide` for whichever water the volume is for; the lights against `freshLightWater` when
       no sea is handled; `nearWater`, `refraction` and `volumePending` also for Nascente; the surface pass uses
       `freshWater` and `freshCamera`; the volume record sets `volumeFresh` and `FreshUnderwater`;
     - `DrawVolumeInternal` passes `fresh: volumeFresh` to `WriteGlobals`;
     - `FreshWater(spring, radius)`.
   - `WaterTakeover.cs`: `LayerUnderwater` while `WaterRenderer.FreshUnderwater` and `UseModUnderwaterFog` is off.
   - `tools/NascenteBuilderTest/Program.cs`: four level checks.
2. Checks: `dotnet run -c Release --project tools/NascenteBuilderTest` gives `ALL PASSED`; the build has 0 errors. No
   shader changes. Commit: `N3 step 1: under Nascente's water, and lamps without a sea`.

**Step N3.2: in game (user).** The test world, `GpuTiming` on, `UseModUnderwaterFog` off.

1. Dive into the lake. The plugin's underwater shows: fog in the river colour, light fading with depth, caustics on
   the bed. Nascente's blue overlay is gone, and it comes back on leaving the water. The log says `Camera under the water`.
2. Look up: the underside with Snell's window, and the shore and sky through it.
3. Cross the surface slowly: at the waterline the screen splits per pixel, with no pop. Do it in a river too, where it
   is deeper than about 1 m.
4. Swim against the dam's wall under water: still under water.
5. A tunnel or cave under the lake, if the world has one: no plugin underwater there, Nascente's own as before.
6. Inside a boat's cabin below the waterline: fog inside. Known until N5; just confirm.
7. Lamps, with no sea in the world: a light or spotlight by the lake lights the water. Highlights from above; glow and
   lit bed from below.
8. `UseModUnderwaterFog` on: Nascente's overlay is back and the plugin draws no volume.
9. Costs: the `underwater volume pass` part of the `GPU WaterSurface` line while under water.

The knobs: `LakeDepth`; the ground margin (1 m) in `WaterAt`; the waterline margin is the sea's (`MeasureCamera`).

**Step N3.3: fixes from N3.2, one commit each (`N3 fix: ...`), then log N3 in section 12.**

### N4 to N6 outlines

**N4 caves.**
- Render API v2 adds `GetCaveQuads(springId, List<Vector3D>)`: the four corners of each cave water quad, as
  `DesenharCaverna` builds them in `CavQuads`.
- The plugin draws them as instances of a 1 × 1 grid with corners relative to the camera, using the same pixel shader,
  and takes `LayerCaves`.
- Underwater in caves: the cave level, from `Caverna`, enters N3's level lookup through a `"CaveLevelAt"` entry.

**N5 boat hulls.**
- For up to 8 grids near the camera touching water (sea surface or Nascente level), build a small map per grid. It sits
  in the grid's frame, on the plane of the two grid axes least aligned with gravity: for each block column, the lowest
  and highest block along the third axis.
- The pixel shader drops water pixels inside a column between those heights. This needs either a permutation with
  `clip` or a stencil pre-pass, chosen by measuring early-Z loss.
- Nascente's `CortarNaves` is the reference for the expected result.

**N6 release.**
- Agree with Nascente's author on how to version the API and where it lives.
- Test on a dedicated server with two clients. If the clients' 0.5 s updates step visibly, keep the previous surface per
  chunk and blend over 0.5 s (a second texel set with a per-instance blend factor, or a blend on the CPU into the upload).
- The river–sea junction, in a world with both: check for a gap or an overlap where `Mar` cells begin. With a sea, the
  local lights go to the sea, so Nascente's water near it gets none (N3 lights only a world without a sea).
- Write the README section with before-and-after shots, run PLAN.md section 7's matrix with Nascente, update the
  PluginHub entry.

## 11. Risks and known limitations

| Risk or limit | Answer |
|---|---|
| Nascente changes a meaning behind the API | The README lists what must bump `RenderApiVersion`. The plugin then logs and leaves the water to Nascente. |
| The hooks stop matching (the author reshapes `DesenharTudo`) | `apply_hooks.py` refuses to write; the 7 edits are simple to place by hand. Better: the author keeps them in Nascente itself. |
| Game-thread cost of copies and rebuilds | Budgets (16 copies, 8 builds a tick, and from N2 0.15 ms of copies and 0.35 ms in all per tick), round-robin polling, a 1 cm change threshold, neighbours rebuilt only near a change, and its own log line with the phases. While a lake fills, surfaces lag behind the water rather than cost the frame. Each rebuild allocates 19.6 KB; pool surfaces if GC shows. |
| Thin water on slopes dips under the terrain between 2 m samples | Nascente's `AguaVisivel` already hides thin films on steep cells; the lift (D10). |
| Waterfalls | A heightfield cannot show vertical water: Nascente's cascades stay as they are. |
| Water inside boat hulls | Until N5 (Nascente clipped its own billboards; the plugin's surface does not). |
| Under Nascente water, caves | Under its water from N3; caves stay with Nascente until N4 (the plugin takes the underwater overlay only while it draws its own volume, so Nascente's overlay still works in caves). |
| Under a still lake far from players | Its ground is unknown (no cells read): the camera counts as in it down to 50 m below the level (`LakeDepth`). |
| Camera in a boat's cabin below the waterline | Gets the underwater volume until N5 (Nascente's own overlay checks `CameraNaNave`). |
| Foam along block faces | Nascente registers it while drawing sheets, so it goes away while the plugin draws them. From N2 the plugin draws its own band along block bank cells (code 3); it follows the 2 m cells, not the block's own face. |
| More than 512 cell chunks in view | The rest are skipped, logged once. Nascente keeps at most 400 per spring. |
| Multiplayer 0.5 s steps | N6 if visible. |
| Local lights | From N3 in a world with no sea, against one water level (the camera's column, else the nearest chunk's), so a lamp by a river at another level is placed against the wrong height. With a sea, lamps go to the sea only. |

## 12. Progress log

### N0 — done 2026-12-05 (verified in game, still lake only)

- In-game result (game log `SpaceEngineers_20261205_011328683.log` and a screenshot): the log had `Nascente render API received: version 1, 32 cells per chunk; ready` and one spring line, `R0 61116.03 m, cell 2 m, 2266 chunk(s)`.
- Bridge cost per 10 s: averages 0.116, 0.119, 0.152 and 0.147 ms per tick. Peaks 7.86 ms in the first 10 s after load, then 2.30, 2.76 and 1.72 ms. 28 to 374 chunk copies and 22 to 108 surface builds per 10 s.
- The test world's spring was a still lake: Nascente's log shows `#377(lago)` with 2301 chunks, 0 to 3 of them awake, and one leak. The cost with a flowing river is still unmeasured; N1.2 check 8 measures it. The single-tick peaks of 1.7–2.8 ms after load are above the plan's estimate: watch them in N1.2.
- `DebugDraw`: yellow points on a 2 m grid on the lake, cut off at 60 m. Orange bank markers were not seen, by design: a bank cell has ground ≥ water level − 0.05 m (`BankTolerance`) and its marker is drawn at the water level, so the terrain hides it (N0.2 point 3 now says so).
- Nascente's look: the user reported no difference.

### N1 — done 2026-12-05 (look verified in game; both costs over the N2 thresholds)

- Commits: `25121ed` (N1.1, the patch as planned) and `ee82c1b` (the one fix from N1.2).
- **Fix from N1.2:** one awake lake chunk turned white. Nascente's lakes keep a few mm of level noise between cells, and in
  deep water Manning's formula turned that into the 6 m/s cap. Surface slopes under `StillSlope` = 0.01 now count as
  still, and the speed ramps in between 0.01 and 0.02. A lake case was added to `NascenteBuilderTest`. Side effect: rivers
  whose surface slope is under 1 % show no flow (no drifting ripples, no white water). If gentle rivers look dead, lower
  `StillSlope`; the noise slope is about 0.001 (3 mm over the 4 m central difference).
- **In-game result** (game log `SpaceEngineers_20261205_012739885.log`, 01:28–01:41, 1600 × 900, GTX 1050 Ti, preset
  Custom with refraction, reflections High, caustics; a world with no sea, so checks 1 and the river–sea junction were not
  tried): the user reported the N1.2 checks passed. The log has `Nascente drawn (1 spring(s))`, clean swaps when
  `NascenteWater` and `Enabled` were toggled, and no errors in 13 minutes. No multiplayer session (check 9 not run).
- **GPU `WaterSurface`** (all of it Nascente's, as there is no sea): 3.2–3.6 ms with the camera still over the lake,
  2–6 ms moving, and 5 s averages up to 10.3 ms while a new spring's lake filled. For scale, M5 measured the sea at High
  at 2.42 ms in the same setup, so per screen of water Nascente costs about what the sea does. The N2 threshold (grows by
  more than ~0.5 ms with rivers in view) is exceeded. Not yet known: how much of it is the vertex side (2285 chunks of
  32 × 32 cells, no level of detail) against the per-pixel shading shared with the sea. Measure that first in N2.
- **Bridge:** 0.09–0.14 ms per tick normally. For about 3 minutes (01:34:26–01:37:00), while spring #2938 replaced #377
  and its lake filled, it ran at 2.3–2.6 ms per tick with peaks up to 11.9 ms. Both budgets were saturated: 8 surface
  builds and 16 chunk copies per tick (4800 builds and up to 9596 copies per 10 s). That is far over the 0.3 ms target,
  so N2's "pool surfaces and lower the budgets" applies. A build costs far more in game than the .NET 10 benchmark's
  ~75 µs.
- **Nascente's own drawing** fell from 0.7–1.0 ms per frame (the N0 run) to 0.06–0.10 ms per frame with the plugin drawing.
- The bridge logs `Nascente spring ...` once per session, so the new spring #2938 got no line. It was drawn all the same.
