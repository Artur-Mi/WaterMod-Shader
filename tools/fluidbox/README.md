# fluidbox: the interaction-volume prototype

Offline prototype for [interaction-volumes-prototype.md](../../docs/milestones/interaction-volumes-prototype.md):
APIC water on a staggered grid, in D3D11 compute shaders compiled as the game compiles them (`cs_5_0`, entry
`__compute_shader`, one kernel per define), run on this machine's GPU with no window. Not part of
`WaterModShader.sln`; it uses the game's SharpDX from `Bin64` (`Directory.Build.props.user`).

```
dotnet build tools/fluidbox/FluidBox.csproj -c Release
tools/fluidbox/bin/Release/net48/FluidBox.exe info            P1: GPU name, kernels compile, a timed test dispatch
tools/fluidbox/bin/Release/net48/FluidBox.exe still [opts]    P2: a box of still water (default 60 s)
tools/fluidbox/bin/Release/net48/FluidBox.exe hump [opts]     P2: a 1.5 m hump of water released (default 8 s)
tools/fluidbox/bin/Release/net48/FluidBox.exe sweep           P2: both scenes over the pressure solvers
tools/fluidbox/bin/Release/net48/FluidBox.exe disasm K_SOR PARITY=0   a kernel's assembly, to out/
```

Options: `--solver sor|jacobi` (default sor), `--iters N` (Jacobi iterations or SOR red+black sweeps, default 20),
`--omega W` (SOR, default 1.7), `--dx M` (cell size, default 0.5 m), `--seconds S`, `--p2g tile|atomic` (default
tile), `--sortevery N` (tile: sort the particles every N steps, default 8), `--densityfix K` (0..1, pushes over-full
cells apart; broken, leave off), `--shuffle 1` (shuffles the particles' order in memory: shows why they are sorted).

The box is 60 × 28 m with 4 m of water and 3 m of air (the boat-10 box of the plan). Pictures and assembly go to
`out/` (ignored by git); each scene writes a side view of the middle slab, particles coloured by speed, at 0, 0.5, 1,
2, 4 and 8 s.

**Close the game before measuring cost.** The GPU times come from D3D11 timestamps and include any time the GPU
spends on other programs: with Space Engineers running, a step measured about 300 ms instead of a few ms.

Files: `Gpu.cs` (device, compiling, buffers, timestamp timers), `Fluid.cs` (the step), `Program.cs` (scenes,
measurements, pictures), `Shaders/Fluid.hlsl` (the kernels).
