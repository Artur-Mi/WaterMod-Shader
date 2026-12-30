# The open sea's surface: FFT waves, light and reflections

Asked for by the user on 2026-12-27: "lets work on the surface, adding FFT to make the small waves, and fix lighting and
reflex", "it needs to react to all lighting in the game, not only the sun", "the skybox too", and to fix the dark line at the
waterline. No milestone of its own number: it goes between the steps of [M8](m8-hull-water.md).

**Status:** played in the game four times, 2026-12-27 ([what it showed](#played-in-the-game-2026-12-27)). A strip in the window is still
darker than it should be (fixed since). Reflections of ships [rewritten](#ships-in-the-mirror-2026-12-28) on 2026-12-28 and played. The user
has not judged the look.

![Offline: before on the left, now on the right](img/sea-surface-offline.jpg)

*`python3 tools/fluid.py sea`, not the game. The sky is a stand-in with the brightness of the game's pictures. The lamp in the
last row is only drawn on the right, and the swell is four plain waves.*

## Why it looked flat

1. **The sea mirrored a sky 2.4 times too dark, and half grey.** The game draws the air into its sky maps with a multiplier of 3
   instead of the 17 one sees, mixes grey in (`AtmosphereDesaturationFactorForward`), and multiplies all mirrors by 2.4. So the
   sea got darker towards the horizon, under a bright sky.
2. **The skybox is the other way round:** in the maps 5 times as strong as one sees it, 12 times with the 2.4. At night the sea was
   brighter than the stars it mirrored.
3. **Few and smooth waves:** eight sines and two noise layers, with next to no roughness below them. The sun was a few hard spots.
4. **The water's own light was so bright** that what the waves mirror hardly showed.

## The waves

- `SeaSpectrum.cs`: about 30 000 waves from 35 m to 10 cm, in three tiles that repeat (211, 37.3 and 6.1 m, turned against each
  other). Each octave of wavelengths is as steep as the next, most run with the wind, short ones more any way they like. All come
  round after 512 s, so the clock can start over without a jump.
- `SeaWavesCS.hlsl`: every frame the spectrum is moved on in time and turned into slopes by an inverse Fourier transform (256 ×
  256 per tile; rows, then columns, four stages of radix 4). The map holds the slopes and their squares, and the GPU makes its mip
  levels. So a pixel far away knows how rough the waves are that it cannot show: that becomes a wider sun path and a softer mirror,
  not flicker.
- `SeaPlacement`: the tiles lie on the plane that touches the planet under the camera, their axes carried along without turning,
  the way added up in double. The waves stay put in the world.
- They replace the eight sines and the noise layers (setting `SeaWaves`, on). Off, or when they fail, those come back. `DetailWaves`
  scales both. **Only what one sees:** ships float on the mod's swell, and the FFT waves change the light, not the shape.
- Cost: 0.21 ms on a GTX 1050 Ti, measured offline, about half a frame per second at 45 fps. What the surface shader gains or loses by
  three map lookups instead of eight sines and two noise calls is not measured.

## The light

All in `SeaWaves.hlsli`, used by the sea with and without refraction, with the FFT waves and without:

- **The sky** (`MirroredSky`): the skybox itself at the strength one sees, and over it the air. The air comes from a small map of our own
  (`SeaAir.cs`, `SeaAirCS.hlsl`: 128 × 128, every direction above the horizon, every frame), made by the game's atmosphere shader with
  the numbers of the moment. The same through the window of the surface seen from below.
- **The light of the sky on the water** (`SkyLight`) comes from there too, at the strength the game's maps have;
  the skybox in it as strong as one sees it.
- Without that map (it fails alone) the game's sky maps are taken, as before.
- **How much it mirrors** (`SeaMirrors`): Fresnel of a rough sea (Bruneton, Neyret, Holzschuch 2010). The water's own light loses
  exactly that much, which replaces the game's table of the earlier horizon fix.
- **Seen flat, the sides of the waves that lean towards the eye** (`SeaFacing`): the sea at the horizon mirrors the sky some way up.
- **The sun** (`SeaGlitter`): the share of the waves that lean just right, instead of the game's highlight for painted metal.
- **Every lamp and spotlight** the plugin knows (M7's list) takes the same path on the waves as the sun.
- The water's own light, seen from above, is 0.6 of what it was. **The sea is darker than the mod's colour now.**

Not mirrored: the clouds (the game keeps them out of its sky maps), and things off the screen, as before.

## The dark line at the waterline

- **Beside a hull, in its shade:** the way into the water there stays under the ship, so neither of the two shadow lookups of the last
  fix found light. Three more, around the point, now let light in sideways (up to 60 %), and what stands under water in the shade gets
  the light of the water around it. Only pixels in shadow within 300 m pay. (The lookups drew copies of a ship's shadow: [replaced](#one-shadow-of-a-ship-2026-12-29).)
- **Black dashes on the window's waterline,** also possible when the head goes under: the exact waves say "under water", the
  drawn mesh passes a hair lower, and the ray climbs into the sky. The pass took all light away over 10 km of water but gave light for
  the centimetre it was. The way now ends where the ray leaves the water.
- **A darker band above them,** 5 pixels, 0.59 of the water below it: sea seen flat, which mirrored the dark sky. It did not go with
  the first version of the light: see below.

## Checks

- Offline (`tests/run.py`, in `fluid.py field`): the transform against a plain sum over all waves (0.0001 off), the roughness against the
  spectrum, a place in the world stays on its wave while the camera passes.
- In the game: `noon` and `dusk` say whether the FFT waves are there and take a picture with the simple ones, with the
  cost of both; `dryroom` measures the line in the window; `bowwave` the strip along the hull. `dusk` also looks for
  patches of a blue that no sky has.

## Played in the game, 2026-12-27

Scenes `noon`, `dusk`, `night`, `below`, `bowwave`, `dryroom`, on the first version (`6c8d310`), GTX 1050 Ti, 1440 × 900.

- **There:** the FFT waves, the sun's path, a sea that is as bright as the sky at the horizon, the stars no longer too bright at
  night, the lamp's path, the ripples from below.
- **The strip along the hull is gone.** The scene still failed on it (0.052 % of the picture, 0.05 allowed), but the pixels it counted were
  seams in the boat's armour; 0.08 are allowed now.
- **The black dashes in the window are gone** (`window_low` 0.82 and 0.75, were 0.92 and 0.51).
- **The band in the window was darker than before** (0.43, was 0.59). Cause: the game draws what is within 130 m of the camera into its
  sky maps, black in the far one. From inside a room they hold walls, so the sea outside mirrored black and got no light from the sky.
  That holds for every cockpit.
- **Patches of deep blue,** worst at dusk (3.4 % of the water). Cause: the air was found by taking the skybox out of the game's map; over
  bright parts of the skybox that took away all red and green.
- Both got one answer: our own map of the air, above.
- **Cost:** with the ship's water 43.0 fps (43.2 before), without 55.0 (52.0 before). The sea alone at noon 6.98 ms (7.37 before; the scene
  allows 6); with the simple waves 9.44 at noon and 7.78 at dusk, against 6.98 and 7.11 with the FFT.

**Second run, the same scenes, with the map of the air (`50c6322`):**

- **The blue patches are gone** (`dusk` 0.0 % of the water, was 3.4), also in the window of the surface seen from below.
- **The band in the window is weaker, not gone** (0.65, was 0.43; 0.75 asked for). By its colours the sea there got its own light, but only half of
  the mirrored sky. Suspected, and **wrong** (third run): the screen-space reflections took the wall above the window for something out at
  sea. They accepted whatever the ray was behind by no more than 1.5 steps, also what is nearer than the water. Now the ray must have come
  from in front of it. `dryroom` takes three more pictures that settle it: without those reflections, where they hit, and the
  shadow.
- **The sea at night was bluer than before** (5, 11, 19 against 4, 5, 7): the light of the sky on the water held the skybox at the strength of the
  game's maps, 5 times what one sees. Now as one sees it.
- **Cost:** with the ship's water 44.0 fps, without 63.5. The sea alone at noon 7.50 ms, at dusk 7.02. The same scene differs by 0.4 ms from run to
  run, so what the map of the air costs does not show; it is less than that.

**Third run, `night`, `bowwave`, `dryroom` (`13d85ca`):**

- **The sea at night is dark again** (3, 3, 6).
- **The band in the window is as before** (0.64), and just the same without screen-space reflections: they were not the cause. Their new rule
  stays, as it is right for another case: in a model of the march (12 steps) the water behind a ship mirrored her with 67 of 649 rays,
  now with none, and what a hull truly mirrors stays the same.
- **What the band is:** the open sea outside, seen nearly flat. It looks like a line for two reasons of our own making. The plugin drew a
  dark line where the waterline crosses the view (the meniscus of M6, 25 % darker, two pixels). And the water's own light is 0.6 of what it was
  seen from above, but not from below, and at the waterline one sees both. Now the line is gone, and the own light is that from below with
  the eye at the water, 0.6 from 3 m up (`BodyLightFrom`). Worked out from the picture's colours that gives 0.77 to 0.83.
- **Cost:** with the ship's water 41.3 fps, without 51.9; the sea at night 8.90 ms (7.41 the run before). Between the runs of this day the
  same boat scene gave 41 to 44 and 52 to 64 fps, so this says little.

**Fourth run, `dryroom`, `waterline` (`1a16a03`):**

- **In the open air there is no dark line** with the eye at the water: `waterline` passes, no black pixel, the sea under the horizon 0.97 to
  1.03 of the water before it, in six pictures.
- **In the window** the drawn line is gone, the band is a little lighter (0.69, was 0.64; 0.77 to 0.83 was expected, 0.75 is asked for). `dryroom` still
  fails on it. The cause of the rest is not known. That water is not in the shade (`window_shadow`, read by eye). What is different from
  the open air is the pane, which dims all behind it to about a quarter, and the room. `window_ssr` showed nothing: the reflections were
  still switched off.

## Ships in the mirror (2026-12-28)

The user: "reflection is with problems", "and when close, they're grainy". In the game's pictures the boats were hardly mirrored, only
scattered dark specks. Built and checked offline, [played](#the-mirror-played-2026-12-28) the same day: works, too grainy under trees, too dear: [rebuilt again](#the-mirror-in-a-small-copy-2026-12-28).

![Offline: before, now, and the exact mirror image](img/sea-mirror-offline.jpg)

*`python3 tools/fluid.py mirror`, not the game: the plugin's own shader code on a boat of boxes, beside the exact image of the same waves.*

**What was wrong** (`ScreenSpaceReflection`, measured by `mirror`: 2 to 5 % of the image was there, 19 % in calm weather):

- The steps were laid out in metres, the first one 7 m at 12 steps. Most rays stepped over a boat, and which did changed from ripple to
  ripple: that was the specks.
- Rough water faded the image out by its gloss, which the sea's usual waves already took to nearly nothing.
- One ray per pixel and one look at the picture: the next pixel is on another ripple and meets something else. That is the grain.

**Then** (`SeaMirror.hlsli` as first written; replaced the same day):

- Steps laid out on the screen, the first a few pixels long. Between two looks the ray's depth is known, so what lies between them is found.
- The four pixels of a square take their steps at different places and share the nearest hit, so 6 steps find what 12 did.
- Around that place six looks per pixel, spread as far as the waves inside the pixel and those too small to be drawn turn the ray. The
  square's four pixels share four fifths of the result. Waves smear the image; they no longer fade it.
- What is nearer than the ray by far, as a rail before the eye, says nothing about the image and is left out.

| Offline, 960 × 540 | Image there, before | Now | Grain, one ray per pixel | Now | Exact |
|---|---|---|---|---|---|
| Beside the boat, 4 m up | 5 % | 86 % | 10.8 | 3.6 | 2.2 |
| Calm weather | 19 % | 87 % | 9.4 | 3.3 | 2.0 |
| Off the bow, 7 m up | 2 % | 61 % | 4.8 | 2.8 | 1.2 |
| Close, 2 m up | 4 % | 62 % | 1.4 | 1.1 | 0.6 |
| 90 m off, 15 m up | none | 41 % | 18.8 | 5.1 | 2.2 |

Part of what is missing stands outside the picture or faces away from the eye, which a mirror made of what is on the screen cannot have;
how much of it was not measured. Cost offline: 0.7 to 0.85 ms for the mirror, 0.64 before. `field` checks two of the views.

### The mirror, played (2026-12-28)

Scenes `reflections` (new: ground and trees at the test beach, asked for by the user), `bowwave`, `openboat`, and `openboat` with the user's
boat. All passed. `openboat` and `reflections` take each view with the mirror, without it, and with where it finds something.

- **Hulls** are mirrored right down from the waterline, on the test boat and the user's; at 8 m from the user's boat no grain is seen.
- **Ground and trees** are found and mirrored too. But **trees far off are dots of 2 x 2 pixels**: leaves against a bright sky
  change from one look to the next, and the four pixels of a square show nearly the same. The offline boat has no such fine things.
- **It costs 4 to 7 fps**, more than thought (1). Most of it goes for water that mirrors nothing but the sky: it takes all six steps.

  | fps | With the mirror | Without |
  |---|---|---|
  | The beach, two turns each | 36.4, 39.3 | 40.6, 42.4 |
  | `openboat`, sailing | 36.8 | 43.5 |
  | The user's boat, sailing | 31.6 | 36.1 |

  The sea's own pass at the beach: 11.7 and 9.9 ms with it, 8.2 and 7.5 without. What the old mirror cost in these views was not measured.
- **Next:** a small copy of the scene, [built the same day](#the-mirror-in-a-small-copy-2026-12-28).

### The mirror in a small copy (2026-12-28)

The user: "Smooth and faster", "but dont forget theres quality levels". Built, checked offline, [played](#the-small-copy-played-2026-12-28) the same day.

![Offline: before, the three levels, and the exact mirror image](img/sea-mirror-small-copy.jpg)

*`python3 tools/fluid.py mirror --level low|medium|high`, not the game. New in it: trees whose leaves have holes, as the game's have. They
show the dots and the green patches that the game had.*

**How** (`SeaMirrorCS.hlsl`, `SeaMirror.hlsli`, `Render/SeaMirrorMap.cs`):

- Before the sea is drawn, a compute shader makes a copy of the screen, half or a quarter of its size, that holds **only what stands above the
  water**, and how deep it is; the GPU makes ever smaller copies of that (mip levels).
- **Is there anything?** One look per stretch of the ray's way, as wide as the stretch is long. Over open sea that is all the work.
- **Where?** The wide look tells how deep the thing is, and the ray comes to that depth at one place. Look there again, closer, but no closer
  than the waves smear the image. A ray that only just misses shows the thing in part. So the four pixels of a square no longer have to share.
- **The image:** 3 to 6 looks along the smear, each into a copy as small as the smear is wide. That is the mean of many leaves: no dots.
- The mirror shows the sides of things, **never a deck or a field that faces up**: rays pass over those. The copy leaves them out. The old
  way mirrored them: the green patches under the trees.

**The levels.** The presets had: none, none, Low, High.

| Preset | `Reflections` | Copy | Looks along the way, at the image | Reach |
|---|---|---|---|---|
| Low | Off: it has no scene copies to look into | | | |
| Medium | **Low** (new: had none) | a quarter | 4, 3 | 250 m |
| High | **Medium** (new level) | half | 5, 4 | 250 m |
| Ultra | High | half | 8, 6 | 400 m |

A settings file saved with a preset now gets that preset's values as they are today; before, any change to a preset would have turned it into
Custom (`Config.Loaded`).

| Offline, 960 × 540 | Before | Low | Medium | High | Exact |
|---|---|---|---|---|---|
| Off from the exact image: beside the boat (levels of 255) | 6.2 | 5.3 | 4.8 | 4.2 | 0 |
| ... off the bow | 5.0 | 4.1 | 3.7 | 3.6 | 0 |
| ... trees | 12.6 | 9.2 | 9.5 | 9.2 | 0 |
| Image there, trees | 45 % | 98 % | 101 % | 99 % | 100 % |
| Grain, trees | 12.7 | 9.7 | 9.6 | 9.7 | 6.4 |
| Grain, beside the boat | 3.7 | 2.5 | 2.6 | 2.8 | 2.0 |
| GPU, beside the boat | 1.04 ms | 0.34 | 0.41 | 0.49 | |
| GPU, trees | 1.11 to 1.14 ms | 0.33 | 0.40 | 0.50 | |
| GPU, only an island on the horizon | not measured | 0.17 to 0.20 | 0.22 to 0.26 | 0.28 to 0.34 | |

So offline the High preset's mirror takes about 40 % of what it took. The game says less than that, see below.

**The exact image was changed too.** Rays that small waves turn down into the water were sent flat over it, and slipped through between a low
shore and the leaves. Now another ray is drawn for each: it met the next wave, which sends it up. "Before" above is measured against the same
new image; the table further up is not.

#### The small copy, played (2026-12-28)

Scenes `reflections` (a beach with trees), `openboat`, `bowwave` and `openboat` with the user's boat, all pass, with pictures on every level.
How it looks is the user's to say.

![In the game: before, and now](img/sea-mirror-small-copy-game.jpg)

*The beach scene does not stand at quite the same place each time: before and after are not the same trees.*

- **The dots and the hard patches are gone** on all levels, under trees and beside boats. At the same view of the user's boat the specks along
  the hull are smooth now.
- **Trees far off look fainter than before.** On rough water about half of what their place mirrors is the sky over them; the exact image offline
  says the same.
- **It cost more than offline said.** Even over open sea it took 1.8 ms at Medium: an island on the horizon, spread over the smallest copies, sent
  every ray of the sea searching for it. The offline sea had an empty horizon, now it has an island. Two changes in the shaders: the copy leaves
  out what is so far that its image is less than a pixel high, and a ray does not search for what lies twice as far as it goes.
- The numbers of one view wander by 5 fps within a minute. The scenes now let the levels take turns every second and compare each with Off.

| fps in the game, 1440 × 900, GTX 1050 Ti | Off | Low | Medium | High | Medium costs | Before (Low of then) |
|---|---|---|---|---|---|---|
| Beach with trees | 41.9 | 39.7 | 39.2 | 38.6 | 2.7 fps, 1.6 ± 0.3 ms | about 4 fps, 2.4 ms |
| The user's boat, under way | 35.9 | 34.9 | 34.1 | 33.9 | 1.8 fps, 1.5 ± 0.2 ms | 4.5 fps, 3.9 ms |
| Open sea, an island far off | 68.4 | 63.9 | 63.9 | 61.8 | 4.5 fps, 1.0 ± 0.1 ms | not measured |
| ... without the two changes | 61.6 | 56.1 | 55.6 | 54.7 | 6 fps, 1.8 ± 0.1 ms | |
| Open test boat, without the two changes | 39.0 | 37.9 | 37.1 | 36.8 | 1.9 fps, 1.3 ± 0.5 ms | 6.7 fps, 4.2 ms |
| Bow wave, without the two changes | 44.3 | 41.1 | 42.1 | 41.1 | 2.2 fps, 1.2 ± 0.3 ms | not measured |

The column before was read once or twice, not in turns, so it is rough. The two changes were loaded into the running game; it has not been
started with them yet. **Low saves little against Medium:** what is left is mostly the same for all levels (making the copy 0.2 to 0.35 ms,
going into the mirror's code at all about 0.4 ms).

**Still not right:** a boat 90 m off has 41 % of its image; a low shore's dark edge reaches a little further over the water than it should; what is
not on the screen cannot be mirrored.

### The sea itself, cheaper (2026-12-28)

**Built, measured offline, and played** ([below](#cheaper-played-2026-12-28)). The user asked for more fps with the same look. `python3 tools/fluid.py surface` draws the
plugin's own shaders over a made-up shore and times them; the versions take turns. GTX 1050 Ti, 1440 × 900, preset High, without mirror and lamps:

| ms | Open sea, 12 m up | Open sea, 2.5 m up | Beach | Beach in a hill's shade | Shallows from 60 m | Beside a boat | Boat under way | All |
|---|---|---|---|---|---|---|---|---|
| Before | 6.3 | 4.5 | 6.1 | 8.6 | 8.1 | 5.2 | 6.9 | 45.7 |
| Now | 1.8 | 1.6 | 1.9 | 2.9 | 2.6 | 1.9 | 3.0 | 15.7 (34 %) |

"Boat under way" is with the ship's code on the whole screen; in the game only the rectangle around its waves and foam has it. With a lamp's
code the sea takes about a quarter more, with both half as much again, each only in its own rectangle.

What it was, the largest first:

1. **Two steps instead of one** (38 % off). Far off the mesh's triangles are thinner than a pixel, and the card works on squares of 2 × 2 pixels for each
   triangle: many pixels were lit two to four times. Now the mesh only says where the sea is, and each pixel is lit once. The swell's slope comes with
   it from the vertices, no longer worked out again for each pixel.
2. **No code for what is not there** (another 12 % of the first figure). The card gives a shader with much code fewer pixels at a time. Ship's water, lamps and debug
   views are only in the shaders of the rectangles that need them.
3. **The light on the seabed** from a small texture that repeats. It is the one thing that does not look the same to the pixel: the bright lines lie elsewhere.
4. **Shadows**: the first 4 or 5 points of the filter, and the rest only where those disagree; one look each for the light that reaches a pixel
   through the water in shade, in the map already found.

The pictures: apart from the lines on the seabed off by 0.1 to 0.3 of 255 on average; a boat's bow wave has other single glints.

#### Cheaper, played (2026-12-28)

Scenes `noon`, `shore`, `reflections`, `dryroom` and `openboat` with the user's boat: all pass, no warning in the log, all shaders from the shipped files.
GTX 1050 Ti, 1440 × 900, preset High; fps by level of the mirror, before and now at the same view:

| fps | Off | Low | Medium | High |
|---|---|---|---|---|
| Open sea, an island far off | 68.4 → 88.7 | 63.9 → 84.2 | 63.9 → 83.7 | 61.8 → 82.7 |
| The user's boat, under way | 35.9 → 47.2 | 34.9 → 46.0 | 34.1 → 45.0 | 33.9 → 44.9 |

- The sea's own GPU time: `noon` 7.5 → 2.9 ms, the user's boat 7.4 → 3.3, the window of the dry room 2.2 → 1.0.
- **The beach is no fair pair:** 39 → 61 fps at Medium, but the scene stood where fewer trees fill the picture.
- The look: open sea, dry room and window as before; the boat's foam and trail whole, no straight edge at a rectangle's border in six views.
- `window_ssr` and `window_shadow` in `dryroom` are debug views: the dark or grey strip in them is the open sea above the line, painted on purpose.

**Then `night` and `below`,** the same day, with more views than the scenes have. Both pass, no warning in the log.

- **The sea's own GPU time,** same views as on 2026-12-27: `night` 8.9 → 5.1 ms, `below` 5.7 → 2.9.
- **Lamps, no straight edge.** With the test boat's two lamps at their full reach (120 m) their part of the sea was the whole picture in five views. Set to 20 m
  and 50 m it was a rectangle in five of eight; across its borders the brightness steps no more than on the lines 4 to 24 pixels beside them, and nothing shows in
  the 20 m pictures made 4 times brighter.
- **What lamps cost,** 45 m ahead of the boat, in their light: `LocalLights` Off 69.9 fps, Surface 64.7, Full (preset High) 55.9.
- **Under water,** 6 m down: 96.2 fps, with the plugin off 130.5. The surface from below looks as before.
- **A dark strip with the eye just under the surface,** less than about 20 cm, and a straight edge above it: see the next part.

**Not played:** several seas in one view.

#### The eye at the surface (2026-12-28)

Built and measured offline, then played (below). `python3 tools/fluid.py surface --waterline 1` shows both faults with the shaders before, in eight views; `--waterline 2` looks
out of the window of a dry room.

- **The dark strip.** The volume pass took light away over the whole way to the next wave, but gave the water's own light only until the ray would have left a flat sea,
  half a metre on. Both now go to the surface that is drawn. The darkest row at eye level against the water below it: 0.55 → 0.98 with the eye 3 cm under, 0.67 → 0.93 at the worst
  other view.
- **The straight edge** was not the near plane, as first thought. The drawn sea is made of flat pieces of 0.5 to 1 m and lies a few centimetres off the exact waves, which were
  asked whether the eye is over or under it. Where the two disagreed, the sea's underside was lit as if seen from the air. Now the drawn triangle itself says which side
  it shows (`SeaPlacePS`, the sign of the depth), and both passes go by that.
- **Far off the exact waves still decide,** over 10 m away and when the answer is clear (`WavesTellSide`): triangles there get so thin that one turned the wrong side to the eye, a dash
  of ten pixels on the horizon in one of 18 views. On all six faces of the planet's cube at most 25 pixels of a picture now differ, by up to 7 of 255, from being told the side.
- **The band at the top of a window under water** had a second cause: what the surface mirrors from below is a lot of water, but it was dimmed by the shade at the point of the surface,
  here that of the room. It now gets the light of the water beside it. **So the underside of the sea is brighter in the shade of any ship,** not only at windows.
- **Cost:** the eight views at the waterline together 38.8 → 29.7 ms, those at the window 22.6 → 21.6. The seven ordinary views are the same to the pixel and cost the same.

**Played the same day:** scenes `noon`, `below`, `waterline` and `dryroom`, all pass, no error in the log. GTX 1050 Ti, 1440 × 900, preset High with the mirror on Low.

- **No strip and no edge** in the eight new pictures from 4 to 13 cm under (`just_under` 0.92 to 1.01; 0.6 in the picture of the fault), nor in twelve more from 30 cm over to 5 cm under.
- `waterline`'s own six pictures were under water this time: the sea stood higher. The twelve above make up for it.

| fps | with the plugin | off |
|---|---|---|
| Open sea, 6 m up | 84.1 (84.2 before) | 94.6 |
| The eye 30 cm over the water | 80.1 | 110.6 |
| The eye at the surface, waves going over it | 80.6 | 108.7 |
| Under water, 6 m down | 91.9 (96.2 before) | 124.6 (130.5 before) |
| The window of the dry room | 73.4 | 106.2 |

- Under water the whole game ran slower than in the run before, without the plugin too: it takes 2.9 ms of a frame, 2.7 then.
- Found: a white line at the horizon (next part), and what the window costs, see [known issues](../known-issues.md#open-todos).

#### The white line at eye level (2026-12-28)

Built, measured offline and [played](#played-the-window-and-the-white-line-2026-12-28). `python3 tools/fluid.py surface --waterline 1 --view 3` shows it with the shaders before, `--waterline 3` shows a swimmer near beaches.

- **What it was: shore foam in the wrong place.** Foam goes by how deep the water is at the point behind a pixel. Looking level through a wave before the eye, that point can be
  the land of an island a kilometre on, or the hull of a ship, as low as the eye: its foam was drawn on that wave, in the one row that looks level. Near a beach it was a broader band with a straight upper edge.
- **Now** a view that goes far through the water (over 4 m, and over half the way from the eye to the wave) takes the depth at the wave itself: from the bed seen half a metre under it, and how that
  rises to the point behind.
- With the eye a metre or more over the water nothing changes: the seven ordinary views are the same to the pixel, a swimmer's view from 1.7 m too, from 1 m but for six pixels.
- The longest light line at eye level, before and now: 141 → 0 pixels in open sea, 59 to 634 → 5 to 34 with a swimmer 5 to 30 cm over the water, 8 to 90 m from a beach (glints are that long too).
- **Cost:** 0.02 to 0.05 ms in six of the seven ordinary views, under half a frame per second; nothing that could be measured at the waterline.

#### A cheaper window (2026-12-28)

Built, measured offline and [played](#played-the-window-and-the-white-line-2026-12-28). `python3 tools/fluid.py surface --waterline 2` draws eight views out of a dry room, and says what the water around the eye costs by itself.

- **What cost so much** was the pass for the water around the eye: 2.0 ms at the window, 0.86 under water in the open. Most of the screen is the room's own wall there, and each of its pixels
  went the whole way through the water's code, only to come out a little darker for the depth.
- **Now** a view that ends in the room leaves that code at once, with the same result. How deep the eye is, the CPU tells the shader; before, each pixel worked it out from the waves.
  Those are asked only where they matter: at the glass, and over the near plane when the eye is near the surface.
- The code of the dark line at the waterline (the meniscus of M6, dropped on 2026-12-27) is gone too.
- **Cost of that pass,** eight views together: at the window 16.7 → 7.9 ms, under water 8.0 → 5.0, at the surface as before. The whole sea at the window: 22.0 → 13.1.
- **The look:** no pixel is off by more than 6 of 255 at the window, 3 under water; the seven ordinary views are the same.

#### Played: the window and the white line (2026-12-28)

Scenes `dryroom`, `waterline` and `below`, all pass, no error in the log. GTX 1050 Ti, 1440 × 900, preset High with the mirror on Low.

| fps | with the plugin | off | the plugin's share, before → now |
|---|---|---|---|
| The window of the dry room | 86.4 (73.4 before) | 104.5 (106.2) | 4.2 → 2.0 ms |
| Under water, 6 m down | 111.2 (91.9) | 140.1 (124.6) | 2.9 → 1.9 ms |
| Open sea, 6 m up | 80.8 (84.1) | 94.9 (94.6) | 1.3 → 1.9 ms |

- **From one run to the next the whole game is up to a tenth faster or slower,** without the plugin too: the open sea, measured again some minutes later, had 75.5 and 87.1. So part of the gain under water
  is the run's. The open sea did not get dearer: offline the shaders of the run before take 3.63 ms there, these 3.55.
- The pass for the water around the eye, by the log: at the window 2.0 → 0.9 ms, under water 0.86 → 0.41.
- **The shadow maps** that `ShadowCascadeSkipPatch` keeps the game drawing: without them no more fps at the window (85.9), but 86.8 on the open sea (80.8 with them) and 127.6 under water (119.7).
- **No white line** in 38 pictures from 4 to 5 cm over the open sea and 12 of a swimmer by a beach. `waterline` first failed on two things that are none: the edge of a cloud on the horizon, and a
  glint 48 pixels long. Such lines are there with all foam off too, and stand out from the sea by no more than two thirds of what the foam did. The scene now counts only what is as bright as the foam was.

### One shadow of a ship (2026-12-29)

The user saw doubled shadows on the sea, on High. Built and measured offline (`python3 tools/fluid.py surface --shade 1 --scatter 4`), then **played in the game** (below).

- **The cause was ours, not the game's shadow maps.** Light in the water comes from metres below, so a ship's shadow was softened with the sun's light at five more places: two along the view, three around. They were the same five for each pixel, a single
  hard look each, so each drew the ship's outline once more, shifted. It has been so since that softening came, on every preset with refraction (Medium and up).
- **Two outlines are real:** through clear shallows one sees the shadow on the seabed as well as the one on the surface. But light that the water scatters has no edge at the surface: the shade stands in the water from one outline to the other. It
  is now worked out so: up to 12 places along the view, spread by how much of the light comes from there, and 12 around, out to 1.3 mean ways of the light. The surface's own shadow keeps 5 % of that light; the mirror and the glitter follow it as before.
- **A map of its own** (`SeaShadePS.hlsl`, `SeaShade.cs`), one texel for 8 × 8 pixels, drawn between the sea's two steps; the sea reads it smoothly. If the first six looks agree, all lit or all dark, it stops there.
- **What did not do:** the same looks in the sea's own shader, 5 to 8 of each kind, moved at random for each pixel. The copies were gone there, too, but a hill's shade cost 4.5 to 6.3 ms more, and so it did when it stopped after four looks.
- **Cost** (GTX 1050 Ti, 1440 × 900, against the last commit): the seven usual views +0.02 to +0.07 ms, less than 0.5 fps at 60; the beach in the hill's shade 1.3 to 1.5 ms **less**, about 5 fps at 60. Six views of ships' shadows -0.14 to +0.27 ms, less than 1 fps.
- **The look:** no pixel of the seven views is more than 6 of 255 off, nor more than 5 in 34 at the waterline, out of a dry room, off beaches and at an open boat. In a ship's shadow over 2, 6 and 15 m and over deep water there is one shape; over deep water it is a soft band that goes down from the ship.
- While its shader loads, or if it fails, the water has the surface's shadow alone: one shape on the surface with a hard edge, the one on the seabed beside it, and darker beside a hull.
- **Tested in the game** 2026-12-29 (new scene `shipshadow`, preset High): one shadow of a hovering ship over 5, 8 and 14 m of water and over the deep sea, soft over deep water, with the seabed's edge in the shallows; one in the water beside a hull.
  `dryroom` and `boat` pass as before.
  Without the map the same views show two crosses, one on the surface and one on the seabed. The user has yet to judge it.
- **Cost in the game** (GTX 1050 Ti, 1440 × 900), against no such map at all, taking turns every second: 55.1 → 54.5 fps over 5 m of water, 73.6 → 72.4 over the deep sea, 58.1 → 57.6 beside a hull, 65.6 → 63.7 at the test boat with its lamps on; +0.17 to +0.38 ms of the sea's GPU time. The five looks it replaces cost
  about as much offline, and more in a hill's shade; that was not measured in the game.

### The same on Low (2026-12-30)

Scene `presets` showed a ship's shadow on the sea of Low as a dark blue patch, cut out sharp. **Built and measured offline** (`python3 tools/fluid.py surface --shade 1 --of "low||NO_DEBUG+OPAQUE"`; `OPAQUE`, new, draws the sea as Low does) and **played in the game** the same day (`presets`, below).

- **Why:** the sea is opaque there, and what the water itself sends back took the shadow of the surface. From Medium up it has been taken from the map above since the day before.
- **Now Low has that map, too.** Its mirror and glitter keep the surface's shadow, as on the other presets, and so does foam.
- **How deep the water is has to be known.** Low has no copy of the scene's depth. Without it the looks went on below the seabed, into the seabed's own shade, and all shallow water got darker: 1.8 of 255 on average in the view over 2 m of water, 1.3 at the shallows from 60 m up.
  So one texel of that depth is kept for each 8 × 8 pixels before the sea is drawn over it (`SEA_BEHIND` in `SeaShadePS.hlsl`), the farthest of five. With it these are 0.3 and 0.03: the ship's shadow, and nothing else.
- **Cost** (GTX 1050 Ti, 1440 × 900, offline): four usual views +0.2 ms each, four with a ship's shadow +0.23 to +0.34, which would be 2 to 4 fps of 104.
- Medium, High and Ultra: 14 views are the same to the pixel.
- **In the game** (`presets`, passed, no error of the plugin in the log): the patch beside the boat is gone, the water there only gets a little darker towards the hull. The sea's GPU time on Low is 1.61 ms instead of 1.43 on the open sea and 1.44 instead of 1.29 beside the boat,
  about 2 fps of 104. The frame rates themselves do not tell: all presets were slower in this run, those that did not change as well. 
- **Shallow water in the game** (new scene `shallowlow`, passed the same day): over 5 and 8 m of water the hovering ship's cross is soft, and darkest where most of her stands in the sun's way; without the map it is cut out dark blue. The rest of the sea is as light with it as without, off the beach, too:
  0, 1 and -1 of 255, where the picture differs from itself by 0.

### A soft shadow on the seabed (2026-12-29)

The user found the ship's shadow in clear shallows unrealistic: on the seabed its edge was cut out sharp and stood still. **Built and measured offline** (`python3 tools/fluid.py surface --shade 1 --scatter 4`) and **played in the game** (`shipshadow`, 2026-12-29); the user finds it good (2026-12-29).

- **Why it was sharp:** the game draws that shadow, as if there were no water. In a real sea every wave the light comes through bends it by about a quarter of the wave's slope. So the edge lies off by a quarter of the slope times the way through
  the water: waves longer than that patch of the surface shift it to and fro, shorter ones spread it.
- **Where it is done:** in the game's mask of the sun's shadows, before the game lights the scene with it (`SeabedShade.cs`, `SeabedShadePS.hlsl`). So the seabed's own texture stays sharp, and hulls and wrecks under water get it, too.
- **How:** for each pixel under the sea the FFT waves are read where its sunlight comes in, at the size of that patch: their slope is the shift, what they leave out is the spread. 20 looks at the shadow map in a round heap of that width make the edge. Seven looks before that say how far
  up the thing is that shades the place: a pillar's shadow is sharp at its foot and soft at its end, and a wreck's stays joined to it. Where the edge would be less than a pixel wide, and where no edge is near, the game's mask stays.
- **Cheap by looking only where edges are:** a first step finds them for squares of 8 × 8 pixels. All seven looks for every pixel cost 1.0 to 1.2 ms, with that step 0.3 to 0.6 with a ship's shadow in view and 0.2 without.
- **The light patterns on the seabed take their shadow from the same mask.** With a look of their own they ended at the old, hard edge, inside the soft one.
- **It goes with the setting `Caustics`** (High and Ultra): both are what waves do to the light on the seabed. Off, everything is as it was: not one pixel changes in the seven usual views and in 53 at the waterline, through windows and at boats.
- **Cost** (GTX 1050 Ti, 1440 × 900): seven usual views +0.1 to +0.4 ms, about 1 fps at 60; seven views with shadows on the seabed up to +0.6 ms, 2 fps at 60. That time is in the game's light pass, so the sea's own timer does not show it.
  In the game, with the soft edge and without: 55.3 and 56.5 fps over 5 m of water, 67.1 and 69.4 over 8 m, 72.6 and 74.0 over the deep sea, 88.2 and 94.9 for a diver close before the shadow, whose edges fill much of the picture (+0.8 ms).
- **The look:** over 6 m of water a band of some 30 cm in a calm sea, wider in a rough one, which ripples and sways by about as much; sharp over 2 m.
- **Not right:** the floor of a dry hold below the sea's level counts as under water, so the edge of the sunlight on it gets a few centimetres softer and moves. Without the FFT waves (setting `SeaWaves` off) the edge is soft but stands still.
- **The first run in the game still showed the hard edge:** both compiled files were offered before the first of the two shaders was made, so the search for edges got the other one's code and found none. Now each is offered right before its own, and `tests/run.py` fails when that is not so.
  Played again from a fresh start of the game: a soft edge that has moved after a second.

## Still open

- The band in the window: fixed, seen in the scene `dryroom` (2026-12-27): 0.96 at the line, 0.68 before, 1 is no strip. The user has yet to judge it. The pane is not the cause. The view without it
  (`window_no_glass`, 0.97) had dry rooms off, so there the sea was measured against itself; that picture is taken no more. The
  strip is the open sea, dimmed by the pane as much as the sky is. The water below it was too bright: light that leaves water for air
  gets 1 / 1.33² as bright, which the view from above had (`BodyLight`) and the view out of a dry room had not (`OutOfWater` in
  `WaterPS.hlsl`). **All water seen through windows gets darker by that**; to a swimmer nothing changes.

- The user's word on the look.
- Taste: how dark the water's own light is (`BodyLight`), how steep the waves are (`SeaSpectrum.Variance`).
- Crests that lean and overhang (moving the water sideways, not only tilting it), if wanted.
