# Dynamic waves: offline tools (M8)

numpy models of the dynamic-waves simulation in `ClientPlugin/Shaders/DynWavesCS.hlsl`, used to plan M8
([docs/milestones/m8-water-interaction.md](../../docs/milestones/m8-water-interaction.md)) and to try constants
without the game. They need Python 3 with numpy (`py -m pip install numpy`), nothing else. Run them from anywhere.

| Script | What it does |
|---|---|
| `kernel_fit.py` | Fits the 13 x 13 dispersion kernel (the `Kernel` table in the shader) and checks it: accuracy per wavelength and direction, never negative, stability at 60 Hz. Prints the table for the shader. Never edit single weights in the shader by hand: refit here. |
| `sim.py` | One cascade with the shader's step maths and the pushes of `Render/DynamicWaves.cs`; reads the kernel from the shader file. |
| `scenes.py` | `boat`, `ship`, `turn`, `splash`: top-down pictures (lit, and with foam) written next to the script. |
| `torus_check.py` | The window logic of the shader (torus storage, recycled texels, sponge) against a fixed grid: they must agree inside the window. |
| `png.py` | A small PNG writer and a lighting helper for the pictures. |

The models use a periodic FFT convolution and a fixed grid, so they say nothing about GPU cost. Constants that change
in `DynamicWaves.cs` (`HorizontalPush`, `VerticalPush`, the damping) must be changed in `sim.py` too to compare.
