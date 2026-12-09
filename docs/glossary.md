# Glossary

Terms used in the code and the docs.

| Term | Meaning |
|---|---|
| **Handled planet** | A water planet the plugin draws (`WaterTakeover`); the mod's sea is hidden there. Every other planet keeps the mod's billboards |
| **Takeover** | Deciding, every tick, which planets are handled |
| **Snapshot** | `WaterSnapshot`: immutable per-planet data built on the game thread for the render side |
| **Bridge** | `WaterModBridge`: reads the Water Mod through its API (mod message 50271) and reflection |
| **Surface pass** | The draw of the sea mesh into the LBuffer and depth, before the atmosphere |
| **Volume pass** | The full-screen underwater pass right after the atmosphere (M6): absorption, in-scattering, caustics, glow |
| **Scene copies** | Copies of the LBuffer (t20) and depth (t21) taken before the sea is drawn, for refraction, SSR and the volume pass |
| **Refraction set** | The `WATER_REFRACTION` pixel shader permutation: see-through water. The opaque set is the Low preset |
| **Local lights** | The game's point and spot lights (ships, stations, the character's headlamp), as opposed to the sun and sky light (M7) |
| **Local-light split** | The LBuffer copy taken before the game's sun and sky pass, holding only local light (M7, t31) |
| **Glow** | Light of local lights scattered by the water along the view ray (M7); the beams of spotlights show in it |
| **LBuffer** | The game's HDR light buffer, the render target the lighting writes and the sea is drawn into |
| **G-buffer** | The game's opaque surface data (albedo, normals, material, emissive), read at t0–t4 |
| **CDLOD** | Continuous distance-dependent level of detail: the quadtree mesh whose patches morph between levels, so there are no cracks or popping |
| **Cube-sphere** | Six cube faces projected onto the sphere; the quadtree's roots |
| **Patch** | One quadtree leaf, drawn as an instance of the shared 16×16-cell grid |
| **Swell** | The mod's large waves (its Perlin noise), the ones its physics floats ships on; displaces the mesh |
| **Detail waves, chop, ripples** | Visual-only small waves on top of the swell: 8 directional sine waves and 2 noise layers; normals only |
| **Sea state** | How rough the sea is, from the mod's wave height × weather; scales detail waves and foam |
| **WaveTimer** | The mod's wave phase, advanced by `WaveSpeed` every simulation tick |
| **Lattice split** | Splitting a noise input into an integer cell (computed in double on the CPU) and a small float offset, so the GPU keeps precision as the timer and planet size grow |
| **Parity** | Agreement between the drawn swell and the mod's physics surface, checked by the parity probe |
| **Reversed-Z** | The game's depth convention: 1 near, 0 far (infinite far plane); depth tests use Greater |
| **Camera-relative** | The game renders with the camera at the origin; world positions are computed in double on the CPU relative to it |
| **CSM** | Cascaded shadow maps: the sun's shadows, in cascades by distance |
| **IBL** | Image-based lighting: the sky light from the game's environment probes (close and far cubemaps) |
| **SSR** | Screen-space reflections, marched against the scene copies |
| **Fresnel** | How much light the surface reflects at a given angle (F0 = 0.02 for water) |
| **Snell's window** | Seen from under water, the circle overhead through which the sky shows; outside it the surface mirrors the water (total internal reflection) |
| **Meniscus** | The thin dark line where the waterline crosses the camera's near plane |
| **Caustics** | Moving light patterns on the seabed made by the waves focusing sunlight |
| **Shore foam, crest foam** | Foam where the water is shallow at the shore, and on steep wave crests |
| **Dynamic waves** | The waves objects make (M8): wakes, bow waves, splash rings, simulated on the GPU around the camera |
| **Cascade** | One of the three grids of the dynamic waves (0.25, 1 and 4 m texels), each on its own torus window |
| **Contact** | A piece of an object where it crosses the sea surface (`WaterContact`, M8): what pushes the dynamic waves |
| **Rich foam** | `FoamStyle` Rich (M8): bubbly, lingering whitecaps, also seen from below; Classic is the M3 crest foam |
| **Sub-surface glow** | Sunlight through backlit wave crests (`Glow` setting, M5); not the local-light glow |
| **Quality preset** | Low, Medium, High, Ultra: drives the costly settings; changing one of them by hand gives Custom |
| **Cost sweep** | `CostSweep`: timed steps through presets and features, logged, without changing settings |
| **Pulsar** | The plugin loader for Space Engineers 1; dev mode loads this repository as a local source |
| **PluginHub** | The public list of Pulsar plugins; builds each plugin from its GitHub repository |
| **Harmony** | The library used to patch game and mod methods (prefix, postfix) |
| **Publicizer** | Krafs.Publicizer: makes the game's internal members of `VRage.Render11` usable at compile time |
