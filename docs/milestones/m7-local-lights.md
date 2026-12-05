# M7: Ship, station and character lights on and under the water

Status: built 2026-12-04, steps checked in game; cost (a) accepted, (b) open, (c) not measured.

**Deliverable:** Local lights on and under the water (section 16): highlights, lit foam, light in the water and spotlight beams, lamps under water seen from above and below, local light kept apart from daylight under water.

**Done when:** The checks in section 16.8 pass; with `LocalLights` Off the sea looks exactly as in M6.

`PLAN x.y` and "section x" below are section numbers of the old single-file PLAN.md, which code comments also cite; [PLAN.md](../../PLAN.md#where-the-old-sections-went) says where each one is now.

## Where it stands

Steps 1–6 are built. The user checked each of steps 1–5 in game before the next was started, and ran the step 6 cost sweeps (a) and (b); sweep (c) is not done yet. What is left before M7 can be closed is the list at the end of the [progress log](#still-to-do).

## 16. Work plan

Planned 2026-12-04. Written to be implemented step by step by an agent working at low effort: every step names its files, gives the code for the hard parts, and ends with a compile check, a commit and an in-game check by the user. Do the steps in order, and do not start a step before the user has reported on the previous one.

### 16.1 What the player sees when M7 is done

- **Above the water, at night:** every light near the sea puts a highlight on the water, which the waves stretch into a glinting path like the sun's column, and lights the foam near it. Light shining into the water makes the water glow in the light's colour; a spotlight aimed into the sea shows its beam as a cone inside the water, ending at the seabed. A lamp under the surface glows up through it.
- **Under the water:** the headlamp and ship lights light the terrain near them at any depth, dimmed by the water between the lamp, the terrain and the eye but not by the M6 daylight loss, and show their beams as cones in the water, shadowed where the game has a shadow map for that spotlight. Emissive surfaces (screens, lamp bulbs) stay bright. Lamps under the water mirror in the underside of the surface.
- With no light near the sea, and with `LocalLights` Off, the sea looks exactly as in M6.

### 16.2 How the game draws its lights (facts this plan relies on)

Sources: the decompiled `VRage.Render11` and the game's `Content/Shaders`.

1. **Order in the lighting stage** (`MyGBufferResolver.DoWork` → `MyLightsRendering.Render`). The LBuffer is cleared to black at frame start (`MyGBuffer.Clear`, called from `MyRenderScheduler.Init`). Then, all additive into the LBuffer: point lights (`RenderPointlightsTiled`, `Lighting/LightPoint.hlsl`), spotlights (`RenderSpotlights`, cone proxies, `Lighting/LightSpot.hlsl`, at most 32), then `RenderDirectionalEnvironmentLight` (`Lighting/LightDir.hlsl`: emissive + sky light + sun, fogged; and the sky). **So just before `RenderDirectionalEnvironmentLight` the LBuffer holds exactly the sum of the point and spot lights**, without emissive, sun or sky light.
2. **The game's point-light tiles can't be reused.** `Lighting/PrepareLights.hlsl` keeps a light in a 16×16-pixel tile only if its sphere meets that tile's depth range of the opaque scene. Over deep water that range is the seabed far below the surface, and tiles with only sky get no lights, so lights at the surface go missing exactly where the sea needs them.
3. **Where the frame's lights are.** The main view's cull query (`MyManagers.Cull.GetCullQueries()`, the entry with `ViewType == MyViewType.Main`) has `Results.PointLights` and `Results.SpotLights` (`MyList<MyLightComponent>`). The transparent stage's job, which records our pass, depends on the light-preprocess job (`MyShadows.SetVisibleLights` → `MyLightsRendering.PostprocessCulling`), so both lists are final when our pass runs. The lighting job reads them at the same time; both only read.
   - `PointLights` also holds glare-only spotlights (added by `SetVisibleLights`) and distant flare lights (`MyFlareRenderer.AddDistantFlares`): keep only `Data.PointLightOn`, as the game's `PreparePointLights` does. In `SpotLights` keep only `Data.SpotLightOn`.
   - `Data` is the light's original message data. The values the game's shaders use come from `WritePointlightConstants(ref MyPointlightConstants)` (the position is in **view** space, `ViewAt0`; the falloff is already transformed to `1 / (0.001 + (f / 1.5)³)`) and `WriteSpotlightConstants(ref SpotlightConstants)` (camera-relative world position, direction, up, aperture cos, range, colour, transformed falloff, and `ShadowMatrix`: camera-relative world → shadow and mask texture space, already transposed for HLSL; the method returns the reflector mask texture). A light with both spot and point on is in both lists, so it becomes two entries.
4. **Light model** (`Lighting/LightingModel.hlsli`). `GetAttenuation(d, range, falloff)` returns x = (1 − (d/r)⁴)³, the range window, and y = 1 / (1 + falloff·(d/r)²), the distance falloff. The point and spot passes add `att.x × CalculateLight(surface, L, color, 1, glossFactor, diffuseFactor × att.y)`; the spot pass also multiplies by the reflector mask and the shadow, with a hard cone (`dot(-L, direction) > apertureCos`). The specular is the game's Blinn-Phong (`SpecularPhong`) with a Schlick Fresnel on N·V scaled by gloss²; with f0 = 1 that Fresnel is 1.
5. **Spot shadows.** At most 4 shadow maps per frame (`MyShadows.PrepareSpotlights`, R32 depth, size `ShadowMemoryQuality.ShadowSpotResolution()`), found with `MyManagers.Shadows.GetShadowMap(light)` (null if the light has none). Sampled with `SampleCmpLevelZero(ShadowmapSampler, uv, z)`, the comparison sampler at s15 (`MySamplerStateManager.Shadowmap`), with a 7-tap PCF and `shadowFadeout`. The reflector mask is the `.r` channel sampled at the same uv with `TextureSampler`.
6. **Free slots.** b10 and t23–t31 are unused by the game's headers and by the plugin, which uses b8, b9 and t20–t22.
7. **Constant buffers.** `MyRenderContext.GetObjectCB(size)` returns one buffer per 16-byte-aligned size per context. Two of our buffers with the same size would be the same buffer and overwrite each other, and the atmosphere pass, which runs between our surface pass and the volume pass, may map a buffer of any size.

Every internal member named above was compile-checked against the publicized `VRage.Render11` on 2026-12-04 (game 1.210.014).

### 16.3 Design decisions

- **D1. The plugin's own light list.** Each frame, on the CPU, from the lists in 16.2 (3): the nearest lights whose sphere reaches the sea, capped by preset (8–32), uploaded to b10. Each light carries the pixel rectangle its sphere can cover, so the shaders skip it everywhere else for a few instructions. Not the game's tiles (16.2 (2)), and no compute pass.
- **D2. Forward lighting inside the existing passes.** The surface pass and the underwater volume pass loop over the list and use the game's own `GetAttenuation` and `CalculateLight`, so a light's highlight on the sea matches how the same light shades terrain. No new pass for the surface.
- **D3. Light in the water body is single scattering along the straight view ray.** It is not refracted: the plugin's refraction is a uniform screen shift, so the seabed and the lamp's bulb are drawn at their true place, and the glow must be too. Per light, the integral of the distance falloff along the part of the ray inside the light's sphere (and cone, for a spotlight) is analytic. That part is cut into 4 pieces of equal falloff integral: in each, the water loss (view path + path from the light) is integrated exactly as a linear optical depth between the piece's ends, and the range window, mask and phase (Henyey–Greenstein, g = 0.5) are taken at its middle; a spot shadow is the mean of 2 one-tap lookups per piece (8 per ray), placed by a fixed per-pixel offset (interleaved gradient noise). (Changed after the step 4 in-game checks: a shadow taken once per ray, at the point nearest the light, cut dark ghost bands through the glow away from the real shadow; one on/off shadow per piece then turned shadow shafts into stacked hard-edged slabs.) (Changed after the step 3 in-game check: one loss for the whole part, taken at the point nearest the light, turned long beams green and up to 10x too bright on one side and blue and too dark on the other, with a hard zigzag edge between. The new form is within 3% of brute-force integration at the median, 14% at the 95th percentile, over 160 random scenes.) Spotlight beams are cones, a ray that crosses a beam where it is shadowed is dark, and there is no ray marching. The strength follows the same law as the M6 sunlit in-scattering (`UnderwaterColor × extinction × irradiance / π`), times `LightScatter`.
- **D4. Under water, local light is separated from daylight with a copy.** A prefix on `MyLightsRendering.RenderDirectionalEnvironmentLight` copies the LBuffer (point + spot light, 16.2 (1)) into a borrowed texture. The volume pass dims daylight by the water above each point (as in M6), local light by the water between the lights and the point (estimated from our list), and keeps emissive at full strength (read from the G-buffer). Not done by replacing or text-patching the game's lighting shaders, which would break on game updates and clash with other plugins. The copy is only taken when the camera is at or under the water, armed a little before it gets there.
- **D5. Above the water, the seabed seen through the surface keeps the M4 vertical-path dimming for all its light**, local light included. Close enough for lights above the sea, and not worth a copy every frame.
- **D6. No new shader permutations.** Counts and flags are constants; with no lights the loops do nothing.

### 16.4 Data, slots and files

| Slot | Contents | Passes |
|---|---|---|
| b10 | `WaterLights` constant buffer: header + 32 × `WaterLightData` | surface, volume |
| t23–t26 | spot shadow maps, up to 4 | surface, volume |
| t27–t30 | spot reflector masks, up to 4 different textures | surface, volume |
| t31 | `WaterLocalLight`: the LBuffer copy taken before the directional pass | volume |
| t0–t4 | the G-buffer (`rc.PixelShader.SetSrvs(0, MyGBuffer.Main)`), for emissive | volume |
| s15 | `MySamplerStateManager.Shadowmap`, bound in every pass, also with `NO_SHADOWS` | surface, volume |

C# layout of one light, 160 bytes, matching `WaterLightData` in `WaterLights.hlsli` field for field:

```csharp
[StructLayout(LayoutKind.Sequential)]
public struct WaterLightGpu
{
    public Vector4 PosRange;     // xyz camera-relative world position, w range (m)
    public Vector4 ColorFalloff; // rgb colour, w falloff (the transformed value from Write*Constants)
    public Vector4 Factors;      // x gloss factor, y diffuse factor, z spot shadow slot 0-3 (-1 none), w mask slot 0-3 (-1 none)
    public Vector4 SpotDirCos;   // xyz spot direction, w aperture cos; -2 for a point light
    public Vector4 UpHeight;     // xyz radial up at the light, w height above the mean sea surface (m, + above)
    public Vector4 Rect;         // pixels: xmin, ymin, xmax, ymax
    public Matrix Shadow;        // spot: SpotlightConstants.ShadowMatrix exactly as returned; point: all zero
}
```

The buffer is `Vector4 LightParams` (x light count, y in-scatter strength: `LightScatter` in Full mode, else 0; z spot shadows on, 0/1; w local/daylight split bound, 0/1), `Vector4 LightParams2` (x 1 / spot shadow map size, or 0), then 32 lights: 32 + 32 × 160 = 5152 bytes. Always write all 32 entries; the count says how many are valid.

Files:

- `ClientPlugin/Shaders/WaterLights.hlsli`: **already written and compile-checked during planning.** All 14 permutations compiled with every function called from the surface and volume shaders and the G-buffer header included in the volume permutation. It holds the b10 layout, the texture slots and these functions: `WaterExtinction`, `LightTouchesPixel`, `LightAboveWater`, `WaterPathFromLight`, `SpotShadow`, `SpotMask`, `SpotFactor`, `LocalLightsSurface`, `LocalLightsDiffuse`, `ClipToCone`, `LocalLightsInScatter`, `LocalLightLoss`. The ray–cone clip was checked against brute-force sampling on 20 000 random rays, and the falloff integral against numerical integration on 2 000 cases. Change it only to fix a real problem.
- `tools/compile_shaders.py`: the offline compile check. It flattens includes like `ShaderSet` and compiles all 14 permutations with `d3dcompiler_47`. Run `python tools/compile_shaders.py` from the repository root after every shader edit; every line must say OK.
- New: `ClientPlugin/Render/WaterLights.cs`, `ClientPlugin/Render/LocalLightSplit.cs`, `ClientPlugin/Patches/LocalLightSplitPatches.cs`.
- Changed: `WaterCommon.hlsli`, `WaterPS.hlsl`, `Render/ShaderSet.cs`, `Render/WaterRenderer.cs`, `Config.cs`, `Render/WaterQualitySettings.cs`, `Patches/AtmosphereRendererPatch.cs`, `PLAN.md`.

### 16.5 Settings

New enum `LocalLightsMode { Off, Surface, Full }`. New options under a new separator `"Lights"`, after `Transparency`:

| Setting | Control | Default | Low / Medium / High / Ultra | Description in the dialog |
|---|---|---|---|---|
| `LocalLights` | dropdown | Full | Surface / Full / Full / Full | "Ship, station and character lights on the sea. Surface: highlights on the water and lit foam. Full: also light glowing in the water, spotlight beams, and under water local light kept apart from daylight." |
| `LocalLightCount` | slider 4–32, step 4 (a float like `MeshDetail`, rounded when used) | 16 | 8 / 12 / 16 / 32 | "How many of the nearest lights the sea uses." |
| `LocalLightShadows` | checkbox | true | off / off / on / on | "Spotlight shadows on the sea and in light beams (the game's spotlight shadow maps, at most 4)." |
| `LightScatter` | slider 0–3, step 0.05 | 1 | not driven by presets | "How brightly the water glows around lights and in spotlight beams." |

- The first three use `SetDriven` and are set in `ApplyPreset`; `LightScatter` uses `SetField`. Add `LocalLights`, `LocalLightCount` and `LocalLightShadows` to `WaterQualitySettings` (fields, `FromConfig`, `ForPreset`, `ToString`) and name them in the `Quality` description.
- `CostSweep`: add `High-NoLocalLights` (Off), `High-LightsSurface` (Surface) and `High-NoLightShadows`.
- Debug view: append `LocalLights` at the end of `WaterDebugView`, after `Underwater`, so the existing values keep their numbers; in the shader `#define DEBUG_LOCAL_LIGHTS 11`. It shows only the light the local lights add in each pass.

### 16.6 Steps

Every step ends the same way: `python tools/compile_shaders.py` (all OK), `dotnet build WaterModShader.sln -c Release` (0 errors), a commit named `M7 step N: ...`, then ask the user for the in-game check listed, and wait.

**Step 1: the light list (CPU only, nothing visible changes).**

1. Add `LocalLightsMode`, the four settings (16.5) and the `LocalLights` debug view to `Config.cs`, and the three driven ones to `WaterQualitySettings`. The cost-sweep entries wait for step 6.
2. Write `Render/WaterLights.cs`, a static class:
   - Constants `MaxLights = 32` (equal to `MAX_WATER_LIGHTS`), `ShadowSlots = 4`, `MaskSlots = 4`, `CbSize = 32 + MaxLights * 160`.
   - State reused every frame: `WaterLightGpu[] gpu = new WaterLightGpu[MaxLights]`, `IDepthTexture[] shadowMaps = new IDepthTexture[4]`, `ISrvBindable[] masks = new ISrvBindable[4]`, and candidate arrays (score keys, indices, light data) that only ever grow. No LINQ, no allocation per frame.
   - `public static int Count, SpotCount, ShadowCount, MaskCount, Candidates; public static float ShadowTexel, Scatter;`
   - `public static void Clear()`: `Count = 0; Scatter = 0;` and null the texture slots. Used when `LocalLights` is Off.
   - `public static void Select(WaterSnapshot water, Vector3D cameraPos, ref Matrix viewProj, int maxLights, bool shadows, float scatter, bool cameraAboveWater, double swellAmplitude)`:
     1. Find the main cull query: loop `MyManagers.Cull.GetCullQueries()` up to `Size`, take the `CullQueries[i]` with `ViewType == MyViewType.Main`. None → `Clear()`, return.
     2. Point lights: for `i < PointLights.Count`, skip unless `light.Data.PointLightOn`; `var c = default(MyPointlightConstants); light.WritePointlightConstants(ref c);`; position `Vector3.Transform(c.Light.Position, MyRender11.Environment.Matrices.InvViewAt0)` (view space → camera-relative world); range, colour, falloff, gloss and diffuse factors from `c.Light`; `SpotDirCos.w = -2`; no mask, no shadow, zero matrix.
     3. Spot lights: for `i < SpotLights.Count`, skip unless `light.Data.SpotLightOn`; `var s = default(SpotlightConstants); ISrvBindable mask = light.WriteSpotlightConstants(ref s);`; position `s.Spotlight.Light.Position` (already camera-relative world), direction `s.Spotlight.Direction`, aperture cos `s.Spotlight.ApertureCos`, range, colour, falloff and factors from `s.Spotlight.Light`, matrix `s.ShadowMatrix` as it is; `IDepthTexture shadowMap = MyManagers.Shadows.GetShadowMap(light)`.
     4. Keep a candidate only if its range is > 0.05, its largest colour channel is > 1e-4, its sphere reaches the sea and it is on screen. In double: `world = cameraPos + pos`, `rel = world − water.Center`, `r = rel.Length()`, `up = rel / r`, `tide = Dot(up, water.TideDirection) × water.TideHeight`, `h = r − water.Radius − tide` (height above the mean surface). Keep if `h − range ≤ swellAmplitude + 0.5` and, when the camera is above the water, `h + range ≥ −100`. On screen: `ComputeRect` (below) returns true.
     5. Score = `max(pos.Length() − range, 0)`; sort with `Array.Sort(keys, indices, 0, n)`; take the first `maxLights`.
     6. Fill `gpu[k]`, with `UpHeight = ((Vector3)up, (float)h)`. Shadow slot: when `shadows` and `shadowMap != null` and fewer than 4 slots are used, the next slot (and `shadowMaps[slot] = shadowMap`); else −1. Mask slot: the index of `mask` in `masks` (compare references), added if fewer than 4 are used; −1 if `mask` is null or all 4 are taken. `ShadowTexel = 1f / shadowMaps[0].Size.X` when any shadow slot is used, else 0. `Scatter = scatter`. Count the spot, shadow and mask entries for the log.
   - The pixel rectangle, in the row-vector convention `OceanQuadtree.ExtractSidePlanes` uses for `ViewProjectionAt0`; `res` = `MyRender11.ResolutionI`, the space of `SV_Position` in our passes:

     ```csharp
     /// <summary>Pixels the sphere (camera-relative centre p, radius r) can cover; false when it is off screen.</summary>
     private static bool ComputeRect(Vector3 p, float r, ref Matrix m, Vector2 res, out Vector4 rect)
     {
         rect = new Vector4(0, 0, res.X, res.Y);
         if (p.LengthSquared() <= (r + 1) * (r + 1))
             return true; // the camera is in or next to the sphere: the whole screen
         float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
         for (int c = 0; c < 8; c++)
         {
             float x = p.X + ((c & 1) != 0 ? r : -r), y = p.Y + ((c & 2) != 0 ? r : -r), z = p.Z + ((c & 4) != 0 ? r : -r);
             float cx = x * m.M11 + y * m.M21 + z * m.M31 + m.M41;
             float cy = x * m.M12 + y * m.M22 + z * m.M32 + m.M42;
             float cw = x * m.M14 + y * m.M24 + z * m.M34 + m.M44;
             if (cw <= 1e-3f)
                 return true; // a corner behind the camera: the whole screen (conservative)
             float px = (cx / cw * 0.5f + 0.5f) * res.X, py = (0.5f - cy / cw * 0.5f) * res.Y;
             minX = Math.Min(minX, px); maxX = Math.Max(maxX, px);
             minY = Math.Min(minY, py); maxY = Math.Max(maxY, py);
         }
         if (maxX < 0 || maxY < 0 || minX > res.X || minY > res.Y)
             return false;
         rect = new Vector4(Math.Max(minX, 0) - 1, Math.Max(minY, 0) - 1, Math.Min(maxX, res.X) + 1, Math.Min(maxY, res.Y) + 1);
         return true;
     }
     ```

   - Every 5 s while `DebugView == LocalLights` or `GpuTiming` is on: `Log.Info($"Local lights: {Candidates} near the sea, {Count} used ({SpotCount} spot, {ShadowCount} with shadow maps, {MaskCount} masks)")`. Once per session, log the three constant-buffer sizes (b8 `GlobalsSize`, b9 `InstancesSize`, b10 `CbSize`); if two are equal, pad b10 by 16 bytes (16.2 (7)).
3. `WaterRenderer.DrawInternal`: right after the loop that measures the camera states, when the frame's `settings.LocalLights != Off`, call `WaterLights.Select` once with the handled planet whose `|CameraState.Height|` is smallest (its `Amplitude` as the swell amplitude, `Side == 1` as "camera above the water"), the rounded `LocalLightCount`, `LocalLightShadows`, and `scatter` = `Config.Current.LightScatter` in Full mode, else 0. Otherwise call `WaterLights.Clear()`.

Check (user, in game): at night near a lit base on the shore, with DebugView `LocalLights`, the log line lists lights; the count drops when lights are switched off or the camera moves away; nothing on screen changed.

**Step 2: highlights and lit foam (surface pass, every preset).**

1. Move `#define WATER_IOR 1.33` and `FresnelWaterToAir`, unchanged, from `WaterPS.hlsl` to the end of `WaterCommon.hlsli` (before its `#endif`): `WaterLights.hlsli` needs them.
2. `WaterPS.hlsl`: `#include "WaterLights.hlsli"` on the line after `#include "WaterCommon.hlsli"`, and `#define DEBUG_LOCAL_LIGHTS 11` with the other debug defines.
3. `ShaderSet.Files`: add `"WaterLights.hlsli"` (the embedded fallback extracts only the listed files).
4. `WaterLights.Bind(MyRenderContext rc, bool split)`: map b10 like `WriteGlobals` does (`rc.GetObjectCB(CbSize)`, `MyMapping.MapDiscard`, write the two header vectors, then all 32 `gpu` entries, `Unmap`) and bind it with `rc.DeviceContext.PixelShader.SetConstantBuffer(10, cb.Buffer)`; `rc.PixelShader.SetSrv(23 + i, shadowMaps[i])` and `rc.PixelShader.SetSrv(27 + i, masks[i])` for i 0–3 (null for unused slots); `rc.PixelShader.SetSampler(15, MySamplerStateManager.Shadowmap)`. Header: `LightParams = (Count, Scatter, ShadowCount > 0 ? 1 : 0, split ? 1 : 0)`, `LightParams2 = (ShadowTexel, 0, 0, 0)`. Call `WaterLights.Bind(rc, false)` at the end of `WaterRenderer.Begin`. With `LocalLights` Off it still binds, with count 0.
5. `WaterRenderer.UnbindCommon`: `rc.DeviceContext.PixelShader.SetConstantBuffer(10, null)` and `rc.PixelShader.SetSrv(slot, null)` for slots 23–31. Leave s15 alone: the transparent stage binds the same sampler there itself.
6. `WaterSurfacePS` in `WaterPS.hlsl`:
   - After `uint2 pixel = ...`: `float2 pixelF = input.Position.xy; float3 localDebug = 0;`.
   - Just before `float3 shaded = 0;`: `float3 localFoam = above ? LocalLightsDiffuse(P, up, pixelF) : 0;` (computed once, used by both foams).
   - Opaque branch (the last `else`), after `shaded += MainDirectionalLight(surface) * shadow;`: `float3 lights = LocalLightsSurface(surface, pixelF, false); shaded += lights; localDebug += lights;`
   - Refraction branch from above, after `float3 reflection = skyReflection + MainDirectionalLight(specSurface) * shadow;`: `float3 lightSpec = LocalLightsSurface(specSurface, pixelF, false); reflection += lightSpec; localDebug += lightSpec;`
   - Shore foam in that branch: `float3 foamLit = ShadingParams.z * (bodyLight + localFoam);`.
   - Crest foam near the end: add `+ foamAlbedo * localFoam` to its `foamLit`.
   - Just before `if (debugOut.x >= 0)`, and so before the purple fallback for `debugView >= DEBUG_THICKNESS`: `if (debugView == DEBUG_LOCAL_LIGHTS) return float4(localDebug, 1);`.

Check (user, in game): at night at the scene of the M7 request screenshot, each light near the water makes a highlight that the waves stretch into a glinting path; foam near lights is lit; Quality Low (opaque sea) shows the highlights too; a character's headlamp and a spotlight block aimed at the water show the beam's mask pattern on the water; a railing between a shadow-casting spotlight and the water puts its shadow on the water (with `LocalLightShadows` on); `LocalLights` Off looks exactly like M6; DebugView `LocalLights` is black away from lights.

**Step 3: light glowing in the water, seen from above (Full mode).**

In the refraction branch from above, right after `float3 body = refracted * seabedLight * transmit + ScatterColor.rgb * bodyLight * (1 - transmit);`:

```hlsl
// M7: light of the local lights scattered by the water under the surface, along the straight view ray (the seabed
// and the lamps are drawn at their true place, PLAN 16.3 D3).
float3 glow = LocalLightsInScatter(P, P / dist, min(pathBehind, 200), pixelF);
body += glow;
localDebug += glow;
```

Check (user, in game): a spotlight on a pier or a boat aimed down into the water at night lights a cone of water that ends at the seabed; a light under the surface (a submerged interior light) glows up through it; `LightScatter` 0 removes the glow and 2 doubles it; nothing changes in daylight away from lights.

**Step 4: under the water, beams in the water and lamps on the underside of the surface.**

1. `WaterRenderer.DrawVolumeInternal`: after `WriteGlobals(...)`, call `WaterLights.Bind(rc, false)` again. What the surface pass put in b10 is not reliable any more (16.2 (7)), so always map it again. `UnbindCommon` already unbinds it.
2. In `UnderwaterVolumePS`, after `float3 inScatter = WaterInScatter(...);`:

   ```hlsl
   // M7: light of the local lights scattered towards the camera along the view ray, from the near plane on.
   float3 lightScatter = LocalLightsInScatter(ray * CameraFrac.w, ray / rayLen, path, position.xy);
   inScatter += lightScatter;
   ```

   After the existing `DEBUG_UNDERWATER` block: `if (debugView == DEBUG_LOCAL_LIGHTS) { o.InScatter = float4(lightScatter, 0); o.Transmit = 0; }`.
3. Surface seen from below (the `!above` refraction branch), after `shaded = through * (1 - F) + waterBody * F;`:

   ```hlsl
   // M7: lamps under the water mirror in the underside (water-to-air Fresnel: total internal reflection outside the window).
   SurfaceInterface underside = surface;
   underside.N = nb;
   underside.albedo = 0;
   underside.base_color = 0;
   float3 lampsBelow = LocalLightsSurface(underside, pixelF, true);
   shaded += lampsBelow;
   localDebug += lampsBelow;
   ```

4. Added after the in-game check: lamps above the water seen from below through Snell's window. `LocalLightsThroughWindow` (WaterLights.hlsli) gives each lamp above the water the sun's lobe around the refracted ray (falloff, cone, mask, shadow; gloss factor), added to `through` next to `sunLobe` in the `!above` branch.

Check (user, in game): under water at night the headlamp's beam is a soft cone in the water, bright near the lamp and fading with distance; a submerged spotlight's beam is a cone cut by terrain and darker where the game shadows it; looking up near a lamp under the water, its image shows in the underside of the surface outside Snell's window; day scenes without lights are unchanged.

**Step 5: under the water, local light kept apart from daylight** (closes the M6 TODO "lighting in deep water").

1. `Render/LocalLightSplit.cs`:

   ```csharp
   /// <summary>
   /// M7: under water, a copy of the LBuffer taken just before the game's directional/environment pass holds exactly the
   /// point and spot light (PLAN 16.2 (1)), so the volume pass can dim daylight and local light each by its own water
   /// path. Borrowed and cleared at frame start and released after the transparent stage ran, both on the render thread;
   /// the copy itself is recorded on the lighting job's context, which the GPU runs before the transparent stage.
   /// </summary>
   public static class LocalLightSplit
   {
       /// <summary>Set by the water pass each frame: the camera is at, under or close to the water.</summary>
       public static volatile bool WantedNext;
       /// <summary>Decided at frame start, so both jobs agree for the whole frame.</summary>
       public static bool ThisFrame { get; private set; }
       public static IBorrowedRtvTexture Texture { get; private set; }
       private static bool failed;

       // BeginFrame: Release(); ThisFrame = WantedNext && !failed && Config.Current.Enabled && !WaterRenderer.Failed
       //   && MyGBuffer.Main != null && MyGBuffer.Main.SamplesCount <= 1. If ThisFrame:
       //   Texture = MyManagers.RwTexturesPool.BorrowRtv("WaterLocalLight", lbuffer.Size.X, lbuffer.Size.Y, MyGBuffer.LBufferFormat);
       //   MyRender11.RC.ClearRtv(Texture, default(RawColor4));   (so a frame whose capture did not run reads zero local light)
       // Capture(rc): if ThisFrame && Texture != null: rc.SetRtvNull(); rc.CopyResource(MyGBuffer.Main.LBuffer, Texture);
       // EndFrame: Release();
       // Release: Texture?.Release(); Texture = null;
   }
   ```

   Each public method catches every exception: log it once, set `failed = true`, `ThisFrame = false`, release the texture. The water keeps rendering without the split (as in M6), and the split stays off for the session.
2. `Patches/LocalLightSplitPatches.cs`:

   ```csharp
   [HarmonyPatch(typeof(MyRenderScheduler), nameof(MyRenderScheduler.Init))]
   public static class RenderSchedulerInitPatch
   {
       public static void Prefix() => LocalLightSplit.BeginFrame();
   }

   [HarmonyPatch(typeof(MyLightsRendering), nameof(MyLightsRendering.RenderDirectionalEnvironmentLight))]
   public static class DirectionalLightPatch
   {
       public static void Prefix(MyRenderContext rc) => LocalLightSplit.Capture(rc);
   }
   ```

   In `TransparentConsumeWorkPatch.Postfix` add `LocalLightSplit.EndFrame();` after `GpuTimer.Collect();`.
3. `WaterRenderer.DrawInternal`, once per frame: `LocalLightSplit.WantedNext = settings.LocalLights == LocalLightsMode.Full && !Config.Current.UseModUnderwaterFog && (a handled planet has CameraState.Height < Math.Max(2.0, 2 * Amplitude));`. It is armed before the camera reaches the water, so the first frame under water already has the copy.
4. `WaterRenderer.DrawVolumeInternal`: `bool split = LocalLightSplit.ThisFrame && LocalLightSplit.Texture != null;`, passed to `WaterLights.Bind(rc, split)`; when true, also `rc.PixelShader.SetSrv(31, LocalLightSplit.Texture)` and `rc.PixelShader.SetSrvs(0, MyGBuffer.Main)`. After the draw: `rc.PixelShader.ResetSrvs(0, MyGBufferSrvFilter.ALL)` (`UnbindCommon` clears t31).
5. `WaterPS.hlsl`, inside the existing `#ifdef WATER_VOLUME`, before `struct VolumeOut`: `#include <GBuffer/GBuffer.hlsli>` and `Texture2D<float4> WaterLocalLight : register(t31);`. In `UnderwaterVolumePS`, before `float caustic = 0;`, add `float3 viewTransmit = transmit; float3 localFix = 0; float3 localShown = 0;`. At the end of the `if (!surface && !sky)` block, after the caustics:

   ```hlsl
   // M7: transmit now dims daylight (sun and sky light) by the water above the point. The game added the local lights
   // to this pixel before its directional pass, and the copy taken then (t31) holds exactly them: give them their own
   // loss (the water between each light and the point, then the view path), and keep emissive surfaces bright.
   [branch] if (LightParams.w > 0)
   {
       float3 local = WaterLocalLight.Load(int3(pixel, 0)).rgb;
       float3 localTransmit = viewTransmit * LocalLightLoss(q, position.xy, viewTransmit);
       SurfaceInterface g = read_gbuffer(pixel);
       float3 emissive = g.albedo * g.emissive * frame_.Post.BloomEmissiveness;
       localFix = local * (localTransmit - transmit) + emissive * (viewTransmit - transmit);
       localShown = local * localTransmit;
   }
   ```

   Then write `o.InScatter = float4((inScatter + localFix) * (1 - meniscus), 0);`, and in the `DEBUG_LOCAL_LIGHTS` block show `lightScatter + localShown`. `localFix` can be negative: do not clamp it. The blend computes `LBuffer × transmit + InScatter`, which is `daylight × transmit + local × localTransmit + emissive × viewTransmit`.

Check (user, in game): in daytime, dive to 100 m or more with `DarkDepth` 250: the water away from lights stays near black, but the headlamp lights the seabed in front of it (going to the water's colour with distance), lit cockpit screens and lamps stay bright, and crossing the surface shows no one-frame flash. DebugView `LocalLights` under water shows only lamp-lit terrain and beams; if it shows the whole scene, the copy holds more than local light: stop and report. Also answer the M6 question: does the game's auto exposure lift the deep black sea back to navy? (Report only; not fixed in M7.)

**Step 6: presets, cost and the log.**

1. Add the `CostSweep` entries (16.5). Check that changing the preset sets the three driven settings and that changing one of them by hand switches to Custom.
2. Measure with `GpuTiming` and `CostSweep` (the user runs them): (a) night, above the water, at the base from the request screenshot with 10–20 lights in view; (b) night, under water at 20 m with the headlamp and a lit grid; (c) day, open sea with no light near the water, which must match M6 within noise. Targets on the GTX 1050 Ti at 1600×900: in (a), High at most 0.3 ms above High-NoLocalLights; in (b), the volume pass at most 0.3 ms above M6, the copy included; in (c), no difference. If (a) is over: first lower the High count to 12, then skip `LocalLightsDiffuse` beyond 100 m.
3. PLAN.md: an M7 entry in the progress log (what was built, what the user saw, the measured costs), the M6 deep-water TODO marked done, section 11 updated.

### 16.7 Rules for the implementation

1. Do not use the game's tiled light buffers (t13/t14) or `MyLightsRendering.GatherLights` (it fills a static list and is not thread-safe).
2. Only read the cull lists and the lights, and call `Write*Constants` and `GetShadowMap`. Never change a list or a light.
3. `WaterLights.Select` runs every frame on the transparent stage's job thread: no LINQ, no allocation, no locks, no game-thread objects.
4. Keep the three constant-buffer sizes (b8, b9, b10) different, and map b10 again in the volume pass.
5. HLSL cannot index separate textures with a variable: keep the `switch` helpers in `WaterLights.hlsli`.
6. The glow follows the straight view ray: do not refract it.
7. `localFix` in the volume pass may be negative: never `saturate` or `max` it, or the InScatter output.
8. Unbind what you bind: b10, t23–t31, and the G-buffer SRVs in the volume pass.
9. After every shader edit run `python tools/compile_shaders.py`; nothing goes into the game that the offline compiler did not accept.
10. With `LocalLights` Off the output must be the same as M6: the loops run zero times and the split is not armed.
11. One step per commit. Do not start the next step before the user has reported the in-game check. Comments in the project's style (why, not what); new comments name the milestone (M7).
12. A failure in the split's patches switches only the split off (step 5); everything inside `WaterRenderer.Draw` and `DrawVolume` is already covered by the renderer's fail-safe.

### 16.8 Verification

| Scene | Expected |
|---|---|
| Night, the base on the shore from the M7 request screenshot, camera above the water | A highlight under every light near the water, stretched into a glinting path by the waves; lit foam near lights; a faint glow of the light's colour in the water below lights |
| Character on a pier, headlamp at the water | A bright patch with the headlamp's mask pattern on the water; a glowing cone in the water below it |
| Shadow-casting spotlight on a boat or pier, aimed into the water | A beam cone in the water ending at the seabed; a railing's shadow on the water and in the beam |
| Lamp under the surface, seen from above | A glow through the water around it, fading with its depth |
| Night, under water at 10–20 m | The headlamp beam as a soft cone; terrain lit by it; submerged lights glowing in the water |
| Day, 100 m or deeper, `DarkDepth` 250 | Darkness away from lights; the headlamp lights the seabed; emissive screens bright |
| Looking up from under the water near a lamp | Its mirror image in the underside, outside the window |
| Crossing the surface with the headlamp on | No pop, no one-frame flash |
| `LocalLights` Off, any scene | Identical to M6 |
| A base with 100+ lights | At most `LocalLightCount` used; no errors; no stutter |
| `LocalLightShadows` off, or the game's shadows off | Beams and highlights without shadows, no errors |
| `Refraction` off (Low) | Highlights and lit foam only |

Cost targets: step 6.

### 16.9 Known limitations after M7

- At most 32 lights (the nearest, count by preset), and spot shadows only for the spotlights the game itself gives one of its 4 shadow maps.
- Light in the water is single scattering; per light and ray the mask is taken at 4 points and the shadow at 8, with a fixed per-pixel offset: shadow shafts in beams have a fine grain at their edges that stays on the screen while the camera moves, and very thin occluders (railings, poles) can come out dotted. Up to 8 extra shadow lookups per pixel for each shadow-casting spotlight (at most 4). Measured in step 6: the glow costs ~1 ms with 4 lights at 1600×900 on a GTX 1050 Ti, over the 0.3 ms target, accepted.
- Refraction of light at the surface is ignored: light paths and the glow are straight.
- Above the water, the seabed's local light is dimmed by the vertical water path, like daylight (16.3 D5).
- Seen from below, the total internal reflection mirrors the water body and the lamps' highlights, not the glow around lamps.
- Under water, the water path of local light is a weighted average over the listed lights (weighted by falloff, cone, reflector mask and N·L, not shadow); light from a lamp not in the list is assumed to have travelled about as far as the view path.
- Under water the glow costs ~2.6 ms over M6 with the headlamp and one shadowed spotlight at 1600×900 on a GTX 1050 Ti (step 6, scene (b)); a half-resolution glow was tried and reverted for its look.
- Particles under water are still not dimmed (M6 TODO, candidate for M8). Light glare (`MyFlareRenderer`, AdditiveTop billboards added after the volume pass) is the exception: `GlareDimming` scales each glare on the CPU by the water transmittance along the straight line from the camera to the light (the sea as a sphere at the mean surface, swell ignored), with the volume pass's extinction. The glare is dimmed and tinted, not blurred by the water. The game's light beams (`ReflectorCone*` line billboards of spotlight blocks, searchlights and the headlamp) get the same dimming, and a beam whose middle is under water takes the glow's colour (`UnderwaterColor x extinction`) (`BeamTint`).

## Progress log

- **Light list** (step 1, `Render/WaterLights.cs`): each frame on the transparent stage's job thread, the main view's culled point and spot lights whose sphere reaches the sea, the nearest `LocalLightCount` of them, uploaded to b10 with each light's screen rectangle, spot shadow slot (the game's 4 spotlight shadow maps) and reflector mask. No LINQ, no allocation. New settings group "Lights": `LocalLights` (Off / Surface / Full), `LocalLightCount` (4–32), `LocalLightShadows`, `LightScatter`; the first three are driven by the Quality preset (Low Surface/8/off, Medium Full/12/off, High Full/16/on, Ultra Full/32/on) and changing one by hand switches to Custom. Debug view `LocalLights` (only the light the local lights add).
- **On the surface** (step 2): highlights with the game's own `GetAttenuation` / `CalculateLight`, cone, mask and 7-tap spot shadow, stretched by the waves like the sun's glint, and local light on shore and crest foam. Since step 6 one loop (`LocalLightsSurfaceAndFoam`) gives both, so the cone, mask and shadow are taken once per light.
- **Light in the water seen from above** (step 3 and fixes): single scattering along the straight view ray, analytic falloff integral per light, cut into 4 pieces of equal falloff with the water loss integrated exactly per piece (bending the light path at the surface was tried and reverted). Spotlight beams show as cones ending at the seabed.
- **Under water** (step 4 and fixes): the same glow in the volume pass, with 8 jittered one-tap shadow lookups per ray (2 per piece) so shadow shafts have soft, grainy edges instead of slabs; lamps under the water mirror in the underside (water-to-air Fresnel); lamps above the water seen through Snell's window as a lobe around the refracted ray.
- **Local light kept apart from daylight** (step 5, `Render/LocalLightSplit.cs`): near or under the water, in Full mode, a copy of the LBuffer taken just before the game's directional pass holds only point and spot light; the volume pass dims daylight by the water above each point (M6), local light by the water between the lights and the point, and keeps emissive surfaces at full strength. Closes the M6 deep-water TODO. Any failure switches only the split off. Step 6 fix (`2c5a6d2`): the water path of local light is averaged over the listed lights weighted by how much each lights the point, and that weight now has the reflector mask and N·L. Without them the headlamp (intensity 25, a 68° cone) outweighed a nearby base's lamps in its whole cone, also where its mask is dark, so their light on the seabed was dimmed by the short headlamp path: a brighter, hard-edged disc the size of the cone around the headlamp's spot. The user confirmed in game that the disc is gone.
- **Light glare under water** (fix after step 5, `c556cae`, `GlareDimming`): the game's glare (`MyFlareRenderer`, drawn after the volume pass) is scaled per flare on the CPU by the water transmittance along the straight line from the camera to the light, with the volume pass's extinction, so it is dimmed and tinted (not blurred) by the water.
- **Light beams under water** (fix after step 5, `42b01bd`, `BeamTint`): the game's `ReflectorCone*` beam billboards (spotlight blocks, searchlights, the headlamp) take the glow's colour when their middle is under water and are dimmed by the water path. The sea optics maths moved to `Render/WaterOptics.cs`, shared by the shader constants, the glare and the beams. The user confirmed in game that the beams are now cyan instead of white.
- **What the user saw:** each of steps 1–5 was checked in game before the next one was started, and the two fixes after step 5 came from those checks.
- **Green haze over the waves at dusk** (fix, 2026-12-05, the M5 sub-surface glow in `WaterPS.hlsl`): the user saw the waves in front of a low sun covered in a green haze. Cause: the glow's cos⁴ lobe around the sun, a crest weight that was already 0.2 at mean height and full from 57 % of the crest height up, and a boost at grazing angles made it light most of the sea in that direction; at a low sun it was several times brighter than the sunlit water body there, and its tint (the sea colour pushed further to green) on the teal `SeaColor` 20, 90, 90 (default since `62c3c37`) came out green. Fix: a cos⁸ lobe, `smoothstep(0.25, 0.75, crestNorm)` so only the upper part of the crests glows, × (1 − Fresnel) for the light leaving the water instead of the grazing boost (about 4× less on far water), and the sea colour's own hue. The user confirmed in game that the haze is gone (2026-12-05).
- **Flickering white dots on the sea** (fix, 2026-12-05, `OceanQuadtree.cs`, `WaterVS.hlsl`): the user saw small white dots flickering across the water. Cause: slits in the mesh where a coarse patch met a finer one. The split used the nearest point of a bound that included the swell and tide, so a finer patch could sit up to ~1.6 patch edges (plus that slack) beyond the split range, while the coarse patch started morphing at the split range itself: its odd edge vertices slid along the edge while the finer patch kept a vertex at their unmorphed place, and with the swell the two edges no longer met. An offline port of the node selection found ~1000 such vertices per view; same-level neighbours also morphed slightly differently, since each took the window from its own patch edge. Fix: split by the distance to the plain sphere (what the shader morphs by); morph each vertex between (`MeshDetail` + 1.8) and 1.9 × `MeshDetail` edges, the edge taken from the cube-sphere's stretch at the vertex so neighbours agree; build vertices from exact cube coordinates (face axes, corner, grid step) so shared vertices get the same bits. The offline check then finds no slit, no level jump > 1 and no same-level disagreement for cameras at a face centre, near an edge and at a cube corner, `MeshDetail` 3–5. `MeshDetail` now starts at 2.5 (below that there is no room for a morph window). Also fixed: the horizon cull took a node's chord for its arc, which culled every root face with the camera near a cube corner (no sea there at all). The user confirmed in game that the dots are gone (2026-12-05); the cube-corner cull fix is not checked in game.
- **Rare dots left, at a low angle towards the horizon** (fix, 2026-12-05, `WaterVS.hlsl`): the user still saw a dot now and then. The offline check had only looked at borders inside one cube face. Across the 12 cube edges, two faces can number the shared edge in opposite directions, so a half-morphed odd vertex slid one way on one face and the other way on the next: gaps of up to 14 m in the check, in the morph rings that cross a cube edge. Odd vertices now slide towards their face's centre lines (smaller |a|, |b|), which is the same point from either face (0 mm in the check, with no level jump or unmorphed fine/coarse border across faces either). The morph distance is now taken from the planet centre instead of the patch's own origin, so every patch sharing a vertex computes it from the same bits; that replaces the 1/256 quantisation, which still let a rare vertex fall on either side of a step. The user still saw rare dots after this (2026-12-05).
- **The last rare dots: one anchor for all patches** (fix, 2026-12-05, `OceanQuadtree.cs`, `WaterVS.hlsl`): each patch placed its vertices from its own centre (origin, direction and noise lattice split), so two patches did different float sums for a shared edge vertex. An offline float32 check put ~60 % of shared vertices a fraction of a millimetre apart; the rasterizer snaps to 1/256 pixel, so most of that vanished, but now and then a vertex fell on the other side of a snap step and left a one-pixel hole. Now every patch uses one anchor per frame, the camera's direction rounded to float, with its sphere point and noise split (written into each instance, so the b9 layout is unchanged): 0 mismatches in the same check. Precision near the camera is as before (offsets are small there); the per-patch noise split on the CPU is gone. The user confirmed in game that the dots are gone (2026-12-05).
- **The character's shadow on the water lagged, moved in steps and doubled** (fix, 2026-12-05, `Patches/ShadowCascadeSkipPatch.cs`, `SunShadow` in `WaterPS.hlsl`): seen up close, looking down at the water. Cause: `MyShadowCascades.PrepareQueries` stops re-rendering a cascade that held fewer than 10 opaque pixels last frame (`MyRenderSettings.ShadowCascadeUsageBasedSkip`, on by default) and clears its bit in `ValidCascades`, but still gives it this frame's matrices. The count only sees the opaque depth buffer, which the sea is not in, so over open water the near cascades were skipped and the sea read an old map through new matrices: the shadow trailed the character, jumped when the cascade was next drawn, and a blend with the next cascade showed a second copy. The game's own main-view gather does not check validity either (it never samples where there are no opaque pixels); its forward and transparent shading does. Fix: while the sea was drawn last frame, the skip is switched off for that one call (prefix) and put back right after (finalizer); any error switches only that patch off. As a safety net, `SunShadow` steps past invalid cascades (the game's `CalculateCascadeIndexFromSplitAndSkipInvalid` rule). Cost: near cascades over open water are drawn again every frame, with whatever casters are near the camera (the character, nearby grids); not measured. The user confirmed in game that the shadow now follows smoothly (2026-12-05).
- **Cost sweep** (step 6): new steps `High-NoLocalLights` (the M6 sea), `High-LightsSurface`, `High-NoLightShadows`, and `High-again` right before them, because the same settings drifted by ~1 ms over one 80 s sweep. With `GpuTiming` on, the volume pass also times a stand-in copy of the same size and format (the real copy runs on the lighting job, outside the timed bracket) and logs `local-light copy` and `volume + copy`.
- **Measured cost** (GTX 1050 Ti, 1600×900, ms of GPU for the surface pass):

| Scene | High-NoLocalLights | High-LightsSurface | High / High-again | High-NoLightShadows |
|---|---|---|---|---|
| (a) night, camera 2 m above the water at the base, 4 lights (2 spots with shadow maps, 1 mask), first sweep | 3.50 | 4.80 | 5.67 | 4.98 |
| (a) after merging the highlight and foam loops | **3.07** | **3.23** | **3.99 / 4.66** | 4.14 |

  Highlights and lit foam cost ~0.16 ms, within the 0.3 ms target. The glow in the water costs ~0.9–1.6 ms with these 4 lights, over the target; the plan's fallbacks (High count 12, no foam light beyond 100 m) do not touch the glow, and the user accepted the cost (2026-12-04). Run-to-run noise is ~0.7 ms (High vs High-again, same settings), so spot shadows could not be told apart. The local-light copy measured 0.114 ms (one window with the camera under water). Ways to cut the glow later: fewer pieces and shadow taps per ray (coarser shafts), or the glow at half resolution in its own pass.
- **Measured cost under water** (scene (b): night, 20 m under water, headlamp and a lit grid, 3 lights: 1 spot with a shadow map and a mask; ms of GPU for the volume pass, the local-light copy timed separately by its stand-in):

| | High-NoLocalLights (M6) | High-LightsSurface | High / High-again | High-NoLightShadows |
|---|---|---|---|---|
| Volume pass | 0.69 | 0.68 | 3.39 / 3.25 | 2.29 |
| Local-light copy | — | — | 0.10 / 0.10 | 0.10 |
| Volume + copy | 0.69 | 0.68 | **3.49 / 3.35** | 2.39 |

  The copy costs 0.10 ms. The glow in the water is ~2.6 ms over M6 (target 0.3 ms): under water a lamp's sphere holds the camera, so every pixel traces it; ~1.6 ms without shadows, and ~1 ms more for the 8 shadow lookups per ray of the one shadowed spot (their per-pixel offsets also scatter the texture reads). Noise here is small (High vs High-again 0.14 ms). **Tried and reverted:** the glow at half resolution in its own pass before the volume pass, upsampled with depth-aware weights (`LightGlowResolution` Half / Full; `07a4968`, fixes `c3b9abf`, `b86acd4`, reverted in `3883ad0`). In game it first showed a diagonal grid (the shadow taps' interleaved-gradient offsets taken at every second pixel), and after fixing that it stayed grainy inside the beams even with a 4×4-texel tent upsample; the user did not like the look, and its cost was never measured. The underwater glow stays at full resolution; its cost is still open.

### Still to do

Left for another day, 2026-12-04:

  1. Sweep (c): day, open sea, no light near the water; camera still, `GpuTiming` and `CostSweep` on, the `GPU WaterSurface` lines from `%APPDATA%\SpaceEngineers\SpaceEngineers_*.log`. Target: High equal to High-NoLocalLights within noise (with no lights the loops run zero times).
  2. Decide on the underwater glow's cost from (b) (~2.6 ms over M6): accept it like (a), or cut it with fewer glow pieces / shadow taps per ray (the step 4 fixes made the shafts smooth with 4 pieces and 8 taps, so fewer brings back coarser shafts). The half-resolution pass is ruled out (look).
  3. Step 5 question, report only: diving deep in daytime, does the game's auto exposure lift the black deep sea back to navy?
  4. Then close M7: tick the milestone in section 6 as done.
