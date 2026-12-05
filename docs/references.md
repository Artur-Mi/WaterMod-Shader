# References

Where to read the code this plugin depends on, and the files that matter in it.

## Where the sources are

- **The game** (Space Engineers 1.210.014): the decompiled code through the `se-dev-game-code` skill. The game's shader
  headers (`.hlsli`) are only in the install, under `<game>/Content/Shaders`; the skill's copy has only the `.hlsl`
  files. `tools/compile_shaders.py` and `ShaderSet` include from the install.
- **The Water Mod** (Steam Workshop 2200451495, source on GitHub at `jakarianstudios/SE-Water`): the copy studied is
  V3.22, in the `se-dev-mod` skill's local mods (`watermod-misterplace`, under `Data/Scripts/Water/Water`). It may
  differ from the live Workshop release; the M0 check found every member the plugin uses in the live mod.
- **Other plugins** (WaterShading, se-aurora, Anomaly): through the `se-dev-plugin` skill.
- **Skills**: the `se-dev` skill lists the others (source: https://github.com/CometWorks/skills).
- **Template**: CometWorks/client-plugin-template, which this repository was made from (M0).

## Files (section 14 of the old PLAN.md)

- Mod rendering: `Components/WaterRenderComponent.cs`, `SessionComponents/WaterRenderSessionComponent.cs` (underwater
  fog override)
- Mod waves: `Components/WaterComponent.cs` (`GetClosestSurfacePointFromNormalLocal`, `Simulate`),
  `Utils/FastNoiseLite.cs`, `Utils/WaterUtils.cs` (`GetWaveModifier`)
- Mod API: `API/WaterModAPI.cs`, `SessionComponents/WaterAPIComponent.cs`
- Frame order: `MyRender11.DrawGameScene`, `MyRenderScheduler.Done`, `MyTransparentRendering.Render`,
  `MyAtmosphereRenderer.RenderGBuffer`
- Lighting resources: `MyLightsRendering` (directional light pass), `MyBillboardRenderer.BindResourcesCommon`,
  `MyGBuffer` (LBuffer formats, depth, MSAA)
- Game shaders: `<game>/Content/Shaders/` (`Frame.hlsli`, `Common.hlsli`, `Lighting/*.hlsli`, `Shadows/Csm.hlsli`,
  `Transparent/Atmosphere/*`)
- Example plugins: se-aurora (`Aurora/AuroraRenderer.cs`, `Patches/AtmosphereRendererPatch.cs`, `Aurora.xml`),
  WaterShading (`Shared/WaterMarking.cs`), Anomaly (`wiki/Frame-graph.md`)

## Added since

- Local lights (M7): `MyLightsRendering.Render` and `RenderDirectionalEnvironmentLight`, `MyManagers.Cull`
  (`GetCullQueries`), `MyLightComponent.WritePointlightConstants` / `WriteSpotlightConstants`, `MyShadows`
  (`PrepareSpotlights`, `GetShadowMap`), `Lighting/LightingModel.hlsli` (`GetAttenuation`, `CalculateLight`),
  `Lighting/PrepareLights.hlsl`. The facts taken from them are in
  [M7 section 16.2](milestones/m7-local-lights.md#162-how-the-game-draws-its-lights-facts-this-plan-relies-on).
- Underwater fog (M6): `MySectorWeatherComponent.ApplyCurrentWeather`.
- Glare and beams (M7): `MyFlareRenderer.Draw`, the `ReflectorCone*` billboards of spotlight blocks, searchlights and
  the character's headlamp.

## Prior art

| Plugin | What it does | What we take |
|---|---|---|
| **Water Shading** (blazeblue32/WaterShading, on PluginHub) | Keeps the mod's billboards; patches the game's billboard shader to add sun shadows and haze | Its rules for recognising sea materials |
| **Aurora Borealis** (viktor-ferenczi/se-aurora) | Ships `.hlsl` as Pulsar assets, flattens includes, compiles with the game's compiler, draws from a hook on `MyAtmosphereRenderer.RenderGBuffer`, switches itself off on the first error | The whole ship / compile / hook / fail-safe pattern |
| **Anomaly Shader Framework** (PhoenixTheSage/Anomaly) | Framework for shader packs: owned passes, extra G-buffer targets, a velocity buffer for DLSS | Its documentation of the frame order |

More on each in [design.md section 3](design.md#3-prior-art-studied).
