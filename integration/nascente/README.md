# Nascente render API (version 1)

For the Nascente mod (Water Source, github.com/fastpt2025/WaterModSpace). It lets the Water Mod Shader client plugin draw
Nascente's rivers, lakes and ponds as a real GPU water surface, lit like the terrain (sun, shadows, sky reflections,
refraction, depth colour, foam on rapids). Nascente keeps everything else: the simulation, buoyancy, pumps, cascades,
jets, wakes and hoses. The plan behind it is [PLAN-NASCENTE.md](../../PLAN-NASCENTE.md).

**Players without the plugin see no difference.** Nascente stops drawing a layer only while a renderer confirms, at least
every 2 seconds, that it draws it. If the plugin stops (error, removed, turned off), Nascente draws everything again within
2 seconds.

## What to add

1. Copy [NascenteRenderApi.cs](NascenteRenderApi.cs) into `Data/Scripts/Nascente/`, next to `Nascente.cs`. It is one
   more part of `public partial class NascenteSession` and only adds members.
2. Make the 7 small edits below in `Nascente.cs`, by hand or with the script:

   ```powershell
   python apply_hooks.py "<mod folder>\Data\Scripts\Nascente\Nascente.cs"
   ```

   The script finds each edit by its exact text and writes nothing if one of them no longer matches.

Both were compiled together with Nascente's other scripts (state of 2026-12-05) at C# 6, against the game's assemblies,
with no errors or warnings. They only use names already on the mod whitelist (`MyTuple` up to 6 items, `List`,
`Dictionary`, `Array.Copy`, `Func`, `Action`).

### The 7 edits in Nascente.cs

1. `EnviarApi()`: add the render API to the dictionary Nascente already sends on message id 2026112801.

   ```csharp
   // before
   MyAPIGateway.Utilities.SendModMessage(ApiId, new Dictionary<string, Delegate>
   {
       { "Altura", new Func<Vector3D, double>(AlturaNaAgua) },
   });
   // after
   var api = new Dictionary<string, Delegate>
   {
       { "Altura", new Func<Vector3D, double>(AlturaNaAgua) },
   };
   AddRenderApi(api);
   MyAPIGateway.Utilities.SendModMessage(ApiId, api);
   ```

2. `DesenharTudo()`, right after `var cp = cam.Position;`:

   ```csharp
   int ext = ExternalLayersNow();   // layers the Water Mod Shader plugin draws instead (render API)
   ```

3. Still water (lakes and resting chunks), `if (refazer)` becomes `if (refazer && (ext & ExternalSheets) == 0)`.
4. `_desenho.AddRange(s.CacheLago);` becomes `if ((ext & ExternalSheets) == 0) _desenho.AddRange(s.CacheLago);`.
5. Moving water: `if (refazerMov)` becomes

   ```csharp
   if ((ext & ExternalSheets) != 0) { }   // surface drawn by the plugin; the cache above still feeds the cascades
   else if (refazerMov)
   ```

   `AtualizarCache` above it keeps running, because `DesenharCascatas` reads `Molh`. The cascades keep being drawn.
6. `DesenharCaverna(s, cp, sol, anda);` becomes `if ((ext & ExternalCaves) == 0) DesenharCaverna(s, cp, sol, anda);`.
7. `Mergulho(cp, cam);` becomes `if ((ext & ExternalUnderwater) == 0) Mergulho(cp, cam);`.

The plugin's first milestone only takes `ExternalSheets`. Caves and the underwater overlay stay with Nascente until later
milestones take them.

## The contract

All calls come from the plugin's update on the game thread, between Nascente's own updates. Nothing is called from the
render thread.

| Key | Type | What it does |
|---|---|---|
| `RenderApiVersion` | `Func<int>` | 1. Change it only when an existing entry changes meaning; adding entries keeps the version. |
| `ChunkCells` | `Func<int>` | `Bloco.C` (32). The plugin turns itself off for any other value. |
| `GetSprings` | `Action<List<MyTuple<long, long, Vector3D, Vector3D, Vector3D, float>>>` | Fills the list with (id, planet id, `Centro`, `Origem`, `Dir`, `Cs`) for every spring whose planet is known. The plugin derives `Frente` and `R0` exactly as `Nascente.Iniciar`. |
| `GetChunks` | `Action<long, List<MyTuple<int, int, int, float, int>>>` | For a spring: (bx, by, state, `LagoNivel`, `LagoMask`) of every chunk with something to draw. state = `Estado(b)`: 1 still lake, 2 resting cells, 3 moving cells. |
| `CopyChunk` | `Func<long, int, int, float[], float[], byte[], bool>` | Copies `G` and `W` of a cell chunk into the caller's arrays, plus per-cell flags: 1 `AguaVisivel`, 2 `Mar`, 4 `Bl`, 8 `Amostrado`. False if the chunk is gone or not read yet. |
| `SetExternalLayers` | `Action<int>` | Layers the plugin draws: 1 `ExternalSheets`, 2 `ExternalUnderwater`, 4 `ExternalCaves`. Called every tick; Nascente ignores it after 2 s without a call. |

Cost on Nascente's side: `CopyChunk` runs `AguaVisivel` once per cell (1024 per chunk). The plugin calls it at most 16 times
per tick: moving chunks about 10 times a second, resting chunks every 2 seconds. In exchange, Nascente no longer builds its
sheet billboards while the plugin draws them.

## Things that would break the plugin

- Changing what `G`, `W`, `LagoNivel` or the spring frame mean (heights above `R0`, the plane `Origem + Dir x + Frente y`
  projected from `Centro`), or the 4 x 4 lake mask layout (bit `gi + gj * 4`).
- Changing `AguaVisivel`, `Estado` or `Bloco.C` is fine: the plugin uses whatever they return.
- If any of these change, bump `RenderApiVersion`. The plugin then leaves the water to Nascente and logs it, until it is
  updated.
