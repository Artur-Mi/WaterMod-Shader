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
tools/fluidbox/bin/Release/net48/FluidBox.exe hull [opts]     P3: a hull moving through a closed box of water
tools/fluidbox/bin/Release/net48/FluidBox.exe field           M8 step 3: the plugin's code for real hulls against plain arithmetic
tools/fluidbox/bin/Release/net48/FluidBox.exe follow [opts]   P4: the box follows the hull, open sides
tools/fluidbox/bin/Release/net48/FluidBox.exe disasm K_SOR PARITY=0   a kernel's assembly, to out/
tools/fluidbox/bin/Release/net48/FluidBox.exe ptest           P6: the packed pressure solve against the plain one
```

`python3 tools/fluid.py <command> [options]` builds it when needed and runs it, on Linux through the Wine and DXVK of
Steam's Proton: the boat-10 run gives the logged heights there within the noise (2026-12-27).

Options: `--solver sor|jacobi` (default sor), `--iters N` (Jacobi iterations or SOR red+black sweeps, default 20),
`--omega W` (SOR, default 1.7), `--dx M` (cell size, default 0.5 m), `--seconds S`, `--p2g tile|atomic` (default
tile), `--sortevery N` (tile: sort the particles every N steps, default 8), `--densityfix K` (0..1, pushes over-full
cells apart; broken, leave off), `--shuffle 1` (shuffles the particles' order in memory: shows why they are sorted).

Hull options: `--boat boat|raft`, `--bow 1|0` (sloped or flat bow), `--speed M/S` (default 10), `--depth M` (6),
`--air M` (4), `--boxx M` (100), `--boxz M` (36). It writes two rows of pictures (60 % of the run and the end): a chase
view, the bow, a height map and a side slice; and prints the bow, side and stern heights, the spray and the cost.

Follow options: `--boat boat|raft|jetski|skiff|launch` (skiff: small and blunt, launch: small and slim), `--speed M/S`, `--turn RAD/S` (turning starts after 3 s), `--floor
solid|open` (default open), `--depth M` (6; jetski 4), `--seconds S` (12; jetski 6), `--dx M` (0.5; jetski 0.25), `--substeps N`
(1; jetski 4), `--bow 1|0`, `--ahead M --behind M --side M` (the box around the hull), `--sponge CELLS`,
`--spongerate 1/S` (4), `--hz N` (steps per second; see the defaults below), `--tag NAME` (added to the picture's
name), `--trace 1` (the particle counters once a second). Four rows of pictures over the run; prints the heights at the end and their
mean over the last 4 s (one instant is noisy: a change of rounding alone moves a crest by tenths of a metre), the
white-dot breakdown, the living particles, the packing and the calm level away from the hull (about −50 mm at rest:
the surface measure takes the highest of a few jittered particles).

P6 cost cuts (any scene; the defaults give the water of P4): `--band CELLS` (narrow band: particles only down to
that many cells under the calm level, the grid alone below; 0 = full depth), `--pbytes 80|48` (48: the APIC matrix in
half floats), `--opensort N` (open sides: sort every N steps, default 1) with `--apron CELLS` (the tile windows'
margin for particles drifting between sorts; 1 when N > 1), `--cull N` (the sort keeps at most N particles per cell),
`--iters N` (SOR sweeps), `--air M` (air over the calm level, 4). Always on, same water up to rounding: the box move
applied in the sort or grid to particles (`--fusemove 0`: a pass of its own, as P4), the hull's faces computed only
when it moves in the box, and the pressure solved from packed per-cell coefficients on half the threads (`--packedp 0`:
as P4; Jacobi needs it). `follow` defaults to the cuts the user chose after P6: a 3 m band (jetski 2 m), 48-byte
particles, sorting every 4 steps (jetski 2) with a 1-cell apron, 10 sweeps, 30 Hz (jetski 60 Hz), and for the boat a
box 10 m ahead, 25 m behind and 12 m to the sides; `--p4 1` gives P4's defaults, and any option given overrides.

P5 white water (`hull` and `follow`; on by default, `--white 0` gives the P6 pictures with the water particles over
the surface as white squares; the water itself is the same either way): secondary particles after Ihmsen et al.
2012, made where the water traps air, at crests and from detached water, classified each step as spray, foam or
bubbles. `--whitepool N` (ring pool, a power of two, 262144), `--kta --kwc --kdet` (new secondary particles per water
particle and second: 10, 20, 10), `--tamin --tamax` (trapped-air clamp, 10..30), `--wcmin --wcmax` (crest, 0.2..1),
`--kmin --kmax` (kinetic energy J/kg, 5..30), `--lifemin --lifemax` (0.5..5 s), `--spread` (random part of a new
particle's velocity, 0.1 of its speed), `--sprayvt` (spray's terminal speed, 8 m/s), `--rise` (bubbles, 0.3 m/s),
`--bubbledrag` (10/s), `--ageing` (spray and bubbles age at this part of the foam's rate, 0.25), `--phispray
--phibubble` (water fraction that splits spray / foam / bubbles, 0.2 / 0.8). Drawing: `--foamarea` (m² of surface
one foam particle covers, 0.012), `--foamfade` (s, 1), `--sprayradius` (m, 0.025), `--sprayalpha` (0.6). Pictures
get a fifth panel (white water from above), and the side slice shows the secondary particles; the run prints the
white water by kind, the foam cover by region, and the potentials' percentiles on the last step (to set the clamps).

The still and hump box is 60 × 28 m with 4 m of water and 3 m of air (the boat-10 box of the plan). Pictures and assembly go to
`out/` (ignored by git); each scene writes a side view of the middle slab, particles coloured by speed, at 0, 0.5, 1,
2, 4 and 8 s.

**Close the game before measuring cost.** The GPU times come from D3D11 timestamps and include any time the GPU
spends on other programs: with Space Engineers running, a step measured about 300 ms instead of a few ms.

Files: `Gpu.cs` (device, compiling, buffers, timestamp timers), `Fluid.cs` (the step), `Hull.cs` (hull shapes),
`Program.cs` (P1-P2 scenes and measurements), `HullScene.cs` (P3), `FollowScene.cs` (P4), `Render.cs` (software renderer: views, height map,
slices), `Image.cs` (PNG output), `Shaders/Look.hlsl` (the GPU renderer). The simulation's kernels are the plugin's
own, `ClientPlugin/Shaders/HullFluidCS.hlsl` (M8): a change there changes both.

P6 fixes (`follow`; on by default, `0` switches them off): `--surf` (the surface's pressure follows how full its cells
are), `--roof` (no air bubbles under the hull). `--swell SCALE` puts the hull on a swell (with `--speed 0`: scene rest),
`--levels 1` prints the level and the fastest water every 2 s, `--boat frigate` is the 80 m hull with its box at the bow.

M8 (`follow`): `--field 4` gives the boat as the volume of distances the game uses (4 cells per block); `--offset 0.12`
moves it off the cells' borders, where a real ship always is.

Without the simulation (`follow --light 1`): the ship's waves and foam as weaker graphics cards get them (`LightWater.cs`, [contact.md](../../docs/milestones/contact.md#ships-without-the-simulation)),
with `--look` and `--draw game`; `--lightfoam` (how much foam, 1), `--lightpool` (the drops it can hold, as a power of two, 17). `--series 1` writes the drops, heights and foam of the last 6 s into `out/<name>.series`,
to see how lively the water is (works with the simulation, too). `--dump 1` writes the drawn heights (their mean over the last 4 s) and the foam map as floats into
`out/<name>.dump`, to compare the two.

P7 look (`follow`): `--look VIEWS` draws with the GPU renderer in place of the panels: views (commas) `chase`, `bow`,
`side`, `top`, `wake`, and for the frigate `fbow`, `fside`, `fchase`; at `--shots TIMES` (s, commas; default the end), into
`out/<name>-look.png`. `--film VIEW` writes every frame after `--from S` (3) as JPEG into `out/film-<name>/`; make a
film of it with `ffmpeg -framerate 30 -i %04d.jpg film.mp4`. `--width --height` (960 × 540), `--sea` (the waves' scale), `--trail` (s
until foam behind the box has faded, 7), `--foamgain`, `--spraygain`, `--mist`, `--smooth` (passes over the surface, 2),
`--r0`, `--calmlow --calmhigh` (m: smaller differences from the calm sea are not shown), `--edge` (m, the box's fade), `--sunx --suny --sunz`.

`mirror`: what the sea mirrors of a boat and of trees (the plugin's `SeaMirrorCS.hlsl` and `SeaMirror.hlsli`) beside the exact image, in seven
views, with how much of it is there, its grain, and its GPU time with something to mirror and with only an island on the horizon. `--level low|medium|high` (medium) as the
plugin has them, or `--looks`, `--taps`, `--block` (2 or 4 pixels to a texel) and `--reach` (m); `--view N`, `--tag NAME`; into
`out/mirror-NAME.png`.

`surface`: the plugin's own sea (`WaterVS`, `SeaPlacePS`, `WaterPS` with the game's headers) over a made-up shore, hill, island and boat, with shadow maps, FFT
waves, sky and a ship's water, at 1440 × 900 in seven views. For making the sea's shaders cheaper: it times versions of them in turns and
says how far their pictures are apart. `--of "label|folder|MACRO+MACRO,label|..."`: the versions, the first is what the others are compared with; no folder: `ClientPlugin/Shaders`; a
folder of an older copy without `SeaPlacePS.hlsl` is drawn in one step. `--view N`, `--shadows 0..3` (2, as the preset High), `--frames N`, `--pictures 0`,
`--tag NAME`; into `out/surface-NAME-VIEW.png`. The mirror and lamps are not in it. A new version compiles for some 20 s. **Time it with the game closed**, and measure each change: the
compiler is touchy, and code that never runs can cost 10 %. Plain sea: `NO_DEBUG+NO_SHIP+NO_LAMPS`.
`--ship FILE` puts a boat of 20 x 7.5 m under way there, in six views, with the water that `follow --dump 1` wrote down (`out/p4-boat-10-....dump`): for the look and the cost of a ship's foam. The boat of the
ordinary views has only two smooth streaks of it, which cost half as much. `--fleet N` puts N more hulls around her; in `--of`, behind the macros, `|light=1` draws her water as that of a ship without the simulation (`Fleet.hlsli`) and `|others=N` gives N of the others the same.
`--waterline 1` has the eye at and just under the surface instead, with the pass that draws the water around it; `--waterline 2` looks out of the window of a dry room, `--waterline 3` at beaches with a swimmer's eyes, `--waterline 4` into a room that floods,
`--waterline 6` at an open boat with windows across the waterline, from over it, in it and beside it.
`--splash 1` draws the splashes of small things as the plugin does (M8 step 7d): a rock, a person, wreckage, a slow stone, at a slant, 24 at once, at several ages, and as the one who fell sees it (views 14 and 15); with `--waterline 1` from under water (9 to 11: through their eyes). No ship is there then.
`--shade 1` looks at the shadow of a hovering ship on 2, 6 and 15 m of water and on deep water, from farther off, and at a boat's; with `--scatter 4` the water shines as bright as in the game, or the shade hardly shows.
`--waterline 5` lets water burst into the hold of a big ship, as the plugin does it, and draws nine moments of it (about a minute): `--fine 1` with Ultra's cells, `--roof 1` with a deck over the hold and a window beside the hole, `--until 36` runs on to there and says every 4 s what each stage cost, `--calm 0..1` flattened into the level,
the version `now,dry|||burst=0` without drawing the burst, for its cost. `--glass 0.933` (with `--waterline 1`, `2`, `4`, `6`, or `5` with `--roof 1`) puts a pane in the window, or into the water, drawn after the sea as the game draws its glass; `--glass 1` a black one, `--glass 2` a black wall in its place, to compare. `--indoor 0.08` makes the ship's walls and the game's near sky map that much darker than outside, as in a closed room without lamps; `--exposure 5` shows the picture 5 times brighter, as an eye used to the dark sees it. `--place 0..5`
puts the views on another face of the planet's cube, and the macro `side=1` or `side=-1` tells the shaders the eye is over or under the water instead of letting them find out.

M8 step 2, the game's way of drawing: `--draw game` draws from a height patch, a 0.25 m foam map and spray quads
(`GameLook.cs`), `--draw both` the same moments both ways, the reference first. `--spraydiv` draws the spray at a part of the
picture's size: pictures are drawn at twice their size, so 2 gives the cost of half-size spray at 1080p and 4 its look.
`--mesh` (m, 0.5), `--ball --thin --full` (how heights come from particles), `--patchbias` (m, 0.37; `--patchlevels 1` prints
what it should be on calm water), `--quadgain`, `--steady` (s, 0.2: heights averaged in the ship's frame), `--mistfrom --mistfull` (m/s), `--steepfoam`,
`--dropgain`. `--prow M` gives any hull a pointed bow M metres long; views from ahead: `head`, `stem`, `fhead`, `fstem`.

Compiled kernels are kept in `obj/cso`, by their source.
