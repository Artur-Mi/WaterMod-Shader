# M4: Transparency

Status: built 2026-12-04, partly verified in game.

**Deliverable:** Transparency: scene copies, refraction, absorption and scattering, shore fade and foam, caustics.

**Done when:** Shallow water shows the seabed and shades from turquoise to deep blue; the shore edge is soft; no halo around ships at the waterline.

`PLAN x.y` and "section x" below are section numbers of the old single-file PLAN.md, which code comments also cite; [PLAN.md](../../PLAN.md#where-the-old-sections-went) says where each one is now.

## Progress log

- Setting `Refraction` (on by default; off = the Low preset: no scene copies, the opaque M3 sea), `Caustics`, `Clarity` (0.2–4), `OverrideColor` + `SeaColor` (sRGB, converted to linear). Debug views `Thickness`, `Refraction` (red = rejected offset, green = offset size), `Caustics`; they show purple when the refraction shader is not in use.
- Scene copies (`WaterRenderer.Begin`, only when a handled sea has visible patches): `BorrowRtv(LBuffer size, MyGBuffer.LBufferFormat)` ← `CopyResource(LBuffer)` and `BorrowDepthStencil(..., HqDepth)` ← `CopyResource(MyGBuffer.Main.DepthStencil)` (MSAA never gets here, so it is the resolved depth); bound at t20 (colour) and t21 (`SrvDepth`), unbound and `Release()`d in `End`. The copies sit inside the `WaterSurface` profiler block.
- Shader permutations: 4 shadow variants × `WATER_REFRACTION` (`ShaderSet.Variant`). First in-game bug: `Begin` still picked the pixel shader by shadow variant only, so the refraction set was never used.
- `Shaders/WaterPS.hlsl` (refraction set, camera above the surface; from below the M3 opaque look is kept until M6):
  - Thickness along the view ray from the depth copy (`compute_depth`; hardware depth 0 = sky → 10 km).
  - Refraction: screen-space shift by the view-space surface slope × min(thickness, 6 m) × 0.6, ÷ view depth; rejected (unshifted sample used) when the shifted depth is in front of the water, so objects at the waterline get no halo. Normals and specular calm down in the first ~1.5 m of thickness.
  - Absorption per channel from the sea colour, σ = (0.04 + 0.26 × (1 − colour / max channel)) / Clarity per metre, over the refracted view path plus the vertical depth to the seabed; in-scattered colour = sea colour × 0.3 × (sun × shadow × N·L / π + ambient diffuse). Surface reflection (IBL + sun specular) on top, weighted by Schlick Fresnel.
  - Soft edge: fade to the scene copy over 0.6 m of view thickness and 2 cm of vertical depth, applied after `Fog` (the copy is already fogged).
  - Caustics: two drifting cellular-like noise layers at the seabed point moved along the sun to where its light entered the water; faded by depth (e^(−d/5 m)), distance (300 m) and sun height; zero where the CSM puts the seabed in shadow. Bug found in game: scaling the ripple layers' camera-anchored offset without its integer cell made the pattern jump whenever the drift or the camera crossed a cell; the caustics now have their own lattice split done in double on the CPU (`CausticCell/Frac`).
  - Shore foam: measured by the **vertical** water depth at the unshifted point behind (a property of the world point). Using the view-ray thickness painted whole submerged faces of blocks white. Bubbly cellular foam (3 and 7 /m, warped), broken into ~3 m patches, a gentle 7 s pulse out of step along the shore, a thin line at the waterline; amount and width scale with sea state; far away it fades to its average coverage. World-fixed lattices `ShoreCell/Frac`.
- Tried and dropped: an independent swash (run-up / back-wash) and wet sand. The swash made the visible waterline drift from the mod's (the mod has none; the edge now moves only with the mod's swell and tide). Wet sand was tried as a band above the waterline (ran ahead of the water) and as a second no-depth-test pass looking back 40 s through the mod's swell; the user chose to remove it.
- **Open: the user will iterate more on the shore foam look.**
- In game (2026-12-03/04, R 59289 m, `JWaterOld`, wave 1/0.04/3): seabed visible in the shallows, turquoise to deep sea colour, caustics in sunlit shallows, soft shore with foam; the block at the waterline shows no halo and (after the vertical-depth fix) no white skirt; tree shadow falls on the water. Refraction offset and caustic jumps fixed as above.
- Rough cost proxy (2026-12-04, ~1600×900 window, 60 FPS limit, beach view): on the CPU profiler's render thread, `Present` wait (the CPU waiting for the GPU) was 8.77 ms with the whole plugin off and 9.93 ms with it on (everything on: mesh, lighting, scene copies, refraction, foam, caustics), so the whole water pass adds on the order of 1 ms at that resolution. That is a single noisy CPU-side reading (a frame limiter can distort the Present wait), not a GPU measurement, and it does not split out the refraction share. `Refraction` off visibly gives the opaque M3 sea.
- Not yet verified in game: caustics vanishing in shadow, looking from below the surface, and the `WaterSurface` GPU cost measured directly with everything on against the 1.2 ms High budget (not measured yet). Still open from M1–M3: the 30-minute soak, smooth motion at low FPS, pause freeze, floating grid, sunset reflection, crest foam darkening in shadow, the mod's underwater fog.
