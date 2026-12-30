# Testing and verification

Three layers: checks without the game, scenes that a script plays in the game, and the user's eye. The scenes show
that the sea is drawn, costs what it may and matches the mod's waves; whether it looks right only the user can say.

| | Command | Takes | Shows |
|---|---|---|---|
| Without the game | `python3 tests/run.py` | 5 s, 45 s after a shader change | Every shader permutation compiles, the plugin builds, the scripts of the game tests compile against the game, links in the docs lead somewhere, the prototype's still water stays still, a real ship's hull gets into the simulation where it lies and watertight rooms are dry up to the glass (`fluid.py field`), and a ship's waves and foam without the simulation have about its size, with none at rest (`fluid.py follow --light 1`) |
| In the game | `.venv/bin/python tests/run.py game [scene or group]` | 90 s for all scenes, and the start of the game | The plugin draws the sea in a test world made for it: cost, wave heights, log errors, pictures with it on and off |

## Tests in the game

Modelled on the MisterBot repo's tests. They need [SeMcp](https://github.com/lolimoddings/se-mcp), a Pulsar plugin that
runs C# inside the running game over HTTP on localhost, and Pillow (`uv venv .venv && uv pip install -p .venv pillow`).

1. `python3 tests/run.py doctor` says what is missing. It changes nothing.
2. `python3 tests/run.py setup`, with the game closed, adds this folder to Pulsar's plugins and switches it on. It keeps
   copies of the two files it changes (`*.before-wms`).
3. `.venv/bin/python tests/run.py game`: the scenes of the group `quick`. `list` shows all scenes, `game all` plays them.

- **It takes over the running game: ask first.** It never touches a world of the user's: while one is open it stops, or
  waits with `--wait MINUTES`. With no game running it starts one behind the other windows and closes it at the end.
- The test world (`watermodshader-tests`) is made anew for each run and never saved: the empty world, the Water Mod, an
  earth-like planet of 60 km with waves of 1 m and no tide. Two places are searched on it: open sea and a beach.
- Sound, frame rate and the plugin's settings are changed in memory only, and put back.
- Each scene leaves `tests/out/<scene>/`: `on.jpg`, `off.jpg` (the mod's own sea) and `result.json`.
- A scene fails when the renderer switched itself off, draws nothing, looks the same as with the plugin off, costs too
  much, is off the mod's waves by more than 10 mm, or the plugin writes a warning or an error to the log.
- A new scene is one entry in `tests/wms/scenes.py`.
- `hullshape` (M8 step 3) drives a boat round a circle, rolling and pitching, and counts the colours of the debug view
  `HullWater` at rest and in three moments of the turn. `python3 tools/fluid.py field` checks the same code without the
  game. Played 2026-12-27: passes, no red and no magenta in any picture.
- `bowwave` (M8 step 5) drives a boat at 10 m/s with `HullWater` on, the camera going along: a step of the simulation may cost 6.5 ms; nothing at rest; under way the
  water at the hull must change when the waves are switched off, by more than it does by itself in the same time. Reports the
  frame rate with and without and leaves pictures from the side, the bow, the stern and above. Played 2026-12-27: passes, with
  foam and spray (steps 6 and 7). Since then it waits 10 s for the foam to gather
  before its pictures, and fails when over 30 % of the foam at the bow is pure white; played the same day: passes.
- `lightwave` (contact step 3) is `bowwave` with `HullDetail` Light, where a step may cost 1.5 ms. Then the same boat with the light water and with the simulated one: pictures from the same five places (`..._light`, `..._simulated`),
  and the frame rates of both and of neither, in turns, and of the light water without its spray. Fails when the boat leaves her waterline. Played twice on 2026-12-30: the first time the boat hung too high for most of it (below); the second time all held but the check for a dark strip at the hull, which was wrong and is mended.
- `fastship` (contact step 3) makes the boat a real ship of the game's physics, 15 m/s fast: over 10 m/s the mod makes a wake by itself. It counts the mod's own sprites at her in every tick for five seconds, all and those that would show: none of them with
  light, simple or simulated water, some without ours. It fails, too, when she moves another way than her physics say: so she did in its first run (2026-12-30). Mended and played again the same day: passes. And pictures of each (`over_...`, `near_...`, `astern_...`, `border_...` just before the distance at which a ship loses her spray).
- `fleet` (contact step 3) sails four boats in one circle: one in the wake of the first, one on each side. With the ship's water off, at one ship and at all, simulated and light, it asks each boat which water she has (`Fleet`, `HullFluid`), and makes one of the mod's
  wake sprites at each: gone where we draw foam, as the mod made it at the other boats and 700 m away. Then pictures (`over_...`, `near_...`, `astern_...`) and the frame rate of each, three turns. It also makes such a sprite in every tick for five seconds, and counts the steps a second near, far off and out of view. Played twice on 2026-12-30: passes. From above most boats are over 60 m off, where light and simple are the same: it can't tell what those two cost apart.
- Until 2026-12-30 a boat under way in `bowwave`, `presets`, `openboat` and `fromabove` sailed round a flat circle of 300 m: up to 1.5 m too high on its far side, where the test boat is out of the water. Pictures from one place of the course compare well with each other; frame
  rates taken in turns over a minute do not say what a boat at her waterline costs. She follows the planet now.
- `boatwindow` (M8 step 7b) builds an open hull with a window at each end over a seabed 11 m down, off the test beach: water behind the window for an eye over the hold (`over_wet`, at least 0.8), the window's tint below
  the waterline from outside (`tinted`, the light against the same picture without it, at most 0.93), pictures from eight places, and the fps with and without the tint and dry rooms. Played 2026-12-29: passes.
- `shipshadow` hangs a ship with wings 9 m over 5, 8 and 14 m of water and over the deep sea, and lets it swim in 5 m: twice as it is, a second apart (`..._later`), once with a hard edge on the seabed (`..._hard`), and once without the shade in the water (`..._off`);
  then the same from under water (`diver`). There must be one shadow, not several shifted ones, with a soft edge on the seabed that has moved after a second; that is judged by eye. It fails when one of the two steps is not there. The fps with the soft edge and without take turns as in
  `boatwindow`. Played 2026-12-29: passes, and passed with the hard edge, too, when the first step ran the wrong shader: look at the pictures.
- `flooding` (M8 step 7b) opens the door of `dryroom`'s room under water: the water must come in bit by bit and drain once the door is shut;
  then a block is broken out and it must fill up to the sea. Played 2026-12-28 with the rising level: passes. Since then the simulation must show
  the water that comes in (`..._burst`): played the same day, it did, but the test failed on its own rule for "full", which now compares the room's level with the sea's; played again: passes. Without the game: `python3 tools/fluid.py field` (the
  volumes, the rates, the drawn cells, the burst's walls and box), `python3 tools/fluid.py surface --waterline 4` (pictures of a room filling) and `--waterline 5` (`--roof 1` with a deck and a window, `--until 36` for the cost as it fills, `--high 1` with the hole at the waterline, `--high 2` with a sill 2 m under it as in the scene `waterhole`, with it `--sink 1` lets the ship of the scene `sinking` go down as she did there and says each second how much water is in her hold and where that is in the box (no pictures; `--further S` goes on after it is full, `--rate 19` makes as few steps a second as the game at 43 fps, `--map 1` writes the foam from above to `tools/fluidbox/out/foam-*.pgm` twice a second and how much of it lies at the box's edge, `--boil S` lays foam over all of the box then), `--blast R` takes the blocks within R m of a point on her side away (2.6: 24 of them, 3.7: 40), `--wreck S` takes most of her hull away after S seconds and prints how the water goes on (`--rim 1`: looks across the edge of the hole it leaves); with `--handover S` the box of a ship that goes under takes that water over then (`--turned 1`: lying across, `--fresh 1`: from a calm sea instead, `--handover 99`: never, to compare) and it prints how much of the sea is missing and how far it moves at each step (with `--high 1 --view 9 --upto 15` pictures of what is left of her until the foam is gone; `--view N --upto M` draws those views only; `--sweep FROM:TO:N --frames 1 --pictures 0` looks at N moments between two times for pixels that hold no number), `--plunge 1` (by the bow) or `--plunge 2` (level) instead lets a ship go under the sea as in D26, `--fog F` (the setting `UnderwaterFog`) and `--exposure E` for views from under water as the game shows them; `--plunge 3` the ship of `filmliner` the way she went down in the game (as there: `--late 0.85 --hz 17 --swell 1`: the box comes so much later than the sea begins to close, steps a second, m of swell; it says how much of her deck is under the sea, how much is covered, and how much of that has no water: stains), `--still 1` with it draws the sea as it was before that, `--behind 1` draws as if the level had not reached the eye yet, `--calm 0.9 --calmlevel -0.15` as the burst calms down, `--profile 1` how far the sea sinks before the hole, `--kernels Z:FOLDER` with older kernels; water bursting
  into the hold of a big ship, with the volume beside the sum by hand and the cost) and `--waterline 7` (a hole at the waterline, the room's water lower than the sea, as high and higher).
- `waterhole` (M8 step 7b, D25) breaks a block of the same room right at the waterline and takes pictures from inside and from outside while the sea runs in and after that: the sea and the room's water must meet in the
  hole, without a dark strip or a flat blue panel between them. That is judged by eye; it fails when no water bursts in or the drawing knows of no hole. Played twice 2026-12-29: passes. The flat pale panels
  of the first run, at the hole's sides and then all over it, are gone in the second.
- `splash` (M8 step 7d) drops a rock, the player's character and a block of steel into the sea from 8 to 16 m, filmed from above (`above.mp4`), from 2.5 m under it (`below`), once through the character's eyes (`eyes`) and once with `Splashes`
  off (`before`: the mod's own puff). Then 24 rocks at once, with the frame rate before and with them. It fails when a thing makes no splash, when the mod's puff shows beside ours, when splashes are drawn although they are off, or when they
  switched themselves off. It needs ffmpeg. Played on 2026-12-29 and twice on 2026-12-30: it failed on the mod's puff the first two times. That came of the test itself, which took the person out of the sea in no time; they are held up in the air first now, and it passed. Without the game: `python3 tools/fluid.py field` (when there is one and how large), `python3 tools/fluid.py surface --splash 1` (`--waterline 1` from below).
- `splashnight` (M8 step 7d) drops the same things at night ahead of a boat with two lamps: filmed from beside (`beside.mp4`), against the lamps (`against`) and from under water (`below`), and two behind it, where no lamp shines (`dark`). `adds` is how much brighter the
  brightest points of the picture get where the splash is (0 to 255). It fails when that is under 8 from beside, under 40 against the lamps, when it is over a third of the first in the dark, and for what fails `splash`. How it looks is judged by eye: played on 2026-12-30 it
  passed, but its films showed three faults; played again the same day, they were gone. Offline: `python3 tools/fluid.py surface --splash 1 --lamp 1` (`2` against the eye, `3` from the eye's side, `4` in the water; `--waterline 1` from below).
- `fromabove` (M8) drops a person, a rock and a block of steel and shows each splash three times, 0.5 to 2.5 s old: from under water (`person_1_below.jpg`) and a moment later from close above (`person_1_above.jpg`), so that one can compare what is under the water with what shows of it. Then the boat at 10 m/s,
  behind her and beside her, from below and from above. It fails when a thing makes no splash or its foam does not show from above; the bubbles are for a person to judge.
- `shallowlow` looks at the opaque sea of Low off the beach and at a hovering ship's shadow over 5 and 8 m of water, with the shade in the water (`..._on`), without it (`..._off`) and with it again. It fails when that makes the rest of the sea darker, by more than 2 of 255.
- `presets` (M8 step 8) measures the frame rate and the sea's GPU time on Low, Medium, High and Ultra, in turns, on the open sea in the light of a boat's lamps and without them, and beside the boat at 10 m/s without them, with a picture of each. It fails when Low or Medium simulate the ship's water, or High or Ultra do not,
  and when the boat under way is taken for one that falls into the sea. About three minutes. Played on 2026-12-30, passed.
- `shipfall` (M8 step 7e) floats the ship of `sinking`, holds it just over the waves for 4 s (or the mod makes puffs for a ship that leaves the sea), lifts it 12 m and lets go: level and bow first, filmed from outside (`level.mp4`, `bowfirst`), from near the water (`near`) and from 5 m under it (`below`), then once more without
  pictures for the frame rate. It fails when the plugin sees no fall or more than one, when the water around her is simulated later than 0.3 s after that (she touches then), when the mod's puffs show, or when hull water switches itself off. How it looks is judged by eye. It needs
  ffmpeg. Played three times on 2026-12-30, passed. Without the game: `python3 tools/fluid.py field` (`falls:`, when it starts and ends; `rings`, her wave beyond the box) and `python3 tools/fluid.py surface --waterline 5 --plunge 4` (`--drop M`, `--tilt DEG`; `--plunge 5` a ship of 200 m; `--rings 0` without her wave beyond the box, `--ripples 0.2 --swell 0` on a calm sea, where it is easy to see; `--sweep FROM:TO:N` for a film).
- `sinking` (M8 step 7b) floats a ship of 11 × 5 × 5 blocks with two holds, breaks a block of the bow hold and, once that is full, one of the aft hold, with pictures from far, near and inside each time. A holed room has no lift in the Water Mod, however
  little water is in it, so the test gives it back for what is not flooded yet (`Flooder` in `tests/wms/helpers.cs`): she goes down as she fills. It fails when a hold does not fill, the simulation is not shown, or she does not go down. It
  switches world oxygen on (without it no room is airtight) and back. It also fails when a full hold looks dry from inside.
  Played four times 2026-12-29: passes, the last time with that rule, too. Since then (step 7c) it and `blast` also fail when the sea does not close over her in simulated water (`goes under` counts the readings), and `blast` and both films when the water around her comes later than 2 s after she begins to go under, never, or a second time (`boxes under her`, from the log). Played 2026-12-29: all four pass (`sinking` and `filmsinking` once, before the fix for ships that break in two; `blast` and `filmblast` with it).
- `blast` (M8 step 7b) is the same ship and the same test, but real explosions make the holes: one beside the bow hold, then a larger one amidships that may break her in two. Its report has the blocks that are gone and the parts that broke
  off. It fails when an explosion takes less than four blocks, too. `runs out` counts the readings in which
  the simulation goes on once she has no room any more, and `foam` follows the foam over her until it is gone: it fails when that does not fade. Played six times 2026-12-29: passes; the foam goes. One picture of
  the fifth run had a black patch, which was no fault then and is now, in every scene; the sixth has none.
- `filmliner` (group `film`) films a ship of 200 x 20 x 17.5 m that is holed over 12 blocks ahead, then aft, and goes down: from near where the sea meets her deck (rooms burst only for an eye within 60 m), and every 8 s from where all of her is seen. It fails when she does not go under, or not in simulated water in time. About 2.5 minutes. Played 2026-12-29: passes. Three faults seen in that film were fixed and did not show when it was played again the same day.
- `filmdiver` (group `film`, not in `all`) films the ship of `sinking` from 3 m under water, looking up at the foam until it is gone. Played twice 2026-12-29: passes.
- `filmsinking` and `filmblast` (group `film`, not in `all`) film the ship of `sinking` and of `blast` in one shot at the game's speed, `tests/out/<scene>/<scene>.mp4`, with what the simulation was told at every tick in `frames/steps.csv`: in the first the camera goes under water with her, in the second it stays
  above until her foam is gone. They need ffmpeg. With `--watch` nothing is recorded and the game
  opens in view, to look on. The camera is `Filmer` in `tests/wms/helpers.cs`. They fail only when she does not go down. Both
  played 2026-12-29 with `--watch`, for the user to look on; the second then stopped at 34 m depth, before the foam was gone (put right since). Recorded the same day: both pass.
- `reflections` looks low over the test beach: ground and trees in the sea's mirror, each view on every level of `Reflections`, without, and where
  it is found (red), and the frame rate on each: the levels take turns every
  second for a minute, as one view's frame rate wanders by more than they differ (`openboat` and `bowwave` measure the same). `openboat` takes two such views of the boat. Played 2026-12-28.
- `waterline` looks along the sea with the eyes at its level while the waves pass: no black pixels. Played
  2026-12-27: failed, fixed, passes. Since 2026-12-28 it also takes eight pictures from 4 to 13 cm under the surface: no dark strip at
  eye level (`just_under`, at least 0.8; pictures of the fault give 0.52 and 0.6). Played the same day: passes. The first six pictures are from
  over or under the water, as the sea stands at that moment. Six more from 5 cm over it look for a white line at eye level (`just_over`, at most 40 pixels;
  56 and 119 on pictures of the fault, up to 32 on others: glints and edges of clouds). Played the same day: passes.
- `dryroom` (M8 step 4) builds a watertight room with a window across the waterline (its clear side faces in, its dark one the sea; before 2026-12-28 the other way round, so older pictures from inside are darker) and looks at it with the debug view
  `Underwater`: nothing marked inside, the window marked only below the line, everything marked once the door is open.
  Played 2026-12-27: dry inside, see the milestone's log for the one check that had to be corrected.
- `bowwave` also makes two of the mod's own wake sprites, at the boat and 500 m away: only the first may be left out, and only
  while the ship's water is drawn. Its picture `over` looks down on the bow, like the user's photos. `water_time` is the time the ship's water goes
  through in a second of the game: it must be 0.9 to 1.1. `steps_a_second` goes by
  the boat's speed: about 25 at 10 m/s, fewer when the game is slow.
- `openboat` (M8 step 4) builds an open boat of small blocks, looks into it at rest and at 8.65 m/s, and sinks it: dry inside until its
  rail is under. `WMS_BOAT=<file>` plays it with a grid of your own instead (the XML of one `MyObjectBuilder_CubeGrid`),
  `WMS_SEA=3.3,4.45` says how high the sea stands in that grid (m), `WMS_SPEED` how fast it goes (negative: the other end ahead).
  Played 2026-12-27 with both: passes.
- **State (2026-12-27): all nine scenes played** on native Linux (GTX 1050 Ti, 1440 × 900, preset High): eight pass.
  The drawn waves are within 0.054 mm of the mod's. `noon` failed: the sea cost 7.4–7.8 ms and 6 are allowed (it passes since 2026-12-28, with 2.9 ms); that limit
  was a guess made before the first run, so it is for the user to say what the sea may cost. The others cost 2.6 ms
  (`high`) to 8.2 ms (`boat`), and `shore` 7.7–8.9 ms from its final places. With the shipped shaders the sea is there
  2.4 s after the scene begins, also on a start with new shaders (`sea_after_s`; 56 s and more before they shipped).

`.mcp.json` gives Claude Code the same two tools (`execute_code`, `take_screenshot`) as the server `se-mcp`; the user
approves it once. The key is read from SeMcp's own config each time (`tools/semcp_headers.py`). **Never print or commit
the key: it runs any code on this machine.**

## Before every commit (an agent can do these)

`python3 tests/run.py` does all of it, side by side. On their own:

1. `python tools/compile_shaders.py` from the repository root. It flattens includes like `ShaderSet` and compiles all
   permutations (150) with `d3dcompiler_47`; every line must say OK. It also writes the shaders that ship
   ([architecture](architecture.md#shaders-and-permutations)); a scene in the game fails when they do not fit. What has not changed since it last compiled is not
   compiled again (`build/shaders/compiled.txt`; delete it to compile all). It finds the game's `Content/Shaders` from `<Bin64>`
   in `Directory.Build.props.user` or from Steam, or takes the folder as an argument. On Linux it uses the game's own
   copy of the compiler, through the Wine of Steam's Proton and `tools/fluidbox` (`tools/fluid.py`).
2. `dotnet build WaterModShader.sln -c Release`: 0 errors.

## Numeric checks

For maths that can be tested away from the game, a throwaway harness in the scratch folder, not in `ClientPlugin/`
(Pulsar compiles everything there). Done so far:

- M2: the HLSL wave noise's C# mirror against a copy of the mod's `FastNoiseLite.cs`, radii 6–120 km, `WaveScale`
  0.5–10, timer 0 to 3.3e7: max error ≈ 2e-6 noise units.
- M5: the integer-arithmetic gradient against the original 64-entry table, all 64 entries, bit-identical.
- The sea's shaders as a whole, timed and drawn beside an older copy of them: `python3 tools/fluid.py surface`
  ([fluidbox README](../tools/fluidbox/README.md)). How the screen is cut for them: `python3 tools/fluid.py field`, "screen cut" and "a ship's water on
  the screen".
- M7: the ray–cone clip against brute-force sampling (20 000 rays), the falloff integral against numerical
  integration (2 000 cases), the piecewise glow against brute force (160 scenes).

## In game (the user)

Each milestone's plan lists the in-game check for every step, and its verification table (M7: section 16.8) lists the
scenes and what they should look like. Two checks apply to every change:

- With the new feature switched off, the sea looks exactly as before it.
- No `[WaterModShader]` errors in the log, including while toggling `Enabled`.

Open checks from earlier milestones are collected in
[known-issues.md](known-issues.md#not-yet-verified-in-game).

## Verification plan (section 7 of the old PLAN.md)

### Dev loop

`dotnet build`, then the game through Pulsar started with `-sources`, the repo added as a local source, and a test
world (Earth-like planet plus the Water Mod).

### Fixed camera set

Saved spectator positions for before and after screenshots: shoreline at noon, open sea at sunset, a cliff's shadow, a
boat at the waterline, 10 km altitude, orbit, underwater looking up, night with ship lights.

### Parity probe

The parity probe (M2) and a debug view for every intermediate buffer. `ParityProbe` on: every 5 s the log gives the
max height error of the GPU wave function against the mod's own, at 8×8 points around the camera. The bar from M2: the
GPU surface and the mod's `GetClosestSurfacePoint` agree within 1 cm, including with a very large `WaveTimer`.
Measured: noise ≤ 0.006 mm, against the live API ≤ 0.16 mm (M5).

### GPU tools

RenderDoc captures for debugging; the plugin's own GPU timing for costs (the game's GPU profiler block is compiled out
of release builds; see [performance.md](performance.md)).

### Settings matrix

Shader quality Low, Medium, High; HDR, HDR HQ, LDR; shadows off, low, high; FXAA on and off; MSAA (fallback check);
dynamic resolution scaling; 1080p, 1440p, 4K.

### Lifecycle

Load and unload worlds repeatedly; device reset (alt-tab, resolution change); a world without the mod; several water
planets; water added or removed with mod commands while playing.
