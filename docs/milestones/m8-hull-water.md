# M8: Hull water

Status (2026-12-30): all eight steps are built and were played in the game by the scenes of `tests/run.py game`. The user judged the films of the sinking ships (7c) and of the splashes (7d and 7e, by day) and found them good; the rest is not
confirmed by the user. Splashes at night in the light of lamps showed three faults; the films taken after the fix no longer show them (not yet seen by the user). Dearer than its budget: section 2 and the log.

**Deliverable:** A ship moving through the sea pushes real water: a bow wave, side wash, stern water, foam and spray from
a small 3D fluid simulation that follows the hull, drawn as part of the plugin's own sea. Watertight rooms are dry: no
sea surface and no underwater view inside them.

**Done when:** The user says a moving boat looks right in game, the cost is within the budget of section 2, a watertight
room under the waterline shows no water, and with `HullWater` and `DryRooms` off the sea looks exactly as in M7.

## Where it stands

**Step 1, the cost:** in the game a step costs 4.5–4.9 ms on the GTX 1050 Ti, about 2.4 ms per frame at 60 frames per second,
against the 2.0 ms proposed: the middle row of the gate. The budget itself is still the user's to settle.

**Step 2, the look:** a height patch, a foam map and spray quads, beside the ray-marched pictures
([picture](img/m8-look-both-ways.jpg)). Accepted by the user after the bow was calmed.

**Steps 3 and 4:** real ships' hulls, and dry rooms.

**Step 5 is in the sea** (seen in the pictures of the scene `bowwave`; the user's word on the look is open): with `HullWater` on (on from High since 2026-12-28), the nearest moving ship's simulated water lifts and tilts the sea
around it. The gate's trims are **not** in: the band is still 3 m deep and the box 55 × 31.5 m, as in the look the user
accepted; whether they are needed is decided on the cost the scene `bowwave` reports. The foam trail (step 6) and the spray (step 7) are played in the game too, by the same scene; the look is not yet confirmed by the user.

**Step 7b, flooding:** rooms with a hole fill as a level, through the hole's real size, and drain when tight again (`Flood`,
`FloodSurfaces`). Played in the game on 2026-12-28. The simulated burst (D18, D22) is built: water shoots in through the hole, spreads, foams and
climbs what stands in its way (`Burst`, `BurstSurface`). Played in the game on 2026-12-28 (scene `flooding`, a ship of 50 m). Its faults there, dark foam and lost fps, were fixed and played the same day. Glass and water fit together since (D23): played on 2026-12-28 with faults left (canopies, the tint from under water in a dark room); those are fixed (D24) and played the same day. The sea in a full, dark room, seen in that run, was fixed and played the same day.

**Step 7d, splashes of small things** (rocks, wreckage, characters; D27): built, checked offline and played in the game (scene `splash`) on 2026-12-29 and again on 2026-12-30. At night by lamps (scene `splashnight`) played on 2026-12-30: faults in the light, fixed and played again the same day: gone.

**Step 7e, a ship that falls into the sea** (D28), with her wave running on beyond the simulation's box (D29): built and checked offline on 2026-12-29, played in the game three times on 2026-12-30 (scene `shipfall`). Two faults in how it looks, found the first time, are gone; the user found nothing else strange in the films.

The [prototype](interaction-volumes-prototype.md) showed the look offline and the user gave the go on
2026-12-27, asking for the cost first. So step 1 measures the simulation inside the game with nothing drawn, and
nothing after it starts before its numbers are judged against section 2.

## Work plan

Planned 2026-12-27. Two gates come first: **cost** (step 1) and **look with the game's way of drawing** (step 2). Both can
stop the milestone or change what follows, so steps 1 and 2 are written out in full and steps 3 to 8 are fixed only in
what they build, where, and how they are checked. Write those out in this file once both gates have passed. Dry rooms (steps 3 and 4) do not depend on the simulation: they
are built even if a gate stops the rest.

### 1. What the player sees when M8 is done

- A boat under way: a bow wave that climbs the hull, wash along the sides, a trough and white water behind the stern,
  spray thrown at the bow, and a foam trail that stays on the sea after the ship has passed.
- A ship at rest, or riding the swell, makes nothing.
- **Watertight rooms are dry** (the user, 2026-12-27): standing in a closed room below the waterline, of a ship or of a
  base, there is no sea surface through the room and no underwater haze in it. Through a window the water starts at
  the glass. Open the door to the sea, or break the hull, and the room is wet again.
- One hull at a time has it: the one that matters most near the camera (D7).
- With `HullWater` off, and on Low and Medium, the sea looks exactly as in M7.

### 2. The cost

**What was measured** (offline, GTX 1050 Ti, 2026-12-27, the prototype's 20 m boat at 10 m/s, one run at a time, game
closed; the desktop itself was using about 30 % of the GPU, which is in these numbers). The simulation steps 30 times a
second, so at 60 frames per second a frame pays half a step.

| Variant | ms per step | ms per frame at 60 fps | Bow / side wash (m) | Spray | Verdict |
|---|---|---|---|---|---|
| The user's choice: 55 × 31.5 m box, 0.5 m cells, 3 m band | 4.07–4.19 | **2.1** | +2.46 / +1.58 | 532 | the reference |
| 6 pressure sweeps instead of 10 | 3.79 | 1.9 | +2.04 / +1.21 | 413 | small gain, lower bow |
| No spray, foam, bubbles | 3.55 | 1.8 | as the reference | | their share is 0.5 ms per step |
| 2 m band | 3.68 | 1.8 | +2.29 / +1.55 | 647 | keeps the look; the stern is cut a little |
| 48 × 25.5 m box | 3.03 | 1.5 | +1.88 / +1.21 | 554 | spoils turns until the open sides are better |
| 48 × 25.5 m box and 2 m band | 2.60 | **1.3** | +1.95 / +1.30 | 538 | the same |
| 0.625 m cells | 2.04 | 1.0 | +1.41 / +0.85 | 68 | loses the bow and the spray |
| 0.75 m cells | 1.13 | 0.6 | +1.93 / +1.14 | 62 | blobby, no spray |

What this says:

- **Cells of 0.5 m stay.** Coarser cells are the cheapest cut and the one that throws the look away.
- **The box is the next lever, then the band.** Together they reach 1.3 ms per frame, but the small box needs better open
  sides first: turning piles the bow wave into its edge (prototype, P6).
- The same scene cost 2.45–2.65 ms per step on 2026-12-14 on the older setup and costs about 4 now. Why is not known (the
  desktop's share, or the translation layer). The game's own number is therefore the only one that counts: step 1.
- The cost is per second, not per frame: 30 steps a second whatever the frame rate (20 to 30 since 2026-12-28, D3). At 40 frames per second a frame pays
  1.5 times as much. It does not grow with the screen's resolution.
- GPU memory, from the buffer sizes of section 4: about 75 MB. The game itself used 2.2 GB of the card's 4 GB.
- The kernels take about 13.5 s to compile the first time (31 kernels of the prototype, empty cache); later starts read
  the game's shader cache.

**The budget** (proposed; the prototype's earlier proposal was 1.5 ms per frame for the simulation alone, which the
reference does not meet). GTX 1050 Ti, 60 frames per second, one hull:

| Part | Average per frame | Worst frame |
|---|---|---|
| Simulation | 2.0 ms | 2.5 ms |
| Drawing it: patch, foam map, spray | 0.6 ms (offline at 1080p: boat 0.51, raft 0.80) | 0.8 ms |
| **Hull water in all** | **2.6 ms** | **3.3 ms** |
| No moving hull near the camera | 0.02 ms | |

An RTX 3060 is about 3 times faster ([performance.md](../performance.md)): about 0.9 ms. For scale: the sea itself cost
7.4–7.8 ms at High in the first in-game run on this machine, far over its own budget. Cutting that is separate work.

**The gate after step 1**, on the time of a whole step in the game (both halves) and the slower half:

| Measured in game | What happens |
|---|---|
| Step ≤ 4.0 ms and slower half ≤ 2.5 ms | Go on to step 2 |
| Step 4.0–5.5 ms | Go on with the 2 m band; the smaller box and better open sides become a step of their own before step 5 |
| Step > 5.5 ms, or the frame grows by more than 1.5 × the timer's own number | Stop. The user chooses: Ultra only, a coarser look, or drop it |

Halves out of balance are not a stop: move `SweepsInFirstHalf`.

### 3. Facts this plan relies on

Game 1.211.019, decompiled `VRage.Render11` and `Sandbox.Game`, read 2026-12-27.

1. **Compute shaders.** `MyComputeShaders.Create(file, macros)` compiles `cs_5_0` with the entry `__compute_shader`, caches
   the bytecode on disk, and is locked, with a per-thread macro list (`MyShaderCompiler.m_macroList` is `[ThreadStatic]`),
   so it can run on a thread of its own. A failed compile throws `MyRenderException`. The prototype's kernels already use
   that entry name.
2. **Buffers.** `MyManagers.Buffers.CreateSrvUav(name, elements, stride)` makes a structured buffer with both views.
   `MyRenderContext.ClearUav`, `Dispatch`, `DispatchIndirect` and `DrawIndexedInstancedIndirect` exist; there is no
   non-indexed indirect draw. `MyBufferManager.OnDeviceEnd` disposes every buffer on a device reset and does not make them
   again: check `Buffer == null || Buffer.IsDisposed` and start over.
3. **Compute on the transparent stage's deferred context works in the game**: the dropped first attempt did it there
   (`dev:ClientPlugin/Render/DynamicWaves.cs`), also with constants set straight on the device context.
4. **Free slots.** The game's shader headers use no b11 to b13. t5 to t7 are free in the surface pass (the first attempt
   used them there).
5. **`GetObjectCB(size)` gives one buffer per size** (M7 16.2 (7)). The simulation's constants are 224 bytes, the hull's
   576 (256 since step 3): neither may equal the size of b8, b9 or b10.
6. **Block shapes.** `MyBlockVerticesCache.GetBlockVertices(topology, orientation)` gives the corners of every armour
   shape as the collision code uses them, in block units (−1 to 1). The class is internal to `Sandbox.Game`. Publicizing
   that assembly makes `MySession.OnLoading` ambiguous in `WaterModBridge.cs`, so take the method once by reflection. The
   topology is `block.BlockDefinition.CubeDefinition?.CubeTopology`, null for anything that is not armour.
7. **Grids.** `dev:ClientPlugin/Bridge/WaterContacts.cs` finds the grids near the sea
   (`MyGamePruningStructure.GetAllTopMostEntitiesInSphere`), rebuilds a grid's cells only when `BlocksCount` changed, at
   most one grid per tick. It ran in the game; reuse it.
8. **The sea's mesh** has points 0.5 m apart near the camera (`OceanQuadtree`: 8 m patches of 16 quads), the
   simulation's cell size: a height patch can move the vertices directly.

9. **Watertight rooms.** `MyCubeGrid.IsRoomAtPositionAirtight(cell)` is not enough (*corrected in step 4*): the game works
   rooms out only for grids with an air vent, and `GasSystem` exists only on the server, so a client of somebody else's
   server gets false everywhere. The rule itself is public: `MyGridGasSystem.IsAirtightBlock(block, cell, side)`. The game
   floods its grids on another thread with it (`GetCubeBlock` reads a concurrent dictionary); so does the plugin. The
   Water Mod uses the game's rooms for its physics and sound: in a sealed room without an air vent it still lets the
   player swim, in a room that looks dry.
10. **Where the water is drawn.** `WaterSurfacePS` draws the surface; `UnderwaterVolumePS` takes one path from the near plane
   to the scene and decides per pixel from `DepthBelowSurfaceNearCamera` whether the camera is wet. The surface shader
   also measures the thickness of the water behind each pixel.

Compile-checked on 2026-12-27 in a throwaway copy outside the repository: the runner of step 1 (facts 1, 2 and 5)
against the publicized assemblies. The new `K_FILL` kernel was run in a copy of the prototype: the same 318 806 living
particles as the start from the CPU, heights within 0.02–0.16 m (one run each; 0.1 m is the known noise).

### 4. Design decisions

- **D1. Cost before anything else, in the game.** Step 1 runs the full simulation with a made-up hull and draws nothing.
- **D2. One source for the kernels.** `Fluid.hlsl` moves to `ClientPlugin/Shaders/HullFluidCS.hlsl`, and the prototype
  compiles that file. A copy would drift, and the prototype's tests (still water, the scenes) keep guarding what the game
  runs.
- **D3. A step is cut into two halves, one per frame.** The first ends after 6 of the 8 pressure sweeps (first built: 4 of 10): by the offline
  stage times both halves are then about 1.6 to 1.9 ms. At 60 frames per second and more a frame runs one half at most; below that
  some frames run both, and never more: steps are left out then, some below 60 frames per second already (9 % at 41.7, a quarter
  at 30.9). So a step stands for the time that really went by since the last one, averaged (`HullBox.StepTime`, 1/36 to
  1/16 s): the ship goes its whole way whatever the frame rate, and steps of a fixed 1/30 s made a thin band of foam out of the
  bow wave (2026-12-27). *Changed 2026-12-28:* how many steps are due goes by the ship's speed, 20 to 30 a second, so that it moves 0.8 of a
  cell in one (0.5 m cells: 20 up to 8 m/s, 25 at 10, 30 from 12 on), with turning counted at the hull's ends. Further than that, water flies loose.
  With the finer cells of Ultra it is 20 to 38 steps, for the same reason.
- **D4. No readback.** Nothing goes from the GPU to the CPU except the timer's queries.
- **D5. It is drawn as part of the sea, not as an object of its own.** Per step a small kernel turns the particles into a
  height and slope patch over the box; `WaterVS` adds the height to the swell and `WaterPS` the slope to the normal, both
  fading out over the last metres of the box. So the reflections, refraction, foam lighting and ship lights of M3–M7
  apply. The prototype's ray-marched surface costs 32 ms and cannot come along. What is lost is water that overturns:
  spray stands in for it. Whether that is good enough is gate 2, judged offline before any of it is built in the game.
- **D6. Foam is a map in world axes** (512 × 512 texels of 0.25 m), fed by the foam particles, so the trail stays where the
  ship was. Spray is drawn as small lit quads from a compact list of living spray (about 4 000 at 10 m/s, of 262 144 slots).
  They are drawn at half the picture's size: full size costs 3.6 times as much (step 2).
- **D7. One volume.** The hull with the highest speed × width / distance from the camera within 200 m, kept for at least 3 s.
  A second volume doubles the cost.
- **D8. The box follows the hull's size, under a cap of 140 000 cells.** Cells are 0.5 m when the box fits; else the box
  covers the bow only, then 0.75 or 1 m cells (the frigate: 1.3 ms per step at 1 m). Hulls under about 6 m get none:
  the jetski needs 0.25 m cells and about 28 ms per frame.
  *Added 2026-12-28:* `HullDetail` Fine (Ultra) takes 0.375 m cells under a cap of 330 000; a ship too large for that gets the
  layout above. The number of drops and foam particles is kept per volume of water, not per cell, or the finer water turns white.
- **D21. The box runs on when a ship brakes** (asked for by the user, 2026-12-28: "so we don't see a wall stopping the foam"). The foam ahead of a
  ship that stops hard keeps its speed and met the box's front as a straight wall. So the box leaves the ship behind and slows down by
  4 m/s² only, as far as its layout allows, then lies still in the sea until the ship catches up (`HullBox.RunOn`). A ship that slows
  down more gently than that keeps its box. Foam and drops also thin out over the last 5 m before the front and 4 m before the sides, not astern, where the trail leaves the box.
- **D22. A room's burst is one box around that room, drawn as a surface in three dimensions** (the user, 2026-12-28: "make it work like in simulation").
  Changes D18 and D19 where they differ.
  - *Which room, and when* (`BurstRoom`, `BurstTime`). The largest room of a holed grid, while it is less than an eighth full, the camera within 60 m
    and the ship slower than 6 m/s: also from outside, not only with the camera inside the ship. It goes before the bow wave. Blocks under 1 m
    (small ships) and rooms too large for the cells at 1 m only get the level.
  - *The level leads.* `Flood` says how much water is in the room, with or without the simulation, for all rooms alike. The simulation only shows it, and the two agree
    within a sixth or so. When the room is 97 % full or the push is gone, the simulated surface flattens into the level in 2 s and the box is free.
  - *Walls.* The box has 2 m of wall around the room and 6.5 m of sea at the sides with a hole. The strip where the sea is calmed and filled up ends before the walls
    (`HullBox.Strip`), or water would come through a sound one.
  - *A ship that floats* gets a deeper box, and it goes down with her once the room's ceiling is under water (2026-12-29); a station's box stays as it is. The sea in a box that has gone down is not the real one: over
    its first 0.75 m its heights and its foam fade out of the drawn sea (`HullBox.RealSea`, `RoomPlane.z`). Where the room is gone, the box stays with the sea and what is left of the hull goes down through its floor.
  - *Foam before the hole* thins out over the last metres to the box's sides, and in patches, not along a line (`K_FOAM`): dense foam covers all however few flecks make it, so the white itself has to thin, not their number.
  - *The surface* is not a height patch as D19 said: water that shoots out of a hole and falls has air under it. After each step the particles
    become distances to their weighted middle on cells of 0.25 m (Zhu and Bridson 2005), smoothed twice, and `BurstPS` marches through them in the sea's first step.
    So the sea's light, foam, refraction and lamps are on it like on the sea.
  - *Foam.* `K_WHITEEMIT` also makes some in fast water in a room, in patches: the jet is white-webbed from the first second. The foam map lies level,
    so on steep water its pattern takes the height for one axis, or it ran down in streaks. The rule "water under the keel" is off in a room.
- **D23. Glass is where the game says it is** (the user, 2026-12-28: "Glass is wrong when looking underwater to it too"). The game draws glass after the sea and knows of no water.
  - `GlassMap` draws the game's own panes once more, depth only: real shapes, no guess which walls of a room are windows. The first idea, marking a room's cells that lie behind a window, is dropped: it knew rooms only.
  - *A room's water before a pane* hides it by depth. `WaterPS` takes the map of dark panes (their material covers 0.85 or more by itself; only faces turned to the eye, as the game draws them, so a window's clear side stays clear) and lets 0.067 of the light from behind them through.
  - *A pane seen from under water.* The game sums up all glass, as colour times weight, before it lays that over the picture. Right before that (a prefix on `ResolveOIT`), `DrawBeforeGlass` runs the underwater pass
    again (`WATER_GLASS`), only on pixels with glass and only as far as the glass, and blends the result into that sum: sum × what the water lets through + the water's light × the weights. So a pane that covers nothing changes nothing.
  - *Two renderers.* Windows and transparent LCDs are instanced models; cockpit canopies still go through the game's older renderer (`MyTransparentModelRenderer`), which `GlassMap` asks too. Models that are
    fading are left out: the Water Mod keeps two invisible planes of 500 m, 250 m and 1 km from the camera, and they counted as glass for everything transparent before them.
  - *A pane seen through the sea's surface* (the user, 2026-12-28: "the tint of the window is missing too") is hidden by the sea the same way. Between the sea's two steps `GlassMap.Tint` (`PaneTintPS`) puts
    each dark pane behind the surface into the scene copies that the sea looks through: what is behind it times 0.067, and the pane's own depth, so that the water on the way ends at it and the waterline on a window is that of the
    wall beside it. From above and from below; a pane before the sea is the game's own business. The first try, asking the map in `WaterPS`, cost the open sea 0.3 ms even with no glass anywhere: the sea's shader is as it was.
  - Not when the eye is in a dry room: no water before its windows. It fails alone.
- **D24. A room's water is as bright as the room** (the user, 2026-12-28: "the window loose all insufilm", the tint film; "you cant simply remove it underwater"). Water glows by the light that reaches it. A flooded
  room's took the open sea's, sun and whole sky, so in a closed, dark room it shone and covered the walls and the tint of the windows.
  - The part of a view that lies in a room's water glows by the room's light, the rest by the sea's (`RoomSpan`, `UnderwaterVolumePS`); so does the water that the surface mirrors from below, and the water under it seen
    from above.
  - The room's light: the sun times the share of the room it reaches, and the game's near sky map, which is taken where the camera is and so is dark in a closed room.
  - That share: 128 points that lie still in the room, one look each in the finest of the sun's shadow maps that has the whole room, in the vertex shader of the full-screen triangle (`RoomLightVS`), eight at a time:
    one after the other each pass waited for them, 0.15 ms or more. One room a frame, the one the eye is
    in or the nearest. A room that is open to the sky stays bright.
- **D25. In a hole the sea and the room's water are one surface** (the user, 2026-12-29: "A gap is noticeable between the sea and the flooding room"; "Isn't better make the box go a little out of the hole?", "So we can see the
  water rushing in from outside"). The sea ended in the hole at its own height, the room's water has one level, and between the two one looked into the dark.
  - *While the simulation runs* its box already held 6.5 m of sea before the hole, but that was never drawn. Now it is step 5's height patch, as around a ship: the sea sinks before the hole and runs in, and meets the jet
    in there. The top of the water is looked for from above, as there are floors under a hole; under a roof, over a floor or more than 2.5 m down there is no patch.
  - *With a level only* the room's water is as high in the hole as what is behind it, the sea with its waves or the next room, and runs from there into the room's level, over 1.2 to 4 m, with foam where it is steep
    (`RoomMouth.hlsli`). `Flood.Find` keeps the holes in walls as rectangles of 6 m at most (`FloodMouth`); up to 8 a room and 32 in all are drawn, each a patch of 20 × 12 squares. A hole that is under water on both sides
    has nothing to join.
  - *The sea's height is asked at each room's own holes* and no longer at the grid's middle: on a long station a wave is up at one end and down at the other.
- **D26. Where the sea closes over a ship, the water around all of her is simulated** (the user, 2026-12-29: "then the simulation in the surface is just the tiny box of the hole?"; to "Should I simulate the water around the whole ship while
  she goes under?": "Yes, build it"). Once her holds were full nothing was simulated any more: the deck went down through a flat sea without a ripple.
  - *When* (`Plunge`, on the game thread): when at least 12 % of her upper side is about to be under and goes down faster than 0.5 m/s, until all of her is 2.5 m down for 4 s (deeper for a larger one: 17.5 m at 200 m of length). By her own motion, whatever the reason: a hole, a dive. Not for a
    low raft that bobs, nor for a ship that sails under at more than 5 m/s, which keeps her bow wave.
  - *The box* (`HullBox.LayOutSinking`) lies still over the place, with 9 m of sea around the hull, 8 m under the sea and 3 m over it, and lets her go down through its floor. It drifts along with her middle as long as some of her is up. Cells of
    0.5 m for ships of up to about 35 x 12 m, 0.75 m up to 140 x 15 m, 1 m up to 250 x 30 m; larger ones go down as before.
  - *What is drawn* is step 5's height patch. Three rules are other than around a ship that sails: the top of the water is looked for from above; a deck that is under the sea and still dry is a pit, 3.5 m deep at most, and as deep as that deck will be when it is shown, 0.35 s later; and the
    simulated sea stays under 0.8 m of height (the user: "the sea is going too much up… only spray goes up, and foam too").
  - *Foam* comes where the sea washes along steel that sinks away under it, and in torn patches as long as her air boils up from less than 9 m below, up to 24 m under a larger ship (`Plunge.Boils`: by the root of her length). It opens and fades like that over a wreck.
    Around a box longer than 128 m the foam map has larger texels, 0.5 or 1 m, so that it covers all of it (`HullBox.PlaceFoam`).
  - *One simulation*: a burst in one of her rooms gives way within 1.3 s and no new one starts, in no other ship either, unless the eye is in a room there. A hold that is gone all at once, of this ship or of the other half of one that broke, hands its water over: the box around her covers that one too
    and starts with its particles, drops and foam and with its heights, so nothing starts from a flat sea (`HullBox.TakeOver`, the kernels `K_CARRY`, `K_CARRYPATCH` and `K_FILL` with `AROUND`). The foam map outlives the box.
  - *No walls of water:* over a wreck and where a ship goes under, the drawn sea rises 1.5 m in a metre at the most (`K_PSMOOTH` with `STEEP`): its triangles are 0.5 to 1 m large and showed as teeth along a steeper edge.
  - *She nearly stops*, while another hold fills, and sinks on: the water that was fading comes back (`Plunge`).
- **D9. The hull is a volume, not a list of boxes.** The game thread takes the list of the grid's blocks; another thread
  works out, at a quarter of a large block (0.625 m; small blocks whole), how full each cell is with the shapes of fact
  6; cells closed off from the sides count as solid, layer by layer, so an open boat stays dry. The GPU looks it up in
  the grid's own frame. Any hull costs the same, and it is uploaded only when the grid changes. The prototype's limit of
  16 boxes goes. *Changed in step 3:* each cell holds its distance to the hull's surface instead of a solid bit, in a 3D
  texture. The kernels need distances and the way out of the hull, and with bits a sloped bow would be a staircase.
- **D10. The swell stays out of the simulation**, as in the prototype (P-B): a map of the drawn swell's height and rise over
  the box shifts the hull's sample points and its speed, using `WaveNoise.hlsli`, so it is the same swell.
- **D11. It fails alone.** `HullWater` catches its own errors, logs once and switches only itself off.
- **D12. No sea in view, no simulation.** When it resumes, the box's move since then is dropped, not applied.
- **D13. Release becomes M9** ([m9-release.md](m9-release.md)).
- **D14. Dry rooms are a second volume in the grid's frame** (`DryVolume`), for the 4 nearest grids that have watertight
  rooms and reach below the sea, within 150 m, bases included. The plugin works the rooms out itself, by the game's rules
  for walls, windows, shut doors and half-built blocks (fact 9), on another thread, one grid at a time. A door changes
  nothing that could be counted, so each grid is read again every 0.5 s; only a changed volume goes to the GPU. Cells are
  half a block: the border between dry and wet lies in the middle of a closed wall, and at the glass of a window.
- **D14b. An open boat is dry too** (the user, 2026-12-27: "can't you make the water respect the hull?"). The sea is poured over the
  grid as it lies, tilt included: water comes to a cell at the height of the lowest edge on its way there. The cell is dry when
  that edge stands over the sea and over the cell, or when there is no way at all (a room). So a boat is dry until its rail is
  0.3 m under, and one with a hole is not. The airtight rules do not do for this: no rail, half panel or slope is airtight. So
  walls are also the blocks' real shapes, in cells of a quarter of a block: armour by the corners of its shape, all else by its model's
  triangles, doors by the airtight rule alone. Hollows inside a single machine are not rooms.
- **D14c. Solid water stays low, only spray and foam fly** (the user, 2026-12-27). A thin sheet thrown up at the bow became a hill
  of sea in the height patch, over the rail and onto the deck. The patch now nears at most one cell of the simulation (0.5 m for
  boats, 1 m for long ships) over the sea and two under it (`Low` in `HullPatchKernels.hlsli`). The simulation itself is as before.
- **D14d. The collar of foam** (the user's photos of ships from above, 2026-12-27). `K_WHITEEMIT` also makes foam in surface cells within
  2.5 cells of the hull, by how fast the hull comes at the water there, and a little by how fast it slides along it. Less where
  the hull is thin, so the stem cuts clean water and the white starts where the hull gets wide. In bursts, so that its edge is torn.
  The water carries it outwards: the V. The bow wave nears a twelfth of the ship's width (0.2 m to one cell), before: one cell for all.
- **D14e. The mod's wake foam is left out at this ship** (`ModWakeHiding`), and stays on all others.
- **D15. Every way through the water leaves the dry part out.** The surface pass drops a pixel whose point is in a dry
  cell. The underwater pass finds where the view leaves the room and starts the water there, so a window is wet from the
  glass on. The thickness behind the surface, the glare of lights and their beams leave the dry part out too.
- **D15b. The waterline shows on the window** (the user, 2026-12-27: "we need to clearly see below water and above water in
  waterline"). Out of a dry room, above or below water is decided per pixel where the view leaves it, against the waves
  there, and not at the camera: air above the line, water below it, and the thin dark line between. This holds with the
  camera above the waterline too, when the sea shows through the window with no surface in between.
- **D16. Dropping pixels gets its own shaders** (`DRY_ROOMS`). `discard` in a shader that writes depth makes the GPU give up
  its early depth test for every sea pixel, so the plain shaders stay as they are and the dry ones are used only on frames
  with a dry room near the camera. They compile on a thread of their own the first time one is needed.
- **D18. Flooding is simulated water** (asked for by the user, 2026-12-27: "use the magic of the volumetric water", "we already
  paying the toll"; step 7b). When a block breaks or a door opens to the sea, the water bursts in through the hole, sloshes
  and fills the room. The simulation of D1 does it, with its box, its particles and its budget; no second one is added.
  - *One box.* It goes to the breach while the camera is inside the breached ship or base, else it stays with the bow wave.
    A ship at rest has no simulation running, so there a breach costs what a moving ship costs (section 2), while it fills.
  - *Walls.* The box lies around the hole and the room, sea outside included. In the hull's volume (D9) the cells of a
    flooding room are open and only its walls solid; D17 stays for all other rooms. The water outside pushes in by its own
    pressure, nothing blows it in. Cells are 0.5 m: a hole of a large block is 5 cells wide, one of a small block 1. Small
    ships therefore get only the level below.
  - *Other rooms, and before and after.* A room without the box fills as a flat level: per room its volume, its openings (cell
    faces to the sea or to another room), and 0.6 A √(2 g h) through each, h the difference of the levels. For scale: one
    large block at 2 m depth lets in 23 m³/s; the test room (420 m³) fills in about 20 s. The same sum tells the simulation's
    rate from outside whether it is believable. When the simulated room is full or calm, it is handed to the level and the
    box is free again; at the height of the sea the room is given up and is the sea.
  - *As built (2026-12-28), the levels:* a hole counts as one 10 s after the ship was first seen whole. An opening counts only as far as it lies under the higher
    water, so an open boat fills over its rail like over a weir. A room fills to the sea and is the sea then; closed again, it drains in about 30 s.
  - *Open questions, the user's:* does a hole low in the hull leave an air pocket (the simulation knows no air pressure, so its
    first version fills to the top)? Does a room closed again drain (proposed: in about 30 s, the game has no bilge pump)?
- **D19. What a flooding room draws.** A cell is dry when it is in a dry room and above that room's water: a room number per
  cell in D14's byte (its upper half: 0 wet, 1 dry, 2 to 9 a flooding room), and up to 8 levels per grid in b11. Without the simulation the surface is a level
  square cut to the room's cells, drawn in the sea's first step so that all of the sea's light is on it, with foam around the hole. With it, the surface is step 5's height patch, with the room's ceiling over it;
  the jet, which a height patch cannot show, is step 7's spray, drawn denser; the foam is step 6's map.
- **D27. Small things that fall into the sea get a ready-made splash** (the user, 2026-12-29: "i want splash animations", then "now start the small splashes"). Rocks, wreckage, bags, a person: up to 6 m, below which D8 simulates no ship. The
  simulation's cells are half a metre and there is one box; these are smaller, and many at once.
  - *The Water Mod's own* are nearly nothing: the drawing of its surface splashes is commented out (`WaterRenderSessionComponent`, "TODO REENABLE"). What shows is one particle effect, `WaterSplashSmall`, for characters and floating objects, and its sound. The sound stays.
  - *When* (`SplashWatch`, game thread): the plugin watches the things near the camera itself, as the mod's splash knows neither how fast nor how large. One comes when the underside goes through the sea, with its swell, at 1.5 m/s or more
    down; a weaker one when it comes out fast. Not in a dry room. A meteor is taken away by the mod in the tick it touches the sea: it counts where it would have been.
  - *What* (`Splash`, numbers only): size and speed give how fast the water is thrown (as the square root of speed times the root of g times size, never faster than the thing), how deep it drags air, and how long the foam stays.
  - *How it is drawn:* no simulation and no memory. Each drop's and bubble's place is worked out in the vertex shader from the splash's age and the drop's number (thrown up, falling back; bubbles dragged down, rising), into the same small targets,
    with the same pictures and light as a ship's spray and bubbles (D9 of the spray, step 7; bubbles, step 6). The sea's own shader adds the ring of foam and the rings of waves around it, by the formula for a stone's waves on deep water
    (Cauchy and Poisson: at the distance r after t the wave number is g t² / 4 r²), so long waves run ahead and short ones follow.
  - *Characters* are people, bots and bodies alike, not those who sit in a cockpit. Who falls in is inside their own splash, nearer to it than a quad can be drawn: drops and bubbles closer than an arm's length are moved out to that, and
    of a cloud that has the eye in it three in four bubbles are laid out in a box of 3.2 m before the eye, each fixed in the world and rising, so the eye goes through them.
  - *At most 24 at once*; one more takes the place of the one nearest its end.
  - *The mod's puff* is left out only where the plugin watches the thing that made it.
- **D28. For a ship that falls into the sea the simulation starts just before she touches it** (the user, 2026-12-29: "And if a grid fall into water?", then "yes, build the big ship splash next"). The water she pushes aside, the hole, the wave that
  rolls away and the sea falling back are the simulation's; it is D26's box, still over the place, begun earlier.
  - *When* (`Fall`, game thread, numbers only): she comes down at 3 m/s or more and touches within 0.3 s, her lowest corner against the sea with its swell. She is looked for up to 2.5 s before that, so that her blocks are read by then (`HullShape.Falls`); if they are not, the
    simulation still starts until she is 1.5 m deep. Not for a soft landing, one that bobs, or a boat that hops over waves: along the sea she may go no faster than twice her fall, or 6 m/s. It ends when she has lain still for 4 s, or 9 s
    after it began, or when she sails off, and fades in 2.5 s. When the sea then closes over her the same water goes on as D26's.
  - *The box* (`HullBox.LayOutSinking`) has 9 to 14 m of sea around the hull, by her length; a large ship for which that is too much gets D26's 9 m. The water beside her may stand 1.3 m high. While she is fast the steps get shorter, so
    that she crosses no more than 0.8 of a cell in one, down to 1/60 s: 23 a second at 14 m/s.
  - *Solid water stays low, only spray flies* (D14c). The cells are too coarse for the thin sheet a hull throws up, so it is made as drops along her waterline, by how fast the steel goes down there (`Crown` in `HullFluidCS.hlsl`): in uneven bunches, up and outward, never faster than
    1.15 times the root of her speed times the root of g times her width, as with small things (D27). Water that runs up her sides is held down to the height of the sea 4 m off: drawn as a height patch it was a heap of snow.
  - *Those drops leave the box*: up to 24 m beyond its sides they fly on, and turn to foam where they land. At most 32 768 are drawn; a ship with more than 90 m of waterline makes fewer and larger ones.
  - *Under water* more air than usual is torn down along her sides, drawn as step 6's bubbles.
- **D29. The wave of a ship that fell runs on beyond the box as a record of its edge** (the user, 2026-12-29: "Do you think this box size is enough?", then "yes, add the rings first"). The box holds the splash, the foam and the hole, but the trough was still 0.9 m
  deep 9.5 m from her and was forced flat 3 m further on. A larger box would take 2.5 times the cells, by estimate about 4 fps, and only move the edge.
  - *How* (`HullRing.hlsli`): along a line round her, 6 m inside the box's sides, the simulated height is written down 20 times a second. Outside, the sea is as high as it was at the nearest point of that line when the wave now here went through there, and
    lower by the way it has spread. In the box's last metres, where the water is calmed, the same record takes over, so there is no seam.
  - *Speed:* that of a deep-water wave twice as long as she is wide, 3 to 8 m/s. It fades out by 70 m from that line, 64 m past the box.
  - *Where it is kept:* 256 × 256 values under the height patch's own rows, so no new slot. Nothing is written or read when no ship has fallen.
- **D20. Flooding is only drawn.** The Water Mod keeps the physics and is not told: it counts an airtight room as buoyant until
  the game says it is not one any more, then drops it whole (and only for ships with an air vent). So the ship gets heavy at
  once while the room still fills, and a character in it swims at once. Each player's game fills the room by itself, from
  when it sees the hole; who comes later finds it full.
- **D17. In the simulation airtight cells count as solid** (D9), so no particle is ever inside.

### 5. Data, slots and files

| Slot | Contents | Passes |
|---|---|---|
| b11 (compute) | the simulation's constants, 224 bytes | hull water |
| b12 (compute; vertex and pixel while a ship makes waves or in the debug view) | the hull, its box, the foam map's place and the flooding room, 384 bytes | hull water |
| t8, t9 (same) | step 3: the swell over the box, the hull's volume | hull water |
| t0–t4, u0–u2 (compute) | the kernels' buffers, unbound after every half | hull water |
| t0 (vertex), t8, t22 (pixel) | step 7: the list of drops; their pictures, then the half-size sum; the scene's depth | spray |
| t5, t6 | step 5: height and slope patch; from step 6: foam map | surface (vertex: t5, pixel: both), volume (both) |
| b11, t7 (pixel) | step 4: up to 4 grids with dry rooms and their levels (496 bytes), and their cells | surface, volume |
| t10 (compute); t8, t9 (pixel) | step 7b: the room of a burst; its water's surface and the room again | hull water; the sea's first step |
| b11 (vertex) | step 7b: up to 16 rooms with water of their own (1024 bytes) | the sea's first step |

Buffers for the 110 × 20 × 63 cell box: particles 2 × 432 432 × 48 bytes (41 MB); 8 face arrays of 426 190 × 4 bytes
(14 MB); cell arrays (8 MB); sort keys (2 MB); spray, foam and bubbles 262 144 × 32 bytes (8 MB). 74 MB in all.

Files:

- Moved: `tools/fluidbox/Shaders/Fluid.hlsl` to `ClientPlugin/Shaders/HullFluidCS.hlsl`.
- New: `ClientPlugin/Render/HullFluid.cs` (step 1); `ClientPlugin/Bridge/HullShape.cs` (steps 3 and 4); `HullSpray` shaders (step 7);
  `Bridge/Flood.cs`, `Render/FloodSurfaces.cs`, `Render/FloodLay.cs`, `FloodVS.hlsl`, `FloodPS.hlsl` (step 7b); `Bridge/Burst.cs`,
  `Render/BurstSurface.cs`, `HullRoom.hlsli`, `BurstVS.hlsl`, `BurstPS.hlsl` (its burst); `RoomMouth.hlsli`, `FloodMouths.hlsli` (where it meets the sea).
- Changed: `ShaderSet.cs`, `WaterRenderer.cs`, `GpuTimer.cs`, `Config.cs`, `tools/compile_shaders.py`, `tools/fluidbox/Gpu.cs`,
  `tests/wms/scenes.py`; later `WaterVS.hlsl`, `WaterPS.hlsl`, `WaterCommon.hlsli`, `WaterQualitySettings.cs`.

### 6. Settings

| Setting | Control | Default | Low / Medium / High / Ultra | Description in the dialog |
|---|---|---|---|---|
| `DryRooms` (step 4) | checkbox | on | on on all | "No water inside airtight rooms and open boats." |
| `Flooding` (step 7b) | checkbox | on | on on all; simulated only with `HullWater`, else the level | "Rooms fill with water when their hull breaks, instead of at once. Only what you see: the ship's weight is up to the Water Mod." |
| `HullWater` (step 5) | checkbox | on (the user, 2026-12-28; off until then) | off / off / on / on | "Ships push the water: bow wave, wash, foam and spray, simulated around the nearest moving hull." |
| `HullDetail` (2026-12-28) | list | Normal | Normal / Normal / Normal / Fine | Light (2026-12-30, [contact.md](contact.md#ships-without-the-simulation)): waves and foam without the simulation. Fine: finer cells for the ship's water. Needs Hull water. |
| `HullSpray` (step 7) | checkbox | on | on on all | "Drops and spray thrown up by the simulated water, and its bubbles seen from under water. Needs Hull water. Off is a little cheaper." |
| `Splashes` (step 7d) | checkbox | on | on on all | "Rocks, wreckage and people that fall into the sea throw up water, drag bubbles down and leave foam and rings, in place of the Water Mod's small puff." |

Since 2026-12-28 they stand in a section of their own in the dialog, "Dynamic water" (the user's wish).

### 7. Steps

Every step ends the same way: `python tools/compile_shaders.py` (all OK), `python3 tests/run.py` (ok), a commit named
`M8 step K: ...`, then the in-game check, and wait.

**Step 1: the simulation in the game, nothing drawn (gate: cost).**

1. Move `Fluid.hlsl` (D2). Its two constant buffers take their registers from `SIM_REG` and `HULL_REG`, by default b11 and
   b12; the prototype passes b0 and b1. Add `K_FILL`: the calm sea at the start, one particle per sub-cell from the band's
   bottom row to the calm level, so that starting uploads nothing.
2. `Render/HullFluid.cs`: buffers, the 25 kernels, the step in two halves (D3), the prototype's boat as the hull, held at
   10 m/s: the box moves with it, so the open sides and the refill work as they would. The kernels compile on a thread of
   their own; until they are ready nothing runs.
3. `WaterRenderer.DrawInternal`: right after the first `GpuTimer.Begin(rc)`, before `Begin(rc, ...)`: `HullFluid.Update(rc)`
   when `HullWaterProbe` is on. The surface pass's own number must not contain it.
4. `GpuTimer`: a bracket around it, and a log line with the first half, the second half, the whole step and the slowest
   half in the window, over all steps, including those that sort.
5. `ShaderSet.Files` and `tools/compile_shaders.py`: the new file and its kernels.
6. A scene `hullcost` in `tests/wms/scenes.py`, in a group of its own: open sea, `HullWaterProbe` and `GpuTiming` on.

Check (in game, by the test): the log's numbers against the gate, and no error. With the probe off nothing changes.

**Step 2: the look with the game's way of drawing, offline (gate: look).** The prototype draws the boat, the turning boat and
the raft from a height patch, a foam map and spray quads only (D5, D6), beside its ray-marched pictures, with the kernels
the game would use. The user says whether it still looks real. If not: a surface mesh from the particles, whose cost is
then measured before going on.

**Step 3: hulls from grids (nothing visible but a debug view).** `HullShape` (D9), the choice of hull (D7), the box (D8) and
the swell (D10). Check: a debug view shows the simulated hull lying exactly on the real one, while turning too.

**Step 4: dry rooms.** `DryRooms` (D14 to D16), with its cost measured by a `CostSweep` entry. Check: a closed room below the
waterline of a floating ship and of a base on the seabed, with a window: no surface and no haze inside, water outside
the glass; the door opened and closed; the camera at the waterline; off is exactly M7.

**Step 5: the patch in the sea.** `HullWater`, t5 in `WaterVS` and `WaterPS`. Check: the bow wave sits on the hull; no seam
at the box's edge; off is exactly M7.

**Step 6: the foam map.** Check: the trail stays on the sea behind the ship and fades.

**Step 7: spray.** Check: spray at the bow, by day and in a ship's lights at night.

**Step 7b: flooding (gate: cost and look).** D18 to D20, after steps 5 to 7, whose patch, foam and spray it uses.

1. In the prototype: the test room (3 x 3 x 3 blocks inside) with one block out of its wall, below the waterline. Does the water
   come in through a hole of 5 cells, at the rate of the sum in D18, without leaking through walls? Its cost, beside the
   boat's. Pictures for the user: the burst, half full, full. If it is dearer than the boat or does not look real: stop, ask.
2. Rooms, openings and levels, checked in `tools/fluidbox` against volumes worked out by hand, level and rolling.
3. In the game: the box moved to the breach, the hand-over to the level and back.

Check (scene `flooding`): the test room holed: the water comes in at the hole, rises, never jumps, at the hand-over neither;
from inside and through the window from outside; two rooms with a door between; the cost while it fills.

**Step 7c: a ship that goes under.** D26. Check (scenes `sinking`, `filmsinking`, `filmblast`): the sea runs in over the deck and closes, white; the foam opens and fades; no jump when it starts or ends; the cost.

**Step 7d: small splashes.** D27.

1. Offline: `Splash.hlsli`, the drops, the bubbles, foam and rings in `tools/fluidbox` (`surface --splash 1`): a rock, a person, a large piece of wreckage, from above and from under water, at several ages. Cost of one and of 24. With none the sea is
   the same to the bit.
   Also as the one who fell sees it.
2. In the plugin: `Splash`, `SplashWatch` (game thread), `Splashes` (render side), the setting `Splashes`, the mod's puff left out.
3. In the game (scene `splash`): a rock, a person and a block of steel dropped into the sea from 8 to 16 m, seen from above, from under water and through the person's eyes; fps with none, one and many.

**Step 7e: a ship falls into the sea.** D28.

1. Offline: `surface --plunge 4` (the ship of step 7c from any height, level or bow first; `--plunge 5` one of 200 m), from outside, from low, from above and from under water. Cost. A ship that sinks (D26) looks as before.
2. In the plugin: `Fall`, `HullShape`, the box, the crown. The rules of `Fall` against falls, landings, bobbing and hopping by numbers (`fluid.py field`).
3. Her wave beyond the box (D29), offline: on a calm sea and on the usual one, with and without it (`--rings 0`), level and bow first. No seam at the box's edge. Cost.
4. In the game (scene `shipfall`): a ship that floats is lifted 12 m and let go, level and bow first, seen from outside, from near and from under water; fps at rest and while she falls in.

**Step 8: presets, cost and clean-up.** The preset values, `CostSweep` entries, the probe removed, a boat scene for the tests, the docs. Check (scene `presets`): the frame rate on each preset, on the open sea and beside a ship under way.

### 8. Rules for the implementation

1. Unbind outputs before binding a buffer as an input, and everything after each half; put nothing on t0–t4 of the pixel
   stage.
2. Write both constant buffers again at the start of the second half: another pass may have used a buffer of that size.
3. `particles` and `sorted` are swapped when a frame is recorded. Never record a half that may not be executed.
4. No allocation per frame: the kernels' arguments are fixed parameters, not arrays.
5. On any error: unbind, log once, stay off until the next session. Never throw into `WaterRenderer`.

### 9. Verification

| Scene | Expected |
|---|---|
| Probe on, open sea | Numbers inside the gate, no errors, the picture unchanged |
| A boat at rest on a swell | No waves, no foam |
| A boat at 5, 10 and 13 m/s, straight and turning | As the prototype's pictures, as far as D5 allows |
| Inside a watertight room below the waterline | No surface, no haze; water outside the window |
| Its door opened to the sea, then closed | Wet, then dry again within a second |
| A block broken out of its wall (step 7b) | Water bursts in at the hole and fills the room in seconds; the sea's cost no higher than beside a moving ship |
| Camera away from the sea and back | The water resumes without a jump |
| Screen mode changed (device reset) | The water starts again, no errors |
| `HullWater` and `DryRooms` off | Exactly M7 |

### 10. Known limitations after M8

- One hull at a time; small craft, characters and cargo only get a ready-made splash as they fall in or shoot out (D27): it does not know what floats beside it, and one who swims or wades makes none.
- Bullets and missiles make no splash.
- One ship at a time falls into the sea in simulated water. Her wave runs on up to 64 m beyond the box (D29), but as a copy of what left it: it does not bend round, or come back from, a shore, a rock or another ship, and it carries no foam. One that sails on at once starts her bow wave from a flat sea.
- Water does not overturn; the ship does not feel these waves (the mod keeps the physics).
- Waves end at the box's edge, but for those of a ship that fell in (D29); only foam goes on. After a hard stop low ripples can still end in a line ahead of the foam.
- On long hulls, the bow only.
- One breach at a time is simulated, and none on small ships; other rooms fill as a flat level. While a burst runs, no ship has a bow wave.
- One ship at a time goes under in simulated water, and of one that breaks in two one part.
- What bursts in does not push loose things or the ship, and cargo in its way counts as wall only where its block fills the cells.
- Flooding does not change how the ship floats, and is not the same second for second for all players.
- An open boat with a gap wider than a quarter of a block under the waterline, or made of several grids, has the sea inside.
- The mod's own effects (its bubbles, its fog when `UseModUnderwaterFog` is on) are not cut out of dry rooms.

## Progress log

- 2026-12-27, **planned.** Cost variants measured offline (section 2); the runner and `K_FILL` checked as section 3 says.
  Nothing has run in the game.
- 2026-12-27, **dry rooms added** at the user's request (section 1, D14 to D17, step 4).
- 2026-12-27, **step 1 built** as planned. Beyond the plan: the probe logs how many particles are alive (read back seconds
  later, so nothing waits), so that a cost is never read off a box that has run dry. With the shared kernel file the
  prototype's boat gives the same heights and counts as before the move.
- 2026-12-27, **step 1 measured in game** (`tests/run.py game hullcost`, 1440 × 900, High, native Linux; no errors):

  | Window of 5 s | First half, avg | Second half, avg | Step | Per frame at 60 fps | Slowest half |
  |---|---|---|---|---|---|
  | 1 (running up) | 2.45 ms | 2.01 ms | 4.46 ms | 2.23 ms | 6.8 ms |
  | 2 | 2.43 ms | 2.44 ms | 4.87 ms | 2.44 ms | 6.3 ms |
  | 3 | 2.24 ms | 2.68 ms | 4.92 ms | 2.46 ms | 7.1 ms |

  About 20 % more than offline (4.1 ms). The water is alive: 320 000 particles, about 22 000 new drops and bubbles a
  second. 70 MB of GPU memory. The 25 kernels were ready after 11.8 s on their own thread, with the game at 61 frames per
  second meanwhile.
  - **Verdict by section 2:** 4.0 to 5.5 ms, go on with trims. The halves are balanced on average.
  - **Not settled: the peaks.** Single halves took up to 7 ms. The sea's own pass has such peaks too (up to 16 ms with the
    probe off), so other programs on the GPU are a likely cause, not a proven one.
  - **Not settled: the whole frame.** With the frame limit lifted it ran at 54.7 frames per second without the probe and
    54.4 with it, so the frame did not grow; but the sea's own time fell from 6.7 to 4.9 ms in the same moment. That
    looks like a frame rate held by something else than the GPU, and a GPU that raises its clock when it gets more to do.
    The clock was not recorded. The third row of the gate is therefore not answered by this run.
  - Not checked: that the picture is the same with the probe on (the scene's pictures are taken before it starts).
- 2026-12-27, **step 2 built, offline** (`follow --look VIEWS --draw both`: `Look.hlsl` with `GAME`, `GameLook.cs`). Both
  ways draw the same moment of the same run. [Picture](img/m8-look-both-ways.jpg): reference left, the game's way right.
  - **Height patch:** 220 × 126 texels of 0.25 m. Per column of cells, how high the water reaches without a gap; the
    highest particle near that; lowered where there is little water behind it; two smoothing passes; filled in under the
    hull. The sea's 0.5 m mesh takes the height, the pixels the slope. A 0.25 m mesh looked no better.
  - **Three faults found and fixed:** loose particles at a breaking edge made a row of scallops (now lowered by how much
    water there is); the highest particle lies 0.37 m over the true level, which lifted the whole patch (measured on
    calm water, `--patchlevels 1`, now taken off); dark humps where water curls over (steep faces below a white crest
    are now white).
  - **Spray:** quads from a list, 16 pictures of strands of drops and torn mist, drawn out along their way. Water that has
    left the surface goes into the same list.
  - **Cost**, GTX 1050 Ti, 1920 × 1080, bow and side views:

    | | Boat, 10 m/s | Raft, 13 m/s |
    |---|---|---|
    | Per step: foam map, height patch, spray list | 0.15 + 0.27 + 0.23 ms | 0.16 + 0.30 + 0.26 ms |
    | Per frame: spray quads at half size (full size) | 0.18 ms (0.64) | 0.44 ms (1.57) |
    | Per frame at 60 fps, 30 steps a second | **0.51 ms** | **0.80 ms** |

    Not in it: what the sea's own shaders pay to read the patch and the foam map, and laying the half-size spray over the
    picture. Both are only known in the game.
  - **What it loses**, by the agent's reading: single drops (half-size spray turns them to mist), water that curls over,
    seeing through a thin crest. The turning boat is closest to the reference, the raft furthest from it.
  - **Not like the game yet:** lighting, reflections and ripples are the prototype's, not the plugin's sea; the hull's
    mirror image is traced, where the game has a screen-space one. The patch changes 30 times a second; what that looks
    like at 60 frames was not looked at.
  - A boat at rest on a swell: no foam and no waves of its own, the same as the reference.
  - The user sent two photos on the way, without words, taken here as references for the look: a motor yacht (low, dense
    white wash with a ragged edge) and a landing hovercraft (hardly any bow wave, much fine mist).
- 2026-12-27, **the user on step 2's look: "the bow looks so chaotic"**, with photos of container ships: a clean wave off
  each side of the stem, low lacy foam along the hull, no mist, calm water ahead. Causes tried one at a time, offline:
  - **The hull's shape is most of it.** The test boat is a brick with a flat front 7.5 m wide. The same boat with a pointed
    bow (`--prow 7.5`, a new hull part) gives a clean wave to each side at the same 10 m/s
    ([picture](img/m8-look-calmer-bow.jpg): top, the brick before and now; middle, the pointed bow at two moments; bottom,
    turning). So D9, the real hull with its slopes, matters for the look and not only for the fit.
  - **The drawing's share, changed:** mist only from water faster than 7 m/s, full at 16; heights averaged over 0.2 s in
    the ship's frame, where its bow wave stands still (`--steady`); no dents where a cell under the surface is empty for a
    moment; lacier foam; foam and ball sizes follow the cell size.
  - **How much calmer the brick is:** little. Change over time at the bow, in grey levels: reference 18.2, before 18.9,
    now 17.6. A flat front at 10 m/s goes on churning.
  - Raft, turning, and a boat at rest on a swell looked at again: no false waves or foam at rest.
  - The cost stays: 0.16 + 0.28 + 0.27 ms per step and 0.18 ms per frame, 0.53 ms per frame in all for the boat.
  - **Open:** the 80 m ship (1 m cells) has less foam than the photos, and in streaks.
- 2026-12-27, **step 2's look accepted** by the user, with the pointed bow. Gate 2 is passed.
- 2026-12-27, **step 3 built**, not run in the game yet. `HullShape` picks the ship (D7) and reads its blocks, `HullField`
  is the volume (D9), `HullBox` the box (D8) and the swell (D10); the debug view `HullWater` shows them on the sea.
  - Blocks that are not armour count as the box around their model inside their own cells, so a lamp is a small box.
    Blocks without collision are left out. Doors, damage and half-built blocks are not looked at.
  - The box is 0.5 m cells for hulls that leave it at least 55 m long (up to about 20 x 7.5 m whole), else 0.75 or 1 m;
    long hulls get the bow part. Its floor goes down to 3 m under the keel, 12 m at most.
  - A ship at rest is picked too when nothing moves, so that the view can be checked on it. Whether it should be
    simulated is for step 5.
  - **Checked without the game** (`python3 tools/fluid.py field`, now part of `tests/run.py`): flat sides exact, the sloped
    bow within 11 mm; on four boats that list, pitch, turn and heave on a swell the GPU has the hull within 4 mm and the
    swell within 2 mm, and a point carried by the hull's velocity stays on the hull. The last check fails, as it should,
    with the swell's rise, its slope or the turning broken on purpose.
  - The same boat as boxes and as a volume, 8 s at 10 m/s: calm at rest in both, the cost the same (4.2 ms a step).
  - **Found on the way:** the prototype's boat lies exactly on the cells' borders, and that makes its bow wilder. Moved
    off them by a quarter or half a cell, as a real ship is, the boxes give about 340 drops of spray
    in place of 650, the volume 280 to 320, with the side wash the same. So step 2's pictures probably show more spray
    than the game will.
  - Not known before the in-game check: how long reading a big ship's blocks holds up the game thread (the volume of
    300 x 60 x 60 m took 0.4 s on its own thread), and whether the hull lies on the drawn ship while it turns.
- 2026-12-27, **step 3 tested in game** (scene `hullshape`, native Linux, GTX 1050 Ti, 1440 x 900): passes. The boat with
  the pointed bow, 49 blocks, at rest and driven round a circle of 20 m at 8 m/s while it rolls, pitches and heaves:
  no red and no magenta pixel in four pictures, and the yellow band touches the ship where it can be seen. No errors.
  - Box 111 x 20 x 63 cells of 0.5 m, 320 000 particles, 70 MB. A step costs 4.0 to 5.1 ms, 2.0 to 2.6 ms per frame at
    60 fps, single halves up to 7.2 ms. The kernels took 12 s to compile, the sea's shaders 63 s (first start with them).
  - Not covered: a big ship (whether reading its blocks holds up the game thread), small-grid ships, a ship moved by the
    game's physics and flown by a player. The user has not checked it yet.
- 2026-12-27, the user on ships at rest: the plan stays, a ship at rest makes no water of its own.
- 2026-12-27, **step 4 built**, not run in the game yet: `DryRooms`, on in all presets.
  - **Checked without the game** (`python3 tools/fluid.py field`, part of `tests/run.py`): 12 grids of random walls and
    windows against the plainest way to flood them, no cell wrong; rays against steps of 4 mm, 3 mm off at most; the GPU's
    rays the same; in a steel room with a window the water starts at the glass. The 14 plain shaders compile to the same
    bytes as before the step.
  - In a dry room daylight still gets darker with depth, without the water's colour; its lamps shine as in air.
  - Not covered: rooms made of two grids (a piston, a docked ship); the Water Mod's own bubbles and splashes inside a hull;
    reflections on the sea. An open boat stays as it was.
  - The scene `dryroom` looks at a window across the waterline, at a wall below it, from outside, and opens the door. It also
    measures the cost.
- 2026-12-27, **step 4 tested in the game** (scene `dryroom`, one room of 5 x 5 x 5 large blocks without an air
  vent), not yet confirmed by the user. Inside: no water in front of a wall below the sea; in the window nothing above the
  waterline and water below it; with the door open the whole view is under water again. The run itself reported one fault,
  "no water below the waterline in the window": the check looked for a brighter red than the debug view draws. Corrected, it
  passes on that run's saved pictures (95 % marked below the line, 0 % above); the scene has not been played again since.
  - At the window the sea cost 1.7 ms with dry rooms and 2.4 ms without (less water on the screen). The cost with a dry room
    seen from outside is not measured.
  - The two dry shaders took 15.0 s and 2.5 s to compile, beside the game; until then the water shows inside.
- 2026-12-27, **a black line on the waterline** (seen by the user in the window's picture, and when the head goes under). Two
  things, neither from the dry rooms:
  - *Pure black, up to 5 pixels at eye level, there with dry rooms off too:* crests higher than the eye. The soft edge of
    beaches fades the sea out where the point behind it lies at no depth. A ray that climbs through a crest ends in the sky,
    at no depth: the crest was drawn clear, over the raw sky without its air (stars show in the band). The way through the
    water now counts there too (`edgeV` in `WaterSurfacePS`). Played in the game: no black pixel left in six pictures.
  - A first fix, for normals that point away from the viewer, was not the cause: played in the game, the band stayed. It is
    kept, because such a crest, once drawn, would mirror the void below the horizon.
  - *The meniscus* drawn on purpose: softened from 55 % to 25 % darker, still about two pixels.
  - New scene `waterline`: eyes at the waterline, six pictures while the waves pass, no black pixels at eye level; `dryroom`
    checks its window the same way. With the first fix `waterline` failed (5 % black at worst); with the second both pass,
    the corrected check of the window included. Not confirmed by the user yet.
  - **What was left of it, a dark strip under the horizon** (the user saw it again in the next pictures): not black, but 0.66 of
    the brightness of the water before it. At grazing angles the sea lost its own colour by Fresnel, while the game's table for
    rough surfaces gave less mirrored sky than that back; and mirrored rays below the horizon read the dark ground of the sky
    map. Now both use the table, and the ray stays above the water. This changes far water everywhere, and `waterline` checks
    it (`strip`, at least 0.8). Tested in game 2026-12-27 (scenes `waterline`, `dryroom`): 0.99 to 1.02 in six pictures, and
    the strip in the window is gone. Not confirmed by the user yet. The waves did not cover the camera in that run. From just
    under the surface earlier pictures show a soft line about 20 % darker at eye level, where the underside of the waves
    mirrors deeper water: left as it is until the user says.
- 2026-12-27, **flooding added** at the user's request (D18 to D20, step 7b), with the simulated water and its budget. Planned
  only; whether the simulation holds up in a room is not tried yet.
- 2026-12-27, **step 5 built**, not run in the game. After each step seven kernels turn the particles into a patch of heights
  and slopes over the box (`HullPatchKernels.hlsli`, one source with the prototype: compiled, the kernels are byte for byte
  those of the accepted look, but for a struct's name). Decided on the way:
  - The patch is kept in the ship's frame and blended between the last two steps each frame, so 30 steps a second do not
    show as jumps; the sea is therefore up to one step (33 ms) behind the simulation.
  - Only a ship that moves makes waves: from 2.5 m/s over the sea, until it falls under 1.5 m/s. They come in over 1 s and go
    in 4 s. At rest nothing runs, and after 30 s the memory is free again.
  - A camera inside the box near the sea is handled per pixel, as at the waterline: a bow wave can wash over it.
  - Six of the ten pressure sweeps run in the first half now, not four: the second half also makes the patch.
  - The sea's shaders are the same with it on or off; with nothing bound the patch reads as zero.
  Checked by `tools/fluid.py field`: a hill of water of a known shape, on four ships in any position, comes out of the sea's
  own lookup at the right height (within 4 mm) and slope (within 0.005), is 0 outside the box, and 0 with nothing bound.
- 2026-12-27, **step 5 played in game** (scene `bowwave`, 1440 × 900, High, GTX 1050 Ti, native Linux; the boat at 10 m/s):
  - The water climbs the bow and runs down along the side; no seam at the box's edge in any picture; nothing at rest; no
    errors. The white on the hull is the sea's own shore foam, which follows the raised waterline. Off the hull the wash hardly
    shows: the open sea is shaded so flat that its slopes do not read (see the surface in the known issues).
  - **Cost:** 5.1 to 5.8 ms per step with the patch, against 4.5 to 4.9 for the simulation alone: 2.5 to 2.9 ms per frame at 60
    fps, with 2.0 proposed. The game ran at 50 fps before the boat set off and at 41 to 43 with its waves. That is at the
    line where the gate says stop and let the user choose; the trims (2 m band, smaller box) are not in.
  - The scene itself failed twice, on the test: a script that could not reach the boat's driver, then a comparison that clouds and
    swell drowned. Both rewritten; the second is not played yet.
- 2026-12-27, **step 6, the foam trail, built**, not run in the game. After each step the foam, spray and bubble particles are
  added up in a map of 512 x 512 texels of 0.25 m that lies still in the world: 3 m of it before the box, the rest behind, some 65 m
  of trail. Inside the box it follows the particles, behind it the foam stays where it was left and fades (7 s to a third). The
  sea draws it with the prototype's look (cells, then threads), rougher water and pale bubbles under it, lit by sun, sky and ship
  lights. It outlives the waves by up to 30 s when the ship stops. When another ship is picked, or this one turns its bow to
  another side, the old trail is dropped at once: known, left so.
  Checked by `tools/fluid.py field`: foam at one spot of the sea, with the ship sailing on in a bend, stays within 4 cm of its place
  over 40 m, its pattern does not slide, and it fades at the right rate, on four ships anywhere on the planet.
- 2026-12-27, **step 7, the spray, built**, not run in the game. After each step two kernels list what flies: the living drops, and
  the water itself where it is over a gap, which a height patch cannot show; at most 16 384. Each is a quad drawn out along its
  way, with the prototype's pictures, added up at half the picture's size and hidden softly behind what is nearer; one more pass
  lights the sum by sun with its shadows, sky and lamps, and lays it over the picture after the atmosphere and the planet's clouds.
  Not drawn while the camera is under water. An error switches off only the spray.
  Checked by `tools/fluid.py field`: of 1024 particles of every kind exactly the right ones are listed, a drop is drawn within
  2 cm of its place in the world with its right distance, and not at all behind a wall, on four ships anywhere on the planet.
  **Not checked without the game:** its light, its blending into the picture, and what steps 6 and 7 cost.
- 2026-12-27, **steps 6 and 7 played in the game** (scene `bowwave`, passes: around the boat the picture differs by 22.4 from the
  one with the waves switched off, which differs by 1.8 from itself). A boat of 22 x 8 m at 10 m/s leaves foam at both sides and
  behind it, the bow throws spray, nothing at rest, no errors. **44.7 fps with the ship's water, 55.8 without, in the same view**
  (GTX 1050 Ti, 5.5 ms a step). Whether it looks right is the user's to say. Seen in the pictures:
  - The bow in the sun is one flat white: 89 % of its pixels there are at the top of the scale. In the shade the same foam shows
    its threads. Open.
  - A dark patch right behind the stern, where the water lies in the boat's shade. It is there without the waves too, smaller. Not
    explained yet, open.
  - The first four pictures were taken before the foam had gathered; the scene waits 10 s now (not played since).
- 2026-12-27, **the white bow and the dark patch**, fixed and played in the game (scene `bowwave`, passes; the user chose this fix).
  - Thick foam got heaps and hollows (`HullFoamRelief`), is less white than thin foam, and the spray over it is dimmer. Of the
    bright pixels at the bow, seen from ahead, 64 % were pure white, now none; the scene fails over 30 %.
  - The dark patch was the boat's own shadow. The sea took all sunlight from the water body where its surface is in shadow. Now two
    more shadow lookups, 0.29 and 1.39 mean path lengths down the view ray, give back up to 80 % of it (`waterLight` in
    `WaterPS.hlsl`). Only pixels in shadow pay. **This changes the sea without ships' water too:** shadows of ships on it are paler; a
    shadow wide enough to cover those points (a mountain's) should stay as it was, by the arithmetic, not looked at in the game.
  - Left: a narrow, nearly black strip along the waterline on the shaded side, where one looks at the hull's own shaded side
    under water.
  - 43.2 fps with the ship's water, 52.0 without. The sea itself takes 7.5 ms, 7.4 in the run before. The foam at the bow comes
    and goes between pictures of the same view; probably the swell, which lifts and drops the sea at a boat held at one height.
- 2026-12-27, **open boats are dry, solid water stays low** (D14b, D14c; asked for by the user with a screenshot of a boat of theirs).
  Checked by `tools/fluid.py field`: open boats level, down by the head, holed, sunk and keel up. Played in the game: `openboat`
  passes (dry at rest and at 8.65 m/s, wet once the rail is under), the user's boat (836 small blocks) has no sea on its deck with the
  sea as high as the deck, `bowwave` passes. Cost under way, with the ship's water on: 37.1 fps with dry holds, 39.9 without
  (test boat), 28.1 and 30.8 (the user's boat). `bowwave`: 39.1 fps with the ship's water, 50.4 without.
  - `dryroom` found that an open door no longer let the sea in: its frame closed the doorway in the finer cells. Doors go by the
    airtight rule alone now; played again, passes.
  - `dryroom` still fails on the dark strip along the waterline in the window (0.68, 0.75 asked). With the glass taken out it is
    gone (0.97), so it comes from the glass. (Wrong: see [sea-surface](sea-surface.md#still-open).)
  - Seen in the pictures: under way there is little foam at the bow, and the spray looks like smoke. Next.
- 2026-12-27, **the bow after the user's photos** (D14d, D14e). Built and drawn offline (`follow --boat launch`, `skiff`, `--prow 5`,
  `frigate --prow 14`; new views `over`, `fover`, `sover`): a V of foam on all of them, where the slim boat had none. The water is drawn
  0.33 m high at the bow of an 18 x 4 m boat, 0.50 m at 7.5 m of width, 0.98 m at 20 m (8 to 8.65 m/s). Spray is drawn from finer
  mip levels: at half the picture's size the drops blurred into smoke. `field` passes. **Not played in the game yet**, cost there not known.
  - Open: the blunt test boat throws less water aside in the game than offline at the same size and speed.
- 2026-12-27, **the bow played in the game, and why its foam hugged the hull.** Played: `bowwave` passes (the mod's wake foam is left out
  at this boat only, and comes back with `HullWater` off): 41.7 fps with the ship's water, 50.9 without. The user's boat at 8.65 m/s:
  white along the hull and a trail, deck clear, 30.9 fps, 32.1 without dry holds. `openboat` passed too, but its boat stood still: the
  game takes a second session component of the same name and priority for a double and never runs it. Each `Driver` has its own
  priority now, and the scene fails when the boat does not sail. The test boat's figures under way in the entry on open boats
  (37.1 and 39.9 fps) may have the same fault: not known. The user's boat did sail.
  - The foam was a band half a metre to a metre wide, offline a V. Neither the jerky motion, the turn nor the hull's volume does that, but
    steps left out do (`follow --lag 1.1`, `1.3`: the game's picture): see D3. That also explains the point left open above, the blunt
    boat that throws less water aside. Steps of the right length (`--hz 25`, `20`) give the V again, offline.
  - `StepTime` built; `field` checks the water's time against the game's from 25 to 120 fps, and `bowwave` measures it (`water_time`).
    No more steps run than before. Played: next entry.
- 2026-12-27, **`StepTime` played in the game**: `bowwave` and `openboat` pass, `water_time` 1.011. The pictures show the foam opening out at
  the bow and lying in a collar one to three metres wide on both test boats; on the user's boat it is wider than before, still slim, as its bow is.
  - With the ship's water: 41.8 fps (`bowwave`, 41.7 before the change), the user's boat 31.3 (30.9). Its small test boat, really under way
    this time: 36.6 fps with dry holds, 40.8 without. The user's boat without them: 35.0.
  - `bowwave` without the ship's water gave 60.9 fps, 50.9 in the run before, with the same settings: that number is not steady from run
    to run, so what the ship's water costs is known only as "9 to 19 fps". Open.
  - Seen in the pictures: drops of spray come over the rail and fall on the deck; the large boat's foam is torn into separate strips along its sides.
- 2026-12-27, **deck, side foam and window** (asked for by the user: "fix them"). Built, checked offline, played the same day (next entry):
  - No spray over the deck (`OffDeck` in `K_SPRAYLIST`): a drop with the hull under it is not drawn, softly over the last 0.4 m to the
    rail. `field` lists drops over four ships: exactly those over the deck are left out.
  - Foam takes a random walk (`Churn`, 0.4 m2/s) for the eddies the grid does not have. Without it foam gathers in lines along the hull. Drawn
    offline at 0, 0.12, 0.25 and 0.5: lines at 0, lace from 0.25 on, the collar at the bow the same.
  - The window: see [sea-surface](sea-surface.md#still-open).
  - Drops were drawn as if steps were always 1/30 s; the step's real length now goes along (`PatchParams.z`).
- 2026-12-27, **played** (`dryroom`, `bowwave`, `openboat`, and `openboat` with the user's boat; all passed). In the pictures:
  - Window: the strip is gone, 0.96 at the line (0.68 before).
  - Side foam: lace instead of lines, on all three boats.
  - Deck: clear on the small test boat, not on the user's: fainter drops still over the bow.
  - fps: `bowwave` 39.2 with the ship's water, 51.9 without; `openboat` 39.4 with dry holds, 38.8 without; the user's boat 33.0
    and 36.1. Within what these numbers differ from run to run, so no cost seen.
- 2026-12-27, **thin decks**. Built, checked offline, played the same day (`openboat` with the user's boat: no drops over its deck in the pictures, 32.7 fps with dry holds, 35.3 without). `OffDeck` asked how deep the hull is below a drop, 0.4 m for
  none at all. A small ship's deck is one 0.5 m block, 0.25 m deep at most, and a panel is never inside: there drops were only fainter.
  It now asks how near the hull comes to the line straight down. `field` had the same mistake, as it copied the rule; it now goes by the
  blocks, and has a fifth boat with a thin deck. There the old rule got 43 wrong and on the others 8 to 10, the new one none.
- 2026-12-28, **cheaper water** (the user's choice: "more fps", keep the look). Built, checked offline, played the same day (below). Three runs of each
  were compared where one was not enough: runs differ by chance.
  - Steps by speed (D3). Loose water at 10 m/s: 530 bits at 30 steps, 640 at 25, 1 900 at 22, 3 200 at 20. Foam is the same at all of them.
  - 16 m of box behind the ship, not 25: the bow and the sides do not change, the foam trail goes on in its map. **Lost:** the low waves
    of the wake end 9 m sooner.
  - Particles 2.5 m deep, not 3 (0.5 m cells only). 2 m would take a quarter of the foam.
  - 8 pressure sweeps, not 10: no difference found.
  - Tried and left: 10 m beside the ship (a blunt boat's foam spreads a tenth less), 3 m of air (half the foam).
  - Checked: the test boat, the slim launch, the blunt skiff, a turn of 0.25 rad/s, the frigate at 0.75 m (4 % less foam, within chance).
    `field` has the water's time from 20 to 120 fps at three speeds that go up and down.

    | Offline | Before | After | GPU time a second |
    |---|---|---|---|
    | Test boat, 10 m/s | 4.7 ms × 30 | 3.6 ms × 25 | 142 to 90 ms, 36 % less |
    | Launch, 8.65 m/s | 3.9 ms × 30 | 3.0 ms × 21.6 | 117 to 65 ms, 44 % less |

    Worked out from this for the game: 2 to 3 fps more under way. The sea's own shader and the spray's quads are not in it.
  - **Played** (`bowwave`, `openboat`, `openboat` with the user's boat; all passed; `water_time` 1.011). In the pictures the foam trail
    and the deck are as before on all three. `bowwave`'s step takes 4.65 ms and runs 27 times a second (before: 5.86 ms, 30 times).

    | In the game, fps | Before | After |
    |---|---|---|
    | `bowwave`, with the ship's water | 39.2 | 41.3 |
    | `bowwave`, without | 51.9 | 50.4 |
    | `openboat`, dry holds on / off | 39.4 / 38.8 | 38.2 / 38.6 |
    | The user's boat, dry holds on / off | 32.7 / 35.3 | 35.9 / 34.6 |

    One run each, and runs differ by 1 to 3 fps: about 2 fps gained on `bowwave`, about 1 on the user's boat, none seen on `openboat`.
- 2026-12-28, **Ultra's finer water, the box that runs on, and flooding as a level** (steps 7b.1 and 7b.2). Nothing of this is played in the game yet.
  - `HullWater` is on from High (the user's wish), `HullDetail` Fine on Ultra: 0.375 m cells, thinner foam and more, smaller drops.
    Cost: [performance.md](../performance.md).
  - **Hard stop** (D21): 25 m/s to rest at 30 m/s² offline (`follow --stop 3 --brake 30`, `--runon 0` for the old way). Before, the foam ended in a straight wall at the front and
    sides; now in ragged edges. `field` checks the box's run at 20, 40 and 120 fps: 25.6 m ahead at each, and back at the ship once it sails on.
  - **Levels** (D18): `field` compares volumes and hole sizes with sums by hand; the test room is full after 16.7 s (17.1 by hand), no water is lost
    between two rooms, and the drawn cells agree with the shader's rays. Pictures: `surface --waterline 4`.
  - **The burst, in the prototype** (`follow --boat hold --breach 1 --film hold,breach`): a hollow hull of 46 × 16 m, its hold 4.5 m under the waterline, a hole of 5 × 2.5 m, a
    bulkhead with a doorway, four crates. The water arcs in, spreads over the floor, breaks on the bulkhead and pours on through the doorway.
    1 138 m³ after 22 s against 1 120 by the root law, no particle in a wall. So D18's sum and the simulation agree, and walls hold.
    It costs 9 to 11 ms a step, against 3.6 for the test boat: this hull is large (124 × 26 × 68 cells, 973 000 particles). The film takes 60 steps a second,
    more than half of all the card's time; at the game's 30 it would still be over a quarter (60 fps would become about 43, before anything is drawn of it).
    So in the game the box has to lie around the hole and one room, as D18 says, not around such a ship. 30 steps are not tried with a burst yet.
    Its pictures are ray-marched, not the game's height patch: how the burst looks with that is still to be drawn (gate of step 7b).
  - Cost of the levels, offline at 1440 x 900: views into a flooding room take 4.7 to 10.7 ms, 8.2 on average, against 1.8 for a dry room's window.
    From the 73 to 86 fps the window had in the game that makes about 50 while the room is in view and has water in it. Without such a room, nothing.
  - The sea without a flooding room is as before: seven ordinary, 16 waterline and eight dry-room views, no pixel differs.
- 2026-12-28, **played: the levels, High against Ultra, and the hard stop** (GTX 1050 Ti, native Linux, 1440 x 900, no plugin error in the log). Tested by scenes; the user has not said yet how it looks.
  - `flooding`: through the door 0, 15, 36, 57, 82, 102 m³ from second to second; shut again 92 to 0; through the hole 0 to 264 m³ in some 20 readings, then as high as the sea.
    62.8 fps at the window when full. The first run failed on the test's own mistake: it stopped at its first reading.
  - `dryroom` and `openboat` pass: 45.8 fps with dry holds, 50.3 without, at 8.76 m/s. `bowwave` passes: 54.9 fps with the ship's water, 70.5 without; 4.4 ms a step, 29 a second, `water_time` 1.008.
  - High and Ultra in turns with a boat under way: 55.2 and 44.2 fps, 65.4 without the ship's water. **Ultra had far less foam than High** (fixed below).
  - Hard stop from 25 m/s: the box runs on 28.5 m, and the foam ends without a wall.
  - A ship of 50 m with a hole of 5 x 2.5 m: 602 m³ after 10 s, 1 137 after 20 s, 1 791 after 40 s, level with the sea after some 45 s.
  - Fault seen: a jump at the end, when the full room became part of the sea. A room with a surface of its own now keeps it. Built, not played.
- 2026-12-28, **the burst in the plugin** (step 7b.3, D22; the user: "so make it work like in simulation"). Built, checked offline, **not played in the game yet**.
  - Scene (`fluid.py surface --waterline 5`): the 50 m ship above without its bow, with the plugin's own reading of the grid, kernels and shaders, at 30 steps a second. A box of 89 x 23 x 52
    cells of 0.5 m, 190 000 to 270 000 particles. None in the room before the hole, none ever in a wall.

    | After | Simulated | `Flood`'s sum |
    |---|---|---|
    | 1 s | 52 m³ | 60 m³ |
    | 2 s | 114 | 119 |
    | 4 s | 241 | 238 |
    | 8 s | 500 | 471 |
    | 16 s | 1 028 | 905 |

  - Cost: [performance.md](../performance.md).
  - `field` checks the room's walls against the blocks at 2 563 places, a second hole beside the first (the water goes on), the box with the ship leaning and turned, and when a burst starts and ends.
    It found two faults, both fixed: the edge between two neighbouring holes counted as a third one and started the water anew; and with 1 m cells the strip that fills up the sea
    reached 0.65 m into the room, through a sound wall.
  - Without a burst nothing changes: 39 views (sea, eye at the surface, dry room, beach, flooded room), no pixel differs.
  - Not in the offline pictures: the drops in the air. Not tried: how it looks in a ship's own light, and a room with a ceiling.
- 2026-12-28, **the burst played in the game** (GTX 1050 Ti, 1440 x 900, native Linux; no error of the plugin in the log).
  - `flooding`: through the door 0, 25, 46, 66, 93 m³, the simulation shown in 4 of 5 readings; shut again 93 to 0; through the hole up to the sea in some 20 readings, then with its swell (243 to 266 m³).
    58.1 fps at the window when full. No jump at the end. **It failed on its own rule**: it asked for 98 % of what the room holds, and this room reaches up over the sea. Now it compares the two heights.
  - A ship of 50 m with a hole of 5 x 2.5 m, High: 76.4 fps with a dry hold; while it bursts 50.7, 40.3, 39.7, 37.3, 35.7, 35.1, 35.7 fps, every 5 s up to 36 s (262 to 1 619 m³); the same view with the
    level only 54. Water shoots in, foams, climbs and settles into the level (film for the user). My 46 fps worked out before were too many: a step grew from 4.4 to 9.2 ms as the room filled.
  - Ultra's foam, from astern: at least as much as High's. High 44 to 47 fps there, Ultra 34 to 37.
  - Faults: the sea in the room's window drawn as the room's own water, bright, with dark arcs; foam darker than the water in a dark room; the fps above.
- 2026-12-28, **those faults fixed**. Built, checked offline; played next (below). Offline scene with a deck over the hold and a window beside the hole (`--roof 1`): it showed all three.
  - *The window.* Particles of the sea outside reached into the window's plate, and the smoothing carried them on through it. Now they stay out of plates; in a plate there is water only where some
    lies on it in the room. The sea in the window is as without a burst.
  - *Dark foam.* The foam was right, the water too bright: it took sunlight sideways out of the lit sea, through the plates. Not in a room any more. What is seen through the hole beyond the room
    shines as in the window beside it (`WaterInScatter`); as water seen from above it was nearly black.
  - *The fps.* The water crowded together at the bottom: after 36 s 2 253 m³ of particles took up 1 018 m³, `Flood` said 1 665. Such cells never count as deep, so nearly all particles went into
    the surface. Now cells over 1.15 times full push apart (`RoomSpread`), in rooms only, by the mean with their neighbours; the prototype's rule by single cells made the sea swell. After 36 s
    1 700 to 1 900 m³ take up some 1 450. The surface's sums are packed in two numbers for each cell instead of four, and walls count as water when a particle asks whether it is deep.
    A step after 32 to 36 s: 9.0 ms before, 5.5 now, of it the surface 5.3 and 1.8. Worked out from the run above: about 40 fps at the end instead of 35.
  - In 24 views without flooding no pixel differs. A flooded room's water changes a little where it lies in the shade.
- 2026-12-28, **played again** (same machine and settings; no error of the plugin in the log).
  - `flooding` passes: through the door 0, 25, 46, 67, 92 m³, through the hole 0 to 238 m³ in 17 readings, the simulation shown in 15; full 0.22 m under the sea; 57.3 fps at the window when full.
  - The ship of 50 m, High: 75.8 fps with a dry hold; while it bursts 48.3, 37.7, 37.1, 42.9, 45.7, 46.3, 41.9 fps, every 5 s up to 36 s (286 to 1 707 m³). **A step stays at 5.4 to 5.6 ms** as the hold fills;
    it grew to 9.2 before. The end, which had been slowest, has 42 to 46 fps instead of 35. The same view with the level only: 60 to 67 fps (54 in the run before).
  - In the window no bright patch and no arcs in the first second any more; the water in the dark room is dark, and foam lighter than it.
  - Still wrong: **the sea behind the room's water and a window is far brighter than through the bare window**. The colour is right: with the pane broken out there is no seam (0.97 to 1.02 times). It is the pane:
    the game draws glass after the sea, the room's water stands before it and hides it, and with it its tint. That lets 0.13, 0.17, 0.28 of the sky through (r, g, b, off the pictures), and 0.04, 0.10, 0.17
    of the sea. Only a room's water knows no glass; to darken it there the shader has to know which of a room's walls are glass. Not built.
  - Two smaller ones, fixed after the run, checked offline only: a view that left the room over the sea took the sky for endless water (dark shapes at the top of the window), and the water along the
    shaded side of an open hold was too dark, as it got no light from the sunlit water in the same hold.
- 2026-12-28, **glass** (D23, both faults from the pictures; the second reported by the user). Built, checked offline, **not played in the game yet**.
  - The tint, worked out from the pictures of the run above with the game's tone curve undone: a pane lets 0.054 to 0.069 of the light through, sky or sea, any colour (0.067 fits both), and adds next to
    nothing. The numbers in the entry above are of the finished picture. It is a constant of the material (0.9 covered, whatever the light), and holds for the dark side only: a window has a dark face and a clear one (0.01 to 0.02 covered, by dirt at its edges). The test room had its window in the wrong way round (seen by the user), the dark face in; it is turned since.
  - *Before:* over a room's water the window behind it was bright, because the water hid the pane. From under water the pane was nearly black, because the game laid it over the water before it, too.
  - *Now:* what a room's water shows through a pane has the pane's tint, and the water before a pane lies over the pane.
  - Offline, with a pane drawn after the sea as the game does it (`--glass 0.933`): a fully black pane looks like a black wall in the same place, at most 1 of 255 apart. In 32 views without a pane no pixel differs.
  - Drawing, for a window that fills a quarter of the picture seen from under water: 0.2 to 0.3 ms, about 1 fps at 60. Drawing the glass's depth in the game comes on top, not measured.
  - Not in it: glass that the game draws with its older renderer (`MyTransparentModelRenderer`), the paler glass of other blocks behind a room's water, a second pane behind the first when water is between them,
    and bubbles in front of a pane, which are dimmed as if they were at the pane.
- 2026-12-28, **glass played in the game** (GTX 1050 Ti, 1440 × 900, High; no error of the plugin in the log). Scene `flooding` passes: through the door 0, 25, 46, 67, 93 m³, then dry again; all shaders shipped, none compiled.
  - Right in the pictures: a window behind the room's water is as dark below the water line as above it; no black panes from under water; no dark edges from outside; ten panes in a wall, and a transparent LCD.
  - fps with the fix, and without: over the water 58.7 and 59.8, under water 69.0 and 70.0, outside 66.2 and 67.6; before the wall of panes 85.6, 88.2, 87.9 and 87.9, 91.9, 88.6. So 1 to 2 fps, up to 4.
  - The shaded side of an open hold (fixed after the run before) is no longer nearly black, and runs into the sunlit water without a break.
  - Still wrong: **a cockpit's canopy is black under water** (the older renderer); **from under water in the closed room the window looks like clear glass** (the user): the pane is as bright as the wall
    beside it, (94, 163, 170) and (94, 159, 163), while the same room without water is about (22, 25, 34); dark olive shapes over the sky where water splashes up a window.
- 2026-12-28, **those three** (D23, D24). Built, checked offline; played the same day (below).
  - *Canopies* and other glass of the older renderer are in the map of glass, and the mod's invisible planes are not. Neither can be checked offline: they are the game's own drawing.
  - *The tint:* offline, in a room with 0.08 of the light outside (`--indoor 0.08 --exposure 5`), the dark side of a pane took what is seen through the window from under water from 159 down to 113 (green, of 255) before, now from
    136 to 70; the wall beside it went from 121 to 73. In a flooded room that is open to the sun little changes. In 24 views without flooding no pixel differs.
    It costs 0.4 to 0.6 ms with the eye under a room's water (1.5 to 2 fps at 60) and 0 to 0.3 ms above it (`--waterline 4 --glass 0.933`, GTX 1050 Ti).
  - *The olive shapes:* the game lays the blue of the sky's air over the picture after the sea, so what the room's water had behind it there was the black of space. It takes the air from our own map now, where the view
    leaves the room over the sea, or goes steeply up through its surface; flatter, that mirrors the water. Seen offline: the strip of sky in a window goes on behind the water in the same colour.
- 2026-12-28, **the tint, the canopies and the splashes played in the game** (GTX 1050 Ti, 1440 × 900, High; no error of the plugin in the log). Scene `flooding` passes: 0, 22, 42, 62, 89, 107 m³ through the
  door, dry again after, 203 m³ through the hole, level with the sea; no shader compiled. Whether it looks right is the user's to say.
  - *The first start failed*: Pulsar could not compile the plugin as committed (e5834d2). `GlassMap` called a virtual internal method of the game, which our build opened and Pulsar's does not. It calls it through a
    delegate now, and our build is as strict (`ClientPlugin.csproj`, [conventions](../conventions.md)).
  - *The tint stays under water.* A window with its dark side in, seen from under the room's water: 79 (green, of 255), 161 in the run before, 75 in the dry room. With its clear side in it stays clear: 187, 190 dry.
  - *A cockpit under water* is no longer black, near or far: its canopy is dark glass with the water over it. Ten windows show their dark side dark and their clear side clear; a transparent LCD is right.
  - *Water that splashes up a window* has no olive shapes over the sky, seen once and with the window's clear side in. With the dark side in, as when the fault was seen, no splash rose as far as the sky this time:
    that is still checked offline only.
  - fps with the fix, and without: over the room's water 57.9 and 59.9, from the sea outside 71.1 and 72.2 (six rounds each); before the wall of panes 87.3 and 89.0; under the room's water 69.0 and 66.8
    (two rounds, within the spread). So 1 to 2 fps.
  - Two faults seen, neither new, **fixed since, checked offline only**:
    - *Daylight on the ceiling of a full, dark room*, seen from under its water. The room stood level with the sea, and where a trough of the sea lay lower than the room's own surface, the sea's was drawn. No sea in
      any room now, whatever its water (`InRoom`, `SeaPlacePS`).
    - *A pale green slab on the room's water*, and the same glow before a dark pane, seen from above with the dark side in. The open sea takes light from three points up to 8 m beside a shaded one; for a room's water
      they found the sunlit window sill and drew its shape. From above, too, a room's water glows by the room's own share of the sun now.
    - Offline: two new views of a full room (`--waterline 4`) show both before and neither after; 24 views without flooding are the same to the pixel; the ship that floods, open to the sky, differs by at most 5 of 255.
- 2026-12-28, **a full, dark room played in the game** (GTX 1050 Ti, 1440 × 900, High; no error of the plugin in the log; Pulsar compiled the plugin). Scene `flooding` passes: 0, 26, 50, 71, 96 m³ through the door,
  dry again after, 209 m³ through the hole. Whether it looks right is the user's to say.
  - No daylight on the ceiling: from under the water it is dark and shows the room and its window above, with the window's dark side in and with its clear side in.
  - No pale slab on the room's water, and the sea behind the dark side of the window stays dark below the room's water line as above it.
  - A splash over the sky behind the dark side (a hole of three blocks for it, one was too small): blue with the sky's own light, no olive shapes.
  - fps with the glass fix, and without, dark side in, two rounds of 2 s: over the room's water 57.3 and 58.3, under it 66.3 and 68.5. So 1 to 2 fps, as before.
  - An older fault seen, not of rooms or glass, **fixed since, checked offline only**: *the sea's underside ended in a straight edge* 20 to 30 m off, eye 2 m under water, in the open sea too. `OceanQuadtree` leaves
    out what is past the horizon, and took the horizon over the lowest sea there can be (tide, swell, a ship's waves and a metre). A hand over that level it is a few metres off; the log says 6 patches of sea. Deeper it
    left out nothing, up to 700 patches around the planet. Now the underside goes on as far as one sees through water (`WaterOptics.Sight`, 400 m with the default water): 235 patches at any depth. Offline the
    eight views at the waterline are the same to the pixel, and 400 m or 5 km of sea make no difference.
- 2026-12-28, **two faults of a boat's window, from the user's own game** ("when i'm out of water, i can see the seabad. the underwater effect vanish"; "when looking the other side, the tint of the window is missing too").
  Built, checked offline, played in the game on 2026-12-29 (below).
  - *No water behind a window under the sea, seen from over the boat.* The sea is cut out in an open hold, and the pass that draws the water behind the glass ran only with the eye in the water or within a cell of a dry room;
    there it asked where the view starts, which is in the air. Now it also runs for an eye up to 50 m over the sea, only where rooms that reach under the sea are on the screen (`DryWater.OnScreen`), and the shader looks for the
    place where the view goes under the sea's level inside a hold; from there on it is as for an eye in the hold. All other pixels are left at once.
  - *No tint on a window seen through the sea's surface:* D23, above.
  - Offline, eight new views of an open boat with windows (`--waterline 6`, `--glass 0.933`): the sand behind the window is water, the same as with the eye in the hold, and a pane is as dark under the water line as over it.
    Without a pane, 50 older views do not differ in a pixel; two of the big ship that floods, from above, differ by at most 21 of 255 on 21 pixels: daylight gets darker with depth on its walls, too, as it did for an eye in the hold.
  - Cost offline (GTX 1050 Ti, 1440 × 900): 1.1 to 1.4 ms where the boat fills the screen (62 fps become 57 to 58), next to nothing when it is small, nothing without a boat.
  - **Tested in the game** 2026-12-29 (new scene `boatwindow`: an open steel hull with a 3 × 3 window at each end, its dark side out, over a seabed 11 m down): passes. From over the hold and over its rail there is water behind the glass
    up to the waterline (`over_wet` 1.0), like that seen from in the hold; from outside the pane is dark below the waterline, too (`tinted` 0.87 of the light without the tint: the water before the pane glows itself). The first
    two tries failed by the scene's own faults: the camera 200 m off, where no rooms are read, and a check above the waterline. The user, asked about both windows on their own boat: "looks good" (2026-12-29).
  - Cost in the game (GTX 1050 Ti, 1440 × 900, High, taking turns every second): the tint with its map of dark panes 61.3 → 60.4 fps from over the hold and 60.4 → 59.8 from outside. Everything that dry rooms do here, both fixes included, against a sea
    that stands in the hold: 64.5 → 60.4 and 65.4 → 59.8 fps. The water behind the window has no switch of its own, so its share of that is not known.
- 2026-12-28, **Ultra's foam** (fault from an earlier run). Built, checked offline, not played. Finer cells already made fewer flecks for each litre, and each fleck also counted for less: twice
  the same correction. Foam map at least half white, with cells of 0.5 m, of 0.375 m before, and after: 295, 167, 347 m² at 10 m/s; 66, 27, 63 m² at 6 m/s. High is as before.
- 2026-12-29, **the gap between the sea and a flooding room** (D25, reported by the user on stationary grids, where it shows most: the swell goes up and down past them and the room's level hardly follows). Built, checked offline,
  **not played in the game yet**.
  - Seen offline first, in two new sets of views: a room with a hole at the waterline whose water stands 0.35 m under the sea, level with it, 0.35 m over it and 1.5 m under it (`--waterline 7`), and water bursting in through such a
    hole (`--waterline 5 --high 1`). Before: a dark strip in the hole, a whole dark panel at 1.5 m, and a blue panel between the sea and the jet. After: none of them. From outside the sea sinks before the hole and runs in.
  - Still there: at the two sides of the hole a jet leaves the wall, and one sees a little of the sea's flat colour through that.
  - Cost offline (GTX 1050 Ti, 1440 × 900): with a level 0.2 ms with the hole in view from inside (70 fps become 69), 0.6 ms with foam on a drop of 1.5 m (70 become 67), nothing from outside. The first try cost 0.7 ms: 24 values
    were handed on from the vertices to each pixel, which now reads them itself (b13). The simulation's sea before the hole: 0.3 ms a step, 30 steps a second at most, so under 1 fps.
  - Without flooding nothing changes: 25 views of the sea, the waterline and dry rooms are the same to the pixel. A room that fills with no hole at the waterline (`--waterline 4`) differs on at most 15 pixels.
  - `python3 tools/fluid.py field` checks where the test room's hole is found, how large, which way it leads, and when it is joined.
- 2026-12-29, **the same hole in the game** (GTX 1050 Ti, 1440 × 900, High; the scenes `waterhole`, new, and `flooding`). Both pass: one hole known, the simulation shown in 19 of 24 readings, nothing switched itself off, no shader compiled.
  - From outside the sea sinks and runs in; in the middle of the hole it meets the jet. **But** the pictures show flat pale panels: at the hole's two sides during the burst, over all of the hole while the simulation hands over to the level, and
    a flat band under a sharp line once the water is calm. In a dark room under a bright sea they are far plainer than offline.
  - `flooding`: full level with the sea, the simulation shown in 15 of 17 readings, 50.6 fps at the window when full. It was 48.4 in the last run before this change and 57.3 on 2026-12-28; what took those is not known.
- 2026-12-29, **the hole's sides, the calming, and the sea before it** (the user on the pictures: "The sea outside still looks a little flat, no? Considering it's volumetric water"). Built, checked offline, **not played in the game yet**.
  - *Sides and calming, one cause:* the drawn sea ends where the room's cells begin, a quarter of a block at most into the wall, and a jet has left the hole's sides by then, so one saw that cut. Now each frame's surface (`K_ROOMBLEND`) fills
    the hole there up to the sea's height as it is drawn, and draws in from the sides over the next two metres until it is the jet. The same while the burst calms, whose level alone was flat.
    The room as one solid piece (`BurstRoom.Shut`) no longer takes in its hole, which is the sea's; the slope of a room's level starts where the wall ends, on the sill, not at the cells.
  - *The flat sea:* measured, 6 s after the hole is made, 2 m of water over its sill: the simulated sea stands 0.8 m lower at the wall's inner end, 0.2 m at its outer face, and is level again 2 m out. The drawing left out some
    centimetres only (now none: `CalmLow`, `CalmHigh`, `EdgeFade`, and the trough is as deep as the water runs in), so height was not what was missing but movement. Water that begins to run towards the hole now sheds flecks of
    foam (`SeaTorn`, in patches), which the simulated current carries in. They live 0.4 times as long as other foam, or they wander off over the still sea.
  - Cost offline: 0.09 ms a frame for the hole (0.07 → 0.16), and the foam 1.3 ms with the hole close before the eye, 0.6 to 0.8 ms from further away: 50 fps would become 47 and 48. The first try cost 2.1 to 2.7 ms: foam too thin to cover
    anything went through its whole pattern to be multiplied by 0. That is left out now, for ships' foam too (0.3 to 0.6 ms in these views); the pictures are the same to the pixel.
- 2026-12-29, **a ship that really floods and sinks** (the user: "Test with a grid really flooding, because watermod standard behaviour does not take in consideration the water flooding"). New scene `sinking`, played once in the game: passes.
  - The Water Mod gives a room lift only while it is airtight: one missing block and all of that lift is gone at once, however much water is in there. The test helper (`Flooder` in `tests/wms/helpers.cs`) gives the holed hold the mod's own lift
    back for the part that is not flooded yet, by the plugin's level. That is in the test only; the plugin moves nothing.
  - An 11 × 5 × 5 block ship of 306 t, bow hold and aft hold with a bulkhead between. Holed 0.2 m off the calm sea her bow hold fills in some 15 s and she goes down by the bow, from level to 43°. Holed aft as well she goes under and sinks at up to
    1.8 m/s. The simulation was shown in 24 of 29 readings, nothing switched itself off, no shader compiled.
  - From outside: the bow goes under, foam at the hole, along the waterline and where she disappears. **From inside, faults**: with the hold 71 to 84 % full a dry floor under a black ceiling though the eye was under water; and jagged teal pieces at the
    hole's edge, one of them a metre over it.
  - *Why the hold looked dry, three causes, all of a ship that goes down in its box* (`--waterline 5 --high 2 --sink 1` lets the same ship go down as she did in the game). The box never moved down: at the end the hold's lowest corner was 7.8 m under its
    floor. The strip of calm sea at the box's floor reached into the hold once she was half a metre lower, and filled it like the open sea: 51 m³/s came in where 31 m³/s went through the hole. And the underwater look asked the level, not the simulation,
    on which side the eye was.
  - *Fixed offline, **not played yet**:* what is in the room is never calmed or filled up (`OpenDistance`); a ship that floats gets a box deep enough to lean 35° in, 13 m at most (`BurstState.Floats`), and once her ceiling is under, the box goes down
    with her (`HullBox.Place`); and in the room the simulation floods, the eye is under water where the simulated surface says so (`FindBurst`, one lookup a pixel). Stations keep the box they had.
  - Now what is in the hold is what came through the hole. It is full after 12 s, by the level after 15: water goes through a hole that is wholly under water a quarter faster than the level reckons. Left so.
  - Cost offline for this ship: 1.65 → 2.32 ms for a step with its surface, 30 steps a second at most, from the deeper box: 50 fps would become about 49.
  - The teal pieces: the filled hole reaches half a metre past its edge at most, so it did not make the one that stood a metre over it. Whether they were part of the overfull hold is for the next run to show.
- 2026-12-29, **bigger holes** (the user: "And bigger holes? If the ship lose a big chunk of armor due to a explosion, for example?"). Built, checked offline, **not played in the game yet**.
  - *The water itself needed nothing:* `--waterline 5 --blast R` takes a bite out of the side of an open ship of 42 × 17 m. With 24 blocks gone 440 m³ come in during the first second (452 by hand), with 40 blocks 758 m³ (788). A wall of
    water crosses the floor and breaks on the far side. After 16 s the simulation holds 8 to 34 % more than the level says; in the game the burst has calmed down by then.
  - *What explosions broke, from reading the code* (`DryRooms`, checks "blast:" in `python3 tools/fluid.py field`):
    a ship that breaks in two: the game makes a new grid of the part that comes off, and its rooms were sea at once. It takes the old grid's rooms along now (`OnGridSplit`, `TakeParts`), and what is outside the part counts as sea, so it floods
    where it broke. From 20 blocks on.
    Blocks that are gone move the grid's middle, and more than 3 m of that was taken for a ship put somewhere else, whose rooms are sea at once. The height goes along with the middle now, and with a ship that sinks fast (`Afloat`).
    A second hit from another side while the first still rushes in changes the simulation's walls, and its water vanished in one frame. While the room is nearly empty it starts anew; later it calms down in its old walls in 2.5 s.
  - *A white line along a wide hole's edge:* a steep face of the sea under foam was drawn as a breaking wave, which is right for a bow and wrong where the sea runs into a hole. Left out there (`steepWater` in `WaterPS.hlsl`).
  - New scene `blast`: the ship of `sinking`, holed by two explosions of the game's own. Offline neither the game's split nor `Afloat` can be tried, only what they call.
- 2026-12-29, **`sinking` and `blast` in the game** (GTX 1050 Ti, 1440 × 900, High). Both pass, nothing switched itself off, no shader compiled.
  - `blast`: the first explosion took 46 of the ship's blocks and opened both holds (53 and 229 m² of holes). The sea rushed in over the broken edge, she went down by the bow with foam around her and was under water in some 10 s, wreckage behind her.
    A part that broke off was too small for rooms, and the second explosion found her 17 m down: a ship in two halves, and a second hit while it floods, are still to be played.
  - `sinking`: the bow hold fills and the eye goes under where the water is, as offline. The simulation was shown in 24 of 28 readings.
  - 37 to 55 fps while the sea bursts into a hold, 40 to 53 in `blast`.
  - *Faults seen in the hold, fixed offline, **not played yet**:*
    the full hold turned bright at once, as a full room became the sea, daylight and all. One with small holes only stays a room now while the eye is within 40 m (`FloodRoom.Full`, `Dim`), and keeps its own light.
    From under water the surface showed the sky though there was steel over it, as white patches with dark edges. Now it shows that sky as far as the room is open to it (`FloodRoom.Sky`), else a dark wall.
    At the very end the hold looked dry for a moment: the level that the burst calms down to was that of a reading half a second old, and in a ship that turns fast its highest corner stood over it. Full, that level lies over the ceiling now.
  - Cost offline: 0.01 to 0.09 ms a frame, less than half a frame per second.
  - Not found: a jagged teal piece over the hole while its upper edge goes under. It does not show offline.
- 2026-12-29, **both again, with those fixes** (same settings). `sinking` passes, `blast` fails by its own measuring.
  - Seen: the full bow hold keeps its dark water while the simulation runs, and the water's underside is dark, without the white patches. 34 to 57 fps while the sea bursts in.
  - *But the full hold looked dry as soon as the simulation had ended* (`fore_12` to `fore_14`). The box outlives the burst while its foam fades, and its constants still named the room as the simulated one, whose water was no longer bound:
    that reads 0, which is air (`FindBurst`). So for some seconds after every burst, in any room, an eye under the room's water saw none. This, and not the old level, was the dry moment at the end of the run before; the level over the ceiling
    stays, as a ship that turns can need it. Now the constants name no room once there is no such water (`HullFluid.BindView`).
  - *The teal piece:* water clings to the wall beside the hole as a film, and the bright hole stood refracted on it, ragged where film and wall are at the same depth. A burst's water shifts what is behind it less the thinner it is now, not at all at 0.
    That is what the pictures suggest; it has not been seen to go away in the game.
  - `blast`: 18 blocks gone, and the bulkhead with them, so both holds were one room of 1188 m³. She filled by the stern, stood up at 58° and sank. The test looked for two rooms, read 0 % and never set off the second explosion. It takes a
    joined room now, sets the second one off while she still fills, counts the parts that keep rooms, and in both scenes a full hold that looks dry is a fault (blue against red in the picture's lower half; it finds the wrong pictures of both runs).
  - These fixes were built and checked offline, and played in the run below.
- 2026-12-29, **both a fourth time** (same settings, 38 to 57 fps). `sinking` passes, `blast` fails by a false alarm of the new rule.
  - Seen in `sinking`: both full holds stay under water after the simulation has ended (`fore_12`, `fore_13`, `aft_13`), and the teal piece over the hole is gone (`fore_03`, `fore_06`).
  - Seen in `blast`: the second explosion came with her 31 % full, took 155 blocks and broke her in two; one part of 28 blocks kept its rooms, as meant. The rule for a dry-looking hold then looked at a place where no hold was left: it leaves that one out now.
  - *But foam and churned water were gone from one picture to the next (0.2 s) as she broke.* So wide a hole lets the level by hand up within a second; then the room is the sea's, and the simulation ended at that tick. The foam went too, as she sank faster than
    2 m/s, which counted as sailing off. Now the simulation runs on in the same box with the walls that are left (`BurstRoom.Wreck`): the sea runs in for 4 s, calms down in 2.5 s, and its foam fades after that. The sea's own surface shows it, as there is no room any more. Only level speed counts as sailing off.
    Offline, with most of the hull gone 4 s after the hole was made: stable, nothing in a wall, the gap full after 4 s (`--wreck 4`, 2860 m³).
  - Not found: seen up through the hold's churned water in the first seconds (`fore_01_burst_in`), bright plates show several times over, in torn layers. Taking what is behind for nearer than 60 m did not clearly change it offline, so that was left out.
  - The run-out was built and checked offline, and played in the run below.
- 2026-12-29, **`blast` a fifth time** (same settings, 40 to 53 fps): passes. 12 blocks went, then 161 with her a quarter full; she broke in two and sank.
  - Seen: the churned water, spray and foam stay as she breaks, and the sea closes over her. The user: a sinking ship does leave such foam, *but it should fade*.
  - The run-out ended after 2 s instead of 6.5: until the grid was read again (half a second) the level by hand was up and the calming had begun, which then went on. Now it goes back to the rushing water and stays there its 4 s.
  - The foam was one closed white sheet, cut off straight at the box's sides, and stayed so for 5 s after the water had calmed (its map fades with 7 s, but the pattern only opens under a half). Around a wreck it now fades out over the last 4 m to all sides,
    lets a little water through at its thickest, and opens into a web while the sea calms (`HullFluidCS.hlsl`, `K_FOAM`). Drawn offline (`--wreck 2 --view 9 --upto 15`): thick for 4 s after the hull is gone, a web after 6, traces after 12, gone after 16.
  - The scene goes on now until the foam is gone and fails when it is not.
- 2026-12-29, **`blast` a sixth time** (same settings, 38 to 56 fps): 12 blocks, then 161, she broke in two and sank. The run-out lasts its 6.5 s, and the foam fades: closed for 4 s, a web by the time the sea is calm, barely a trace 10 s after that (the share
  left at each picture: 0.90, 0.65, 0.47, 0.34, 0.25, 0.18, 0.13, 0.10, 0.07; the scene stops below 0.07, where it covers nothing).
  - One picture, 0.07 s after the hold was gone, has a **black octagon** of 276 x 280 pixels over the wreck; the next, 0.2 s later, has not. The game's glow makes that of a pixel that holds no number. None of the 405 pictures of all scenes kept has another.
  - Where it came from is **not found**: `fluid.py surface` counts such pixels now, and in 108 moments of a blast and a break-up, 66 of them with eight strong lamps around the wreck (an explosion is a lamp), there was none; the game's own explosion is not in those.
    What the sea, the water around the eye, the spray and the mirror put out is now held to numbers (`Whole` in `WaterPS.hlsl`), so none of ours can start it, nor pass one on that was there before. Two planted broken pixels stay two dark pixels; the picture is otherwise the same to the bit, at
    no cost that shows. If the game's explosion makes one beside our water, this does not help. Every scene fails now when a picture has a black patch.
  - The pale churned water under the foam still ended in a straight line at the box's sides: it thins out there like the foam. Played in the run below.
- 2026-12-29, **`blast` a seventh time and `waterhole` a second time** (High, 47 to 57 fps, 36 at the least as the big hole opens): both pass.
  - `blast`: 13 blocks, then 160, in two. No black patch, no straight edge in the foam or under it; the foam fades as in the run before (0.07 left at the last picture).
  - `waterhole`: the sea and the room's water meet in the hole, from outside and from inside, without panels at its sides, while it bursts and once it is calm; 0 to 183 m³ in 24 readings, the simulation shown in 19.
  - The flat band under a sharp line in front of the wall is the **wall's shadow**: with the sun of the test (0.3, 1, 0.2) and the wall's top 6.25 m over the grid's middle its edge falls on that line all along the picture.
  - In that shadow the foam is darker than the water and purple: see [known issues](../known-issues.md).
- 2026-12-29, **the sea closes over a ship** (step 7c, D26; the user, after watching both sinkings in view: "hmm, not bad", then "Yes, build it"). Built and checked offline; played below.
  - Offline (`tools/fluid.py surface --waterline 5 --plunge 1|2`, the ship of the scene `sinking` with a house and two crates on deck): by the bow, as she went down in the game, it runs from 1.8 to 23.8 s, and she is all under after 17.3 s;
    level, from 0.9 to 12.4 s, under after 4.3 s. The sea runs in over the deck from all sides, stands off the last dry part by up to 3.3 m and closes, 0.7 m high at the most. No water in her steel, no broken pixel.
  - Cost there: 3.4 ms a step, 25 steps a second, about 1.4 ms a frame at 60 fps, as much as beside a ship under way: about 5 fps of 60 on the GTX 1050 Ti, and only while she goes under.
  - `fluid.py field` checks when it runs: not for a low raft in waves, a ship that sails under or one that is down long since; and that it comes and goes softly. The burst's own pictures (`--wreck 1`) differ from those with the kernels
    from before no more than two runs of the same kernels do.
- 2026-12-29, **the closing sea in the game** (`filmsinking filmblast --watch`, in the user's view, no pictures; High, 1440x900). Both scenes pass, no error in the log. The look is the user's call, not given yet.
  - `filmsinking` (flooded, by the bow): the sea around all of her was simulated from 2.5 s after her deck began to go under (the room's burst calms first) until she was down.
  - fps: 58.9 to 60.1 while she floods and sinks (the game's own limit is 60), 55.8 in the 5 s of the explosion. The sinking box costs 1.7 to 1.9 ms a frame, about 6 fps of 60 where the graphics card is the limit; offline said 5.
  - *Fault 1, by the log, fixed below:* it stopped half way and began again 0.3 s later in a new box. While the second hold filled she sank slower than 0.3 m/s for 4 s: `Plunge` counts that as calm, and once it fades it cannot come back even
    if she falls again: the water starts anew from a flat sea.
  - *Fault 2, by the log, fixed below:* in `filmblast` it came too late to see. The wreck's run-out (`FollowWreck`, 4 s and 2.5 s of fading) goes first and does not ask `GivesWay`: the deck began to go under at 16:43:13.9, the box around
    her came at 16:43:20.8, about 2 s after all of her was 2.5 m down. What showed until then is the run-out's box, 36 x 18 x 22 m around the hold.
- 2026-12-29, **both faults of the closing sea** (the user: "Fix both"). Played twice in the game behind the other windows, filmed; the look is the user's call, not given yet.
  - *She nearly stops and sinks on:* `Plunge` counts her sinking while it runs, too, and takes back what had begun to fade. In `filmsinking` one box from start to end.
  - *After an explosion:* the box around her takes over the water of the burst (D26). Offline (`--blast 3.7 --wreck 2.5 --handover 2.6`) the pictures right before and after match, foam included; from a calm sea instead, the water jumps 2.5 m in one step.
    Particles go 4 m deep in a box that takes over: as good as all the way down, for 1.8 ms a step instead of 2.7.
  - *The first game run still had fault 2* (6.9 s in `blast`, 6.2 s in `filmblast`): the explosion breaks her in two, the hold was in one half and the sea closes over the other, and only the same grid's box took over. Now any ship that sinks right there does
    (`HullState.SinksBy`): 0.3 s and 0.1 s in the second run. `blast` and both films fail now when it takes longer than 2 s, when it never comes, or when it begins anew half way.
  - Cost of the box that took over: 0.9 ms a frame with cells of 0.75 m (`filmblast`), 3 ms with 0.5 m (`blast`), so 3 to 9 fps of 60, for some 8 s; the burst before it costs 3 ms. No fps without the film's recording were taken this time.
  - *Seen in the films, fixed below:* around a room that floods the foam ended in a straight line at the box's edge (`filmsinking`, as the bow goes under). A deep hole in the sea had an edge like teeth (`filmblast` of the first run); the second run did not show it.
- 2026-12-29, **straight foam edge and teeth** (the user: "Fix both edges"). Built and checked offline; played below.
  - *The straight edge:* offline with foam laid over all of the box's sea (`--sink 1 --map 1 --boil 6`), 0.41 of the last metre before the box's edge was white, up to a line; now 0.00, and the patch is ragged. Fading the flecks alone was not enough: 0.19, still a rectangle.
  - *The teeth:* a wreck's box went down with it and drew its own, lower sea into the real one, a pit with upright walls. It stays now, and slopes are limited. Offline across the rim (`--high 1 --blast 3.7 --wreck 2.5 --rim 1`) the jagged wall is a round slope.
  - An ordinary flooding room differs from the pictures of the old kernels no more than two runs of those do. No cost that shows in the steps' times.
  - *Not found: why the sea turned white there at all.* In `filmsinking` it shot out from the hole 12.9 s after the burst and covered the box within 0.25 s, heights and all; in `sinking`, at the same stage, it stayed calm. By the log and the pictures' times it was
    not the box around the ship (1.5 s later) nor the second hole (2 s later). Offline none of these made it happen: the hold read anew as she tilts, a second hole, the level's rise in a full room, steps up to a tick early or late, the ship drawn 1 m off for one
    step, 17 and 19 steps a second. One thing showed: at 17 to 19 steps a second, as while a film is recorded, the full hold is packed 15 to 17 % too tight (489 and 498 m³ in 426); at 30 it is 4 %. The films now write what the simulation is told at every tick
    (`tests/out/<scene>/frames/steps.csv`), for the next time.
- 2026-12-29, **both edges in the game** (`filmsinking filmblast`, High, filmed behind the other windows): both pass, no error in the log. The look is the user's call, not given yet.
  - `filmblast`: no teeth at the edge of the hole, and the foam over the wreck breaks up unevenly at its sides until it is gone. The box around her takes over at once.
  - `filmsinking`: no white rectangle. But the sea did not boil up this time, so **the thinned edge has not been put to the test in the game**: little foam lay before the hole. Nor has the fading of a box that goes down with its room: it stayed at the sea in both films.
  - The recorder (`steps.csv`) shows a calm run: steps of 0.05 s while the hold fills, no jump of the hull, and the burst begins to calm (13.2 s after it began) as the sea starts to close over her. That is what to compare the next boil with.
- 2026-12-29, **a ship of 200 m goes down** (the user: "test a really big ship sinking in game"; new scene `filmliner`, High, filmed behind the other windows). Passes, no error in the log. The look is the user's call, not given yet.
  - She is 200 x 20 x 17.5 m, 6700 t, with holds of 9400 and some 17000 m3 by the plugin's count and the test's. Holed over 75 m2 ahead, she is full there after some 30 s, goes under by the bow, stands at 46 degrees and is gone after 67 s; the test stops at 140 m.
  - *The boxes:* the first hold, 70 x 10 x 18 m, still gets its burst (103 x 22 x 39 cells of 0.75 m), the ship 220 x 11 x 39 cells of 1 m, 1.3 s after her deck begins to go under. No second box half way.
  - *Cost:* 2.4 to 3.3 ms a frame while she floods, 1.6 to 1.9 ms while she goes under: some 8 to 10 and 6 fps of 60, the last as for the ship of 27.5 m. 39 to 47 fps with the film's recording; none taken without.
  - *Seen (1), fixed below:* **the water draws back as the ship's box takes over.** The sea lay on some 40 m of her fore deck by then; 0.3 s later much of that is dry, and it runs in anew. It looks as if the box counts a deck that is under already as dry (D26: a pit).
  - *Seen (2), fixed below:* **white stains on dry deck** ahead of the water, some 10 m across, for about 3 s. They lie about where the calm sea would meet the deck.
  - *Seen (3), fixed below:* **hardly any foam as her stern goes under**, though it went down at 2.4 m/s; a real one would leave the sea boiling.
  - The small ship's scenes use the changed scripts, too (`Mid`, `Filmer`, `AT_SEA`): they compile, they were not played since.
- 2026-12-29, **the big ship's three faults** (the user: "fix all three"). Built and checked offline, then played (next entry). All three came up offline with that ship on her recorded way down (`--plunge 3 --late 0.85 --hz 17 --swell 1`: the game's swell, its late start and its 17 steps a second).
  - *The water drew back:* it was there, but drawn too low. A height with few particles behind it is lowered by up to 1.5 cells, as a breaking edge is no wall; with cells of 1 m that put a shallow sheet on her deck under the steel. A sheet on a deck stays on it now.
    Of 603 m² of deck under the calm sea at the start, 452 stayed covered before, 510 now, and that comes in over a quarter second. The rest is a film of centimetres right at the calm sea's line.
  - *The stains* were the sea coming through a dry deck: its height is averaged over 0.2 s, and the deck sinks away faster. It is drawn as low as the deck will be 0.35 s later now. Up to 76 m² before, 12 now, at the water's edge; 81 and 0 for the small ship going down level.
  - *No foam at her stern* had three causes. The foam map was 128 m wide and lies about her middle: her stern was outside. The box followed the speed of the grid's zero, at her stern, which swings round as she stands up: it ran some 25 m off, until her stern
    was at its edge. And her air boiled up from 9 m at the most, 4 s at her speed. The map covers the box now, the box follows her middle, and she boils from down to 24 m: white all round her stern, and for some 8 s more once she is gone. Foam as the last of her goes under: 1 m² before, 923 now; 8 s later none and 364.
  - *New to see:* foam lies over her sunk fore deck, too, and where the water from both sides meets over it, a crest of 0.65 m runs along the middle. The crest was there before, without foam.
  - *The small ship* (`--plunge 1|2`) and the takeover after an explosion look as before; her box ran off, too, but by less than 2 m (worked out). Cost: 0.05 ms a step around the large one, less than 1 fps; the simulation runs some 6 s longer for her.
  - Checks in `tools/fluid.py field` (270 now): the large ship's times, the depth of her boil, the box over her middle, the map over all of the box, and foam that stays in place as the map's texels grow. The last one failed at first: the old foam was dropped.
- 2026-12-29, **the three fixes played in the game** (the user: "Yes, run it"): `filmliner`, `filmsinking` and `filmblast` pass, no error in the log. Compared picture by picture with the films from before:
  - The large ship: the sea keeps its place at her fore deckhouse as her box takes over, with foam over the sunk deck; no white stains on dry deck; her stern goes under in a white sea, which is gone some 15 s later. The crest over her deck shows as a smooth white hump where the water runs together on the steep deck.
  - A torn white strip some way off after she is gone (73 s in the film) lies on a wave's crest and passes with it: by its look the sea's own crest foam, not the simulation's.
  - The small ship looks as before. The explosion does, too, as far as two runs can be compared: the wreck flies differently each time.
  - Not measured: the cost in the game. Dense foam before a hole did not come up again, so that edge stays checked offline only.
  - The user, shown the film before and after: "lgtm".
- 2026-12-29, **foam and bubbles from under water** (the user: "now see why foam isn't appearing underwater"). In `filmsinking` a white patch lies on the sea at 37 s; at 38.5 s, from just under it, nothing. Built and checked offline, **not played yet**.
  - *Why:* the sea's shader read the foam map only for an eye over the water, and took the sea's own crest foam times 0 from below. The bubbles (the map's second channel) were drawn as paler water from above only; the pass for the water around the eye did not read the map.
  - *The underside:* the same foam, lit through itself: half of the daylight over it (`FOAM_LETS`), less through heaps, and what the water under it scatters. Lamps over and under the water light it, too (`LocalLightsUnderside`). Its relief is on the other side and left out.
  - *In the water:* `BubblesOnWay` goes along the view in 2 to 8 steps through the upper 5 m over the map; the bubbles thin out by 1/e every 1.7 m, in clouds from the noise the light on the seabed uses. In a room's water they get that room's light. The sun's mask moved from t6 to t12 in that pass, as the foam map needs t6 there.
  - *Pictures* (`--plunge 1|2 --waterline 5`, views 12 to 15: a diver beside her, and looking up; with `--fog 0.5 --exposure 2.5` for the user's fog and the game's eye): lace on the underside and white clouds under it where the sea was a clean mirror. All views from above, at the waterline and out of a window are as before; the plain sea from 6 m down changed by 5 of 255 at most, its own crest foam.
  - *Cost* at 1440 x 900 with foam over half of the picture: 2 to 3 ms for the foam on the underside, as much as it costs from above, and 0.9 ms for the bubbles: some 10 fps of 60. Without foam in view 0.1 ms.
  - Not checked: a dark hold (the tool's is always lit), lamps on foam from below, and the bubbles that stream off a hull deeper than 5 m are not drawn.
- 2026-12-29, **foam and bubbles from under water, played in the game** (the user: "Yes, run it"): `filmsinking` and the new `filmdiver` (3 m under water beside her, looking up, until the foam is gone) pass, no error of the plugin in the log.
  - `filmsinking` against the film from before: at 38.5 and 40 s, where there was only blue, a white cloud hangs over her, and it fades as the camera sinks. From above both films look the same.
  - `filmdiver`: white water where the sea runs over her deck from 20 s on, a cloud of bubbles over her and before her side from 22 to 28 s, less until she is gone at 46 s.
  - *Faults seen:* the cloud hangs in upright curtains before her hull and has straight upright edges (25 to 27 s). The map is flat, and a spot of it is drawn straight down 5 m; whether the edge is the simulation's box was not looked at. Near the surface it has a fine grain of dots, from the steps' offset per pixel. The foam on the underside is pale and mostly behind the bubbles.
  - *Cost in the game* at 1440 x 900: as the camera goes down with her 217 frames in 5 s against 220 before the change, 233 against 241 after she is gone: 1 to 2 fps. The diver has 41 fps while she sinks, 50 with the foam that is left and 60 without; there is no film of it from before.
- 2026-12-29, **the bubbles under water drawn anew** (the user: "this underwater foam/bubbles are not cool"). Built and checked offline, **not played yet**.
  - *What was wrong:* the haze was the flat foam map drawn straight down (`BubblesOnWay`), so it had no shape of its own: curtains, straight edges, a grain of dots. The simulation has real bubbles all the time, each with a place in the water; nobody drew them from below.
  - *Now each of them is drawn* (`HullBubbles`, `HullBubblesVS/PS.hlsl`): `K_SPRAYLIST` with `SOURCE` 2 lists the living bubbles and the foam on the water after each step, only for an eye under water or less than 1 m over it. One in four becomes a soft puff of haze, a quarter of the picture a side; two in four a handful of single bubbles nearer than 9.5 m, at half size; one in four nothing. `WATER_BUBBLES` in `WaterPS.hlsl` lights the sum: sun, sky, lamps, then the water on the way to the eye. The haze is spread out again by how far each pixel sees, so that edges of blocks stay sharp.
  - *Light:* how much daylight the bubbles over one leave comes from the foam map, and the sun's shadow is looked up once for each bubble. Per pixel, a hull's shadow had a hard edge in the cloud. The water glows on the bubbles, too: without that a cloud in the shade was darker than the water behind it, like ink.
  - *Air streams off a ship that goes under* (`Vent` in `K_WHITEEMIT`): 3 % of all spots of 0.6 m on her let bubbles out in fits as long as she sinks. The spots stay where they are on her. They live 0.5 to 1.7 s, marked by a life over `VENT_LIFE`, and most are gone before the surface. For that the bubbles around a sinking ship live under the band of particles, too.
  - *The foam's underside:* thin foam lets twice as much light through as before, heaps about as much as before.
  - *In a room that runs full* a fifth of them, in the light of that room (`RoomSun`), as deep as under its own level. All of them hid the room behind a dark blue wall.
  - *Cost* at 1440 x 900 offline, the whole sea drawn, against the haze from before: -0.3 to +0.8 ms in nine of ten views of a diver, +1.4 ms in the thickest cloud (some 2 fps of the 41 the game had there), +0.5 ms in a room. Fewer are drawn where the cloud is thick, each for more; before that the thickest cost 9.6 ms. Not in it: listing them after each step.
  - *With the same simulated water drawn the same to the bit:* the plain sea, `--waterline` 1 to 3, and a sinking and a burst from above. From inside a bursting room at most 141 pixels differ. No broken pixels. The streams are in the simulation, so also in the sea seen from above: in the pictures of a sinking no foam of theirs is to be seen there. `python3 tools/fluid.py field` checks what is listed (15 checks more, 285 now).
  - Not checked: a dark hold, lamps on bubbles, and how the cloud moves: offline there are only single pictures.
- 2026-12-29, **the new bubbles played in the game** (the user: "Yes, run it"): `filmdiver` and `filmsinking` pass, no error of the plugin in the log. The look is up to the user.
  - `filmdiver`: a white cloud comes off her deck from 20 s on, spreads over her and beside her by 28 s with single bubbles in it near the eye, breaks up from 30 s and is nearly gone at 40 s. Thin streams rise off her sides all the while. The curtains, straight upright edges and dots of the run before are not there. In six pictures within 0.4 s nothing pops.
  - `filmsinking`: from above as before; from 38.5 s a white cloud over her with torn streams under it, which stays behind as the camera sinks.
  - *Cost in the game* at 1440 x 900, both films recorded the same way: the diver has 40 to 45 fps while she sinks, against 40 to 46 in the run before; 52 against 50 with the foam that is left, 60 without. No difference that shows.
  - *Seen:* the streams off her shaded side are brighter and bluer than the hull behind them and a little like balls of cotton; the cloud's right side ends in a soft, rather straight edge at 27 to 28 s, perhaps where the simulation's box ends (not looked into).
- 2026-12-29, **step 7d: splashes of small things** (the user: "now start the small splashes", "Don't forget the characters"). Built and checked offline, **not played yet**.
  - *Seen from above* (`python3 tools/fluid.py surface --splash 1`): a crown that tears into fingers, with mist; after half a second a thin jet out of the middle; a broken ring of foam that thins out over 3 to 6 s; rings of waves that run
    out. The first drops were too low and thin and the foam a flat white sheet, the second ones looked like dots: now they are small, many, and drawn out along their way.
  - *From under water* (`--waterline 1`): a column of bubbles down to 2 m for a person, 8 m for wreckage, that spreads and rises, with the foam's underside over it.
  - *Through the eyes of who fell*: at first next to nothing, as all of it was too near to be drawn. Now drops fly past, then a white cloud with single bubbles in it, most of it gone after 1.5 s.
  - *Without a splash* the sea is the same to the bit as before, in all seven usual views with a ship's shader and in two without. No broken pixels in any picture. In the pictures of splashes no ship is there and its constants are zero, as in the game.
  - *Cost* at 1440 x 900 offline, the sea's costlier shader over the whole screen (in the game only over the rectangle around a splash), from 60 fps: one splash 57, 24 at once 52, a rock right under the eye 55; with the eye in the bubbles 57. None: at most 1 fps,
    and nothing where no ship is near.
  - *Checks:* `python3 tools/fluid.py field` has seven more (when there is a splash and when not, more speed and size give more water, at most 24, on the swell and tide, the shaders count as the C# does).
  - *Not checked:* anything in the game: how it moves, whether the mod's puff is gone, meteors, bodies, other players; lamps on a splash; one beside a ship's water.
- 2026-12-29, **the small splashes played in the game** (scene `splash`, GTX 1050 Ti, 1440 × 900, High; no error of the plugin in the log). The scene failed, on one thing: the mod's puff showed too in two of the three films.
  - *From above* the rock, the person and the block of steel each throw up a crown with drops, then foam and a small jet. *From below* each has its foam on the surface and a column of bubbles.
  - *The mod's puff* came in the films from below and through the eyes, once each. The mod looks at a thing only every few ticks and makes its puff where the thing, or the sea over it, is by then; the plugin left it out only within
    3 m and the thing's width. That distance grows with the speed now, by half a second of the way.
  - *Through the eyes* the cloud was gone after about a quarter of a second: a person sinks some 8 m in the first second, and the bubbles before the eye ended 2 m under the splash's own depth. They follow 11 m down now, thinning out over the last 6.
  - *Cost:* 85 fps without a splash, 74 with 24 rocks at once.
  - *Both fixes* are checked offline only (174 shaders, the six checks, no broken pixels in the pictures through the eyes). Not played again yet; still open as well: a meteor, a body, another player, lamps, a ship's water beside it.
- 2026-12-29, **step 7e built, offline only** (D28; the user: "yes, build the big ship splash next"). Nothing of it has run in the game.
  - *What it looks like offline* (a ship of 27.5 x 12.5 m from 10 m, 14 m/s): spray goes up all along her waterline within a quarter of a second, stands over her deck after one, and is down again after about three. The sea rolls away from her, about 1 m high at some 6 m/s, a trough
    1.5 m deep follows as she bobs up, and foam in lace stays around her. Bow first it begins at the bow and runs aft. From under water a cloud of bubbles comes down her sides. The user has not judged it.
  - *Tried and dropped:* the simulation alone gave a thin line of foam and no splash, as its cells are 0.75 m; so the drops of the crown are made. Water running up her sides looked like white lumps; thinning it or a fixed limit did not help, the limit against the sea 4 m off did.
  - *A ship of 200 m* made 81 000 drops, of which 32 768 could be drawn, so her spray broke into separate puffs. With fewer and larger drops all fit (31 926) and the spray is whole.
  - *Cost* offline (GTX 1050 Ti, 1440 x 900, 25 steps a second), from 60 fps: 53 while the ship of 27 m falls in, about 49 with the one of 200 m; for some 11 s, then nothing.
  - *Checks:* `python3 tools/fluid.py field` has 19 more. One found that the time limit did not hold: it only began the wait for a calm ship. It ends the simulation now. A sinking ship (D26) differs from the last commit's by no more than two runs of the same code do. No broken pixels.
  - *Not checked:* anything in the game: whether her blocks are read in time, what the Water Mod does with a ship that falls that fast, small ships, a ship that falls while another is simulated, one that breaks as she hits.
- 2026-12-29, **step 7e, her wave runs on beyond the box, offline only** (D29; the user: "yes, add the rings first"). Nothing of it has run in the game.
  - *What it looks like offline:* on a calm sea low rings leave the ship of 27 m and run out past the box, level and bow first, without a seam. On the usual sea they are hard to tell from its own waves, from high up and from a boat: in the pictures side by side
    one sees them only in the difference. The user has not judged it.
  - *Measured* 7.8 m off her side: +0.5 m, a trough of -0.95 m, +0.8 m, -0.5 m, over some 5 s, running at 6.2 m/s (7.9 for the ship of 200 m).
  - *Checks:* `python3 tools/fluid.py field` has 10 more (`rings`): a known wave is written down by the game's kernel and asked for through the sea's own lookup at 6000 points. Height within 4 mm, slope within 0.02, nothing beyond 70 m, nothing for a ship that sinks. A sinking ship
    (D26) differs from the last commit's by no more than two runs of the same code do. No broken pixels.
  - *Cost* offline (GTX 1050 Ti, 1440 x 900): 1 to 2 fps from 60, on top of the splash's, for the same 11 s. Not measured for the ship of 200 m.
- 2026-12-30, **steps 7e and 7d played in the game** (scenes `shipfall` and `splash`, GTX 1050 Ti, 1440 × 900, High; no error of the plugin in the log). `shipfall` passed; `splash` failed on the mod's puff again. The user has the films of the ship and has not judged them yet.
  - *She falls in* level and bow first from 12 m: spray all along her waterline, over her deck within a second, down again after about three; then foam in lace that drifts off. From below a cloud of bubbles round her sides. The plugin saw each fall once, and the water was
    simulated 0.02 to 0.03 s later, 0.3 s before she touched. Her wave beyond the box cannot be told from the sea's own waves in these films.
  - *Cost:* 66 fps at rest, 61 in the first second of the fall down to 55 in the fifth.
  - *The cloud before a falling person's eyes* lasts 0.8 s now and thins out: that fix holds.
  - *The mod's puffs* were the tests' own doing, and not what the log above took them for. The mod makes them as well where something **leaves** the sea: at a person, and at each block of a ship that then moves at 5 m/s or more. The tests took both out of the water in no time and
    let go at once. They are held up in the air for 4 s first now. Nothing was wrong in the plugin; a ship that really shoots out of the sea keeps the mod's puffs at her blocks.
  - *Spray in the shade was almost black, with torn edges* on her side and at her bow: the sun's shadow was looked up once for a pixel, at the mean depth of all its drops, which lay now before and now behind the steel. It is looked up for each drop now, as for the bubbles, and a
    quarter of the light comes from 8 m beside it: a cloud hands light on. Not in a room that runs full.
  - *Blue clouds hung over the sea and on her side* for an eye close to the waterline: the bubbles under water, drawn over the whole picture. They show only where the view begins under water now, as the water around the eye does.
  - *Both* were seen offline too with new views (`surface --waterline 5 --plunge 4`, views 27 to 34), and are gone there. From under water the picture is the same pixel for pixel; small splashes in the sun too. No cost that can be measured. Not played again yet.
- 2026-12-30, **both played once more** (scenes `shipfall` and `splash`, the same settings; no error of the plugin in the log). Both passed. The user on the films: the only strange thing is the particles that fall from the ship before she touches the water (the mod's, below).
  - *Spray in the shade* is evenly lit, without black pieces, from outside and from near the water. *No blue clouds* over the sea or on her side for an eye at the waterline.
  - *Small splashes:* no puff of the mod's beside them in any of the three films; the cloud before the person's eyes lasts 0.8 s, as before.
  - *Under the falling ship* the mod's puffs and white specks still come, in mid-air: holding her 12 m up did not help. The mod looks at her blocks only while her middle is no further from the sea than her corners are from her middle (16 m here). Lifted beyond that in no
    time, they count as wet until she falls back into reach at more than 5 m/s. So it is still the test's doing: a ship that flies out of the sea by herself passes through that reach. The times fit: in reach after 0.73 s (level) and 1.21 s (bow first), first specks in the films at 0.80 to 0.83 s and 1.33 s.
    In play this ship would have to leave the sea bow up at more than some 55 m/s (4 m in the 4 ticks between two looks of the mod) and fall back, so the plugin does nothing about it. The test holds her 2.5 m over the calm sea first now, then lifts her, and fails when it counts a puff.
  - *Cost:* 70 fps at rest, 68 down to 64 while she falls in (66, and 61 down to 55, the first time; nothing was changed for that). 86 fps without a small splash, 77 with 24 rocks.
- 2026-12-30, **`shipfall` played a third time**, passed: nothing falls from her before she touches, in any of the four films; none of the mod's puffs. 73 fps at rest, 69 down to 65 while she falls in.
- 2026-12-30, **step 8 built** (the user: "You can do them", to the milestone's last step and to splashes at night). Not played yet.
  - *The presets* had their values since steps 5 to 7e: no ship's water on Low and Medium, simulated on High, finer on Ultra. Nothing changed.
  - *The probe is gone:* the setting `HullWaterProbe`, its made-up boat (now the prototype's own, `tools/fluidbox/TestBoat.cs`) and the scene `hullcost`. The limit for a step's cost went to `bowwave`, whose boat is real: 6.5 ms.
  - *The cost sweep* ends with High without the ship's spray and without her water.
  - *New scenes:* `presets` (the frame rate on each preset in turns, on the open sea and beside a boat under way; it fails when a preset has or lacks the ship's water against its values) and `splashnight` (things fall into the sea in the light of a boat's lamps at night, and
    where none shines).
- 2026-12-30, **step 8 and the splashes at night played in the game** (scenes `bowwave`, `presets`, `splashnight`; GTX 1050 Ti, 1440 × 900; all passed, no error of the plugin in the log).
  - *Cost of a step* with a real boat: 3.8 ms (limit 6.5). 61 fps with the ship's water, 76 without.
  - *Presets, by day beside the boat's lamps, the boat out of sight:* Low 95 fps, Medium 64, High 62, Ultra 60. *Beside her at 10 m/s:* Low 95, Medium 60, High 51, Ultra 38. The "open sea" of that scene was no such thing: its view lay in the range of the boat's lamps, and
    the sea took 7 ms for it on High, against 2.9 on 2026-12-28 without lamps. The scene switches the lamps off now and measures both. Low and Medium had no ship's water, High and Ultra had it; the cost sweep's two last rows leave out what they should.
  - *The first use of a preset* stands still for one to two seconds. Its shaders load in 8 to 200 ms each; the rest is most likely the graphics driver's. The scene takes the middle one of the turns now, not the mean.
  - *A ship taken for a falling one:* the log told of a boat that "falls into the sea at 44 m/s" while she sailed at 10. The height of the swell a tick ago, which the speed of a fall is measured by, was still that of the last ship, or of before a pause. So any ship newly found
    in a swell could get the water of a fall instead of her bow wave for some seconds. Now it is not known for a new ship. Built, not played; `presets` fails on it.
  - *Splashes by lamps,* three faults in the films, none of them seen by the test:
    1. **Dark bars** across the spray: the game projects the picture of the lamp's glass, and the glass of the big front light has bars. Spray and bubbles take it from a picture of 16 x 16 now: in a cloud the light goes to and fro, only the lamp's shape is left.
    2. **Black drops against the lamps:** spray was lit like a wall that faces the eye, so a lamp behind it gave it nothing. It sends light on now, as it does with the sun's. Bubbles likewise, which were black offline with a lamp from the side; they also get the light of lamps
       in the water, and lose what the water swallows on the way.
    3. **Foam like dirt** against the lamps: it hid the lit water and got little light itself, as the lamps stand low. The water's glow comes through it now.
  - *Offline* (`surface --splash 1 --lamp 1..4`, new: night and one spotlight with a glass of bars): all three seen before and gone after. By day 16 of 18 pictures are the same to the pixel, the other two within 2 of 255; no measurable cost.
  - `splashnight` looks for the splash over the horizon now, where the lamps' glitter on the waves is not: against the lamps the old film has 17 of 255 there, 40 are asked for.
- 2026-12-30, **`splashnight` played again**, passed: no bars in the spray from beside, it glows against the lamps, the foam there is no longer darker than the water, and the bubbles under a person and a rock show from below, where only foam was seen before. `adds` 166 from beside, 168 against
  the lamps (over the horizon; 17 before), 61 from below, 11 in the dark. No puff of the mod's, no error of the plugin in the log.
  - `presets` stopped at its first new step, by a mistake in the test: it handed the script that switches the lamps off a text for a yes or no. So the open sea without lamps, and the ship newly found in a swell, are still not measured. The offline check of the scripts looks at
    what the tests hand to them now, too; it finds this mistake.
- 2026-12-30, **`presets` played to its end**, passed, no error of the plugin in the log. In fps, from Low to Ultra: open sea 104, 82, 78, 76; the same view in the range of the boat's lamps 103, 71, 67, 62; beside her at 10 m/s without lamps 100, 79, 60, 40.
  The whole game ran faster than in the run before (Low 103 against 95 in the same view), so compare within a run. What it says: four lamps near take 11 fps of 78 on High by day, the ship's water about 19 of 79 there and nearly 40 on Ultra. The boat was newly found 11 times and
  never taken for one that falls. No standstill this time when a preset was used for the first time: the shaders had not changed since the last run. Seen in the pictures: on Low the boat's shadow on the sea is dark blue with a hard edge; made soft the same day ([how](sea-surface.md#the-same-on-low-2026-12-30)), and gone when `presets` was played again.
- 2026-12-30, **bubbles looked at from above** (new scene `fromabove`, asked for by the user; passed, no error of the plugin in the log): the same splash from under water and a moment later from 4.5 m over it, a person, a rock and a block of steel, and the boat at 10 m/s. Foam shows from both sides (from above it
  adds 101 to 115 of 255). The bubbles show from below only: step 6 draws them for an eye in the water, and from above the sea's shader makes the water paler where they are, flat on the surface. Under the boat's wake that is hardly missed; at a splash it is.
