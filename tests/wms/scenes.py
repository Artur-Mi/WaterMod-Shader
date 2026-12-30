"""What is looked at in the game: a camera, a sun and settings, and what must hold. Metres in the frame of the place: y up from the calm sea, x along the boat, z to its right.
"sea" is open water more than 100 m deep, "shore" a beach with the land at -z and the sea at +z."""
from dataclasses import dataclass, field

NOON, LOW, NIGHT = (0.3, 1, 0.2), (-1, 0.12, 0.35), (0.2, -1, 0.1)


@dataclass
class Scene:
    name: str
    about: str
    eye: tuple
    target: tuple
    place: str = "sea"
    sun: tuple = NOON
    settings: str = ""                 # "Name=value;..." of ClientPlugin.Config, put back afterwards
    boat: bool = False                 # a 20 m boat, held at the waterline
    draws: bool = True                 # the plugin's sea must be drawn
    differs: float = 0.0               # least mean difference (0..255) to the same picture with the plugin off
    most_ms: float = 0.0               # GPU time of the sea at 1080p, 0: only reported
    parity: bool = False               # also the wave heights against the mod's own (WaveParityProbe)
    toggles: bool = False              # off, on, off, on while it is watched
    hull_ms: float = 0.0               # with bow_wave: most ms for a step of the ship's water, the slower half a bit over half
    hull_view: bool = False            # M8 step 3: the simulated hull must lie on the real boat, at rest and turning
    bow_wave: bool = False             # M8 step 5: a boat under way pushes the drawn sea, one at rest does not
    light_water: bool = False          # with bow_wave: the ship's water without the simulation, then beside the simulated one: pictures and frame rates
    fleet: bool = False                # contact step 3: four boats under way, with water at one and at all of them: what they have, pictures, frame rates
    fast: bool = False                 # contact step 3: a real ship at more than 10 m/s, where the mod makes a wake by itself: it shows only without ours
    no_black: bool = False             # no black pixels in several pictures while the waves pass (only where nothing else is black)
    sea_waves: bool = False            # the FFT waves are drawn; also a picture and the cost with the simple ones
    open_boat: bool = False            # M8 step 4: an open boat at rest and under way: no sea inside it
    dry_room: bool = False             # M8 step 4: a watertight room with a window across the waterline, seen from inside and outside
    boat_windows: bool = False         # M8 step 7b: an open boat with a window at each end, across the waterline, over a shallow seabed
    ship_shadow: bool = False          # the shadow of a ship in the air on shallow and deep water, and of a boat beside it
    flooding: bool = False             # M8 step 7b: the same room, holed: it fills bit by bit, and drains when it is tight again
    hole: tuple = (0, 1, 2)            # the block of the room that breaks then
    water_hole: bool = False           # M8 step 7b: the same room with a hole across the waterline: the sea and the room's water must meet in it
    blast: bool = False                # with sinking: explosions make the holes
    film: str = ""                     # with sinking: no pictures but one film; dives: its camera goes down after her, stays: it does not, diver: it looks up at the foam from 3 m under
    liner: bool = False                # with sinking: a ship of 200 m
    sinking: bool = False              # M8 step 7b: a ship that floats by itself is holed twice, floods and sinks
    ship_fall: bool = False            # with sinking: that ship is lifted and dropped, with her holds whole (M8 step 7e)
    splash: bool = False               # M8 step 7d: small things and the player's character fall into the sea, seen from above and from under it; with boat: in its lamps' light at night
    from_above: bool = False           # M8: bubbles and foam of splashes and of a boat under way, from under water and at once from over it
    shallow_low: bool = False          # the opaque sea of Low over a beach and with a ship's shadow over 5 and 8 m of water, with the soft shade and without
    presets: bool = False              # M8 step 8: the frame rate on each preset, on the open sea and beside a ship under way
    mirrors: bool = False              # what the sea mirrors of ground and trees, and what that costs
    groups: tuple = field(default=())


SCENES = [
    Scene("noon", "open sea at noon from a ship's mast", (0, 12, 0), (60, 0, 0), differs=2, most_ms=6, sea_waves=True, groups=("quick", "surface")),
    Scene("dusk", "open sea against a low sun", (0, 6, 0), (-80, 2, 28), sun=LOW, differs=2, sea_waves=True, groups=("surface",)),
    Scene("parity", "the drawn waves are the waves that ships float on", (0, 4, 0), (30, 0, 0), settings="ParityProbe=true", parity=True, groups=("quick", "physics")),
    Scene("shore", "a beach: see-through, foam, caustics", (0, 8, -35), (0, -2, 30), place="shore", differs=2, groups=("quick", "surface")),
    Scene("reflections", "ground and trees mirrored in the sea", (0, 2.5, 5), (-8, 1.5, 60), place="shore", mirrors=True, groups=("surface",)),
    Scene("boat", "a boat at the waterline", (-22, 7, 20), (4, 0, 0), boat=True, differs=2, groups=("surface", "ships")),
    Scene("high", "from 10 km up", (0, 10000, 0), (6000, 0, 0), differs=1, groups=("far",)),
    Scene("below", "looking up from under the water", (0, -6, 0), (12, 2, 0), settings="Refraction=true", groups=("quick", "underwater")),
    Scene("waterline", "eyes at the waterline while the waves pass", (0, 0.1, 0), (30, 0.1, 0), settings="Refraction=true", no_black=True, groups=("quick", "underwater")),
    Scene("night", "a boat's lights on dark water", (-20, 6, 18), (6, 0, 0), sun=NIGHT, boat=True, settings="LocalLights=Full", groups=("ships",)),
    Scene("toggle", "switched off and on again while it is watched", (0, 12, 0), (60, 0, 0), toggles=True, groups=("quick", "safety")),
    Scene("hullshape", "the simulated hull on the real boat, turning and rolling (M8 step 3)", (-18, 45, 20), (0, 0, 20), boat=True, settings="DebugView=HullWater", hull_view=True, groups=("hull",)),
    Scene("bowwave", "a boat under way pushes the sea (M8 step 5)", (-16, 7, 17), (4, 0, 0), boat=True, settings="HullWater=true;HullDetail=Normal", bow_wave=True, hull_ms=6.5, groups=("hull", "ships")),
    Scene("lightwave", "a boat's waves and foam without the simulation, beside the simulated ones (contact step 3)", (-16, 7, 17), (4, 0, 0), boat=True, settings="HullWater=true;HullDetail=Light", bow_wave=True, light_water=True, hull_ms=1.5, groups=("hull", "ships")),
    Scene("fleet", "four boats under way: each has waves and foam of its own, and none of the mod's (contact step 3)", (-16, 7, 17), (4, 0, 0), boat=True, settings="HullWater=true;HullDetail=Normal;OtherShips=3", fleet=True, groups=("hull", "ships")),
    Scene("fastship", "a boat at 15 m/s, where the mod makes its own wake: none of it shows with ours (contact step 3)", (-16, 7, 17), (4, 0, 0), boat=True, settings="HullWater=true;HullDetail=Light;OtherShips=3", fast=True, groups=("hull", "ships")),
    Scene("dryroom", "a watertight room half under water: its window, its door (M8 step 4)", (-2.5, 0.3, 0), (6, 0.3, 0), dry_room=True, groups=("hull", "underwater")),
    Scene("flooding", "a room that fills through its door, drains, and fills when a block breaks (M8 step 7b)", (-2.5, 1.2, 0), (6, -1.2, 0), settings="HullWater=true", flooding=True, groups=("hull", "underwater")),
    Scene("waterhole", "a room with a hole at the waterline: the sea runs in without a gap (M8 step 7b)", (1.5, 1.4, 0.8), (-6, -0.5, 0), settings="HullWater=true", water_hole=True, hole=(0, 2, 2), groups=("hull", "underwater")),
    Scene("sinking", "a floating ship with a hole in its fore hold, then in the aft one: it floods and goes down (M8 step 7b)", (-4, 8, -27), (1, -1, 0), settings="HullWater=true", sinking=True, groups=("hull", "ships")),
    Scene("blast", "the same ship, holed by an explosion beside her bow hold and then broken by a larger one amidships (M8 step 7b)", (-4, 8, -27), (1, -1, 0), settings="HullWater=true", sinking=True, blast=True, groups=("hull", "ships")),
    Scene("filmsinking", "a film of `sinking`: the camera goes under with her", (-4, 8, -27), (1, -1, 0), settings="HullWater=true", sinking=True, film="dives", groups=("film",)),
    Scene("filmdiver", "a film of `sinking` from under water: a diver looks up at the foam until it is gone", (-4, 8, -27), (1, -1, 0), settings="HullWater=true", sinking=True, film="diver", groups=("film",)),
    Scene("filmblast", "a film of `blast`, from above until the foam is gone", (-4, 8, -27), (1, -1, 0), settings="HullWater=true", sinking=True, blast=True, film="stays", groups=("film",)),
    Scene("filmliner", "a film of a ship of 200 m that floods and goes down: from near where the sea meets her deck, and from where all of her is seen", (-60, 30, -90), (0, 0, 0), settings="HullWater=true", sinking=True, liner=True, film="stays", groups=("film",)),
    Scene("shipfall", "a ship of 27 m falls into the sea from 12 m, level and bow first, seen from outside, from near and from under water (M8 step 7e)", (-6, 7, -38), (0, 2, 0), settings="HullWater=true", sinking=True, ship_fall=True, groups=("hull", "ships")),
    Scene("splash", "rocks, wreckage and a person fall into the sea, seen from above, from under it and through the person's eyes (M8 step 7d)", (0, 3, 0), (14, 1, 0), settings="Splashes=true", splash=True, groups=("hull", "surface")),
    Scene("splashnight", "the same at night in the light of a boat's lamps, from beside, against them and from under water, and where none shines", (14, 3.5, 15), (26, 1, 0), sun=NIGHT, boat=True, settings="Splashes=true;LocalLights=Full", splash=True, groups=("hull", "surface")),
    Scene("fromabove", "bubbles and foam of splashes and of a boat under way, from under water and a moment later from close above (M8)", (21, 4.5, 3), (26, -1, 0), boat=True, settings="Splashes=true;HullWater=true", from_above=True, groups=("hull", "surface")),
    Scene("shallowlow", "the opaque sea of Low over a beach and with a ship's shadow over 5 and 8 m of water: soft, and no darker for it", (0, 8, -35), (0, -2, 30), place="shore", sun=(0.6, 1, 0.3), settings="Quality=Low", shallow_low=True, groups=("surface",)),
    Scene("presets", "what each preset costs, on the open sea and beside a ship under way (M8 step 8)", (-16, 7, 17), (4, 0, 0), boat=True, presets=True, groups=("cost",)),
    Scene("boatwindow", "an open boat's windows in shallow water, from over its hold and from outside (M8 step 7b)", (0, 8, -35), (0, -2, 30), place="shore", boat_windows=True, groups=("hull", "underwater")),
    Scene("shipshadow", "the shadow of a hovering ship on shallow and on deep water, and a boat's", (0, 8, -35), (0, -2, 30), place="shore", sun=(0.6, 1, 0.3), ship_shadow=True, groups=("surface", "ships")),
    Scene("openboat", "an open boat: the sea stays outside its rail (M8 step 4)", (-11, 7, 11), (0, 0, 0), open_boat=True, groups=("hull", "ships")),
]
GROUPS = sorted({g for s in SCENES for g in s.groups})
