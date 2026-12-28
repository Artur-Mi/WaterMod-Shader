# The open sea's surface: FFT waves, light and reflections

Asked for by the user on 2026-12-27: "lets work on the surface, adding FFT to make the small waves, and fix lighting and
reflex", "it needs to react to all lighting in the game, not only the sun", "the skybox too", and to fix the dark line at the
waterline. No milestone of its own number: it goes between the steps of [M8](m8-hull-water.md).

**Status:** built, compiled and drawn offline 2026-12-27. **Not played in the game yet.**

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

- **The sky** (`MirroredSky`): the skybox is taken out of the game's map and put back at the strength one sees, and the air is
  brought to its visible strength and colour. The same through the window of the surface seen from below. At night and without an
  atmosphere only the skybox is left. The numbers are the game's own of the moment (`WaterRenderer.Sky`).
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
  the light of the water around it. Only pixels in shadow within 300 m pay.
- **Black dashes on the window's waterline,** also possible when the head goes under: the exact waves say "under water", the
  drawn mesh passes a hair lower, and the ray climbs into the sky. The pass took all light away over 10 km of water but gave light for
  the centimetre it was. The way now ends where the ray leaves the water.
- **A darker band above them,** 5 pixels, 0.59 of the water below it: sea seen flat, which mirrored the dark sky. Should go with the light
  above; the scene `dryroom` checks it.

## Checks

- Offline (`tests/run.py`, in `fluid.py field`): the transform against a plain sum over all waves (0.0001 off), the roughness against the
  spectrum, a place in the world stays on its wave while the camera passes.
- In the game, not run yet: `noon` and `dusk` say whether the FFT waves are there and take a picture with the simple ones, with the
  cost of both; `dryroom` measures the line in the window; `bowwave` the strip along the hull. All three new measures fail
  on the pictures of the last run, as they should.

## Still open

- Everything in the game: the look at noon, at dusk, at night with lamps and skybox, from below, and the cost.
- Taste: how dark the water's own light is (`BodyLight`), how steep the waves are (`SeaSpectrum.Variance`).
- Crests that lean and overhang (moving the water sideways, not only tilting it), if wanted.
