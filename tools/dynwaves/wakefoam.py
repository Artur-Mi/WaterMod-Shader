"""M8 step F0: where a moving hull makes foam, before and after (FD15: the hull throws foam out from its sides, more
towards the stern and most at its corners, and the foam moves: it leaves the hull at the wake's angle, rides the waves
and slows down; FD16: crests break on the waves as shown). Top-down pictures in the boat's frame, the camera on the boat as in game.

    py tools/dynwaves/wakefoam.py [scene ...]

Scenes: raft-5, raft-13, raft-30, boat-10, jetski-30, frigate-12, rest (the raft slowing from 5 m/s to a stop, then at
rest), or all (the default; about 10 min). Each runs every cascade from the hull's own one up, own and inherited
layers, with the contacts routed as DynamicWaves.BuildContacts routes them, and shows them blended as
DynamicWaves.hlsli does (the fades, the inherited layer where the finer cascade has faded). Writes
wakefoam-<scene>.png: left before F0 (every waterline piece foams by its speed at its centre; breaking on height +
head; the foam stays where it is made), right after (scenes.FOAM_MODEL 'flow' and its constants; sim.FLOW_LIFE,
ORBITAL, BREAKING_SLOPE, BREAKING_FOAM); top row
the foam alone (white, full at 1), bottom row lit by a low sun with the foam in white; the hull's footprint outlined
in red; boat moving right. Prints per scene the foam over the middle of the track and elsewhere behind the hull, and
how much of the foam came from breaking; for rest, the foam made from 4 s after the stop.
"""
import os
import sys
import numpy as np
import sim
import scenes
from scenes import Hull, texel, own_cascade, copy_to, bands
from png import write_png, lit

HERE = os.path.dirname(os.path.abspath(__file__))
FADE_END, FADE_WIDTH = 104.0, 24.0   # DynamicWaves.FadeEnd, FadeWidth (texels from the window centre)

CRAFT = {
    'jetski': (Hull(4, 1.5, 1.0, 0.5), 0.4),
    'raft': (Hull(10, 7.5, 5, 2.5), 1.25),
    'boat': (Hull(20, 7.5, 5, 2.5), 1.5),
    'frigate': (Hull(80, 20, 15, 5), 5.0),
}
# picture extent in the boat's frame: metres ahead, behind, to each side
VIEW = {'jetski': (12, 110, 30), 'raft': (20, 110, 40), 'boat': (25, 150, 50), 'frigate': (70, 330, 120)}


class Layer(sim.Cascade):
    """A layer whose window moves in whole texels to stay centred on the boat (the torus of the shader)."""

    def __init__(self, cascade, breaking):
        super().__init__(256, texel(cascade), 0.05, breaking=breaking)
        self.cx = 0.0
        self.made_contacts = 0.0
        self.made_breaking = 0.0

    def follow(self, x):
        s = int(np.floor((x - self.cx) / self.dx + 0.5))
        if s == 0:
            return
        self.cx += s * self.dx
        for name in ('h', 'hp', 'p', 'foam', 'mx', 'my'):
            a = np.roll(getattr(self, name), -s, 1)
            if s > 0:
                a[:, -s:] = 0
            else:
                a[:, :-s] = 0
            setattr(self, name, a)

    def step(self, contacts=()):
        super().step(contacts)
        area = self.dx * self.dx * sim.DT
        self.made_contacts += self.contact_emit.sum() * area
        self.made_breaking += self.breaking_emit.sum() * area

    def sample(self, a, x, y):
        """Bilinear samples of a field of this layer at world points."""
        fx = (x - self.cx) / self.dx + self.n / 2 - 0.5
        fy = y / self.dx + self.n / 2 - 0.5
        fx, fy = np.clip(fx, 0, self.n - 1.001), np.clip(fy, 0, self.n - 1.001)
        i, j = np.floor(fx).astype(int), np.floor(fy).astype(int)
        u, v = fx - i, fy - j
        return (a[j, i] * (1 - u) + a[j, i + 1] * u) * (1 - v) + (a[j + 1, i] * (1 - u) + a[j + 1, i + 1] * u) * v

    def fade(self, x, y):
        """DynamicWaves.hlsli: the cascade's weight at world points, the camera (window centre) on the boat."""
        local = np.maximum(np.abs(x - self.cx), np.abs(y)) / self.dx
        return np.clip((FADE_END - local) / FADE_WIDTH, 0, 1)


def route(contacts, first):
    """DynamicWaves.BuildContacts: each contact into the own layer of its cascade, a copy into the inherited layer of
    every coarser one, and its pressure band into their own layers. Returns {('own'|'inh', cascade): [contacts]}."""
    out = {}
    for k in contacts:
        c0 = own_cascade(k[2])
        out.setdefault(('own', c0), []).append(k)
        for c in range(max(c0, first) + 1, 3):
            out.setdefault(('inh', c), []).extend(copy_to([k], c))
            out.setdefault(('own', c), []).extend(bands([k], c))
    return out


def run(scene, mode):
    """mode: 'before' (before F0), or a scenes.FOAM_MODEL ('plan', 'shoulder', 'flow') with the F0 breaking and moving
    foam."""
    after = mode != 'before'
    model = scenes.FOAM_MODEL
    if mode in ('plan', 'shoulder', 'flow'):
        scenes.FOAM_MODEL = mode
    craft, speed = (scene.split('-') + [None])[:2]
    rest = scene == 'rest'
    if rest:
        craft = 'raft'
    hull, draft = CRAFT[craft]
    breaking = None if after else sim.OLD_BREAKING
    first = min(own_cascade(0.75 * hull.cell), 2)
    own = {c: Layer(c, breaking) for c in range(first, 3)}
    inh = {c: Layer(c, breaking) for c in range(first + 1, 3)}
    ahead_m, behind_m, side_m = VIEW[craft]
    if rest:
        seconds, stop_at = 16.0, 10.0   # 5 m/s, slowing to a stop over 3 s from t = 3 s; counted from 4 s after the stop
    else:
        v0 = float(speed)
        seconds = min(behind_m / v0 + 3, 40.0)
    x, v, agitation = 0.0, 0.0, 0.0
    rest_made = 0.0
    for k in range(int(seconds / sim.DT)):
        t = k * sim.DT
        if rest:
            v = 5.0 if t < 3 else max(5.0 * (1 - (t - 3) / 3), 0.0)
        else:
            v = v0
        agitation = max(v, agitation * np.exp(-sim.DT / 4))   # WaterContacts.AgitationSeconds
        x += v * sim.DT
        contacts = hull.contacts(x, 0.0, 0.0, -draft, v, agitation=agitation, faces=after)
        routed = route(contacts, first)
        before_made = sum(l.made_contacts + l.made_breaking for l in list(own.values()) + list(inh.values()))
        for c, layer in own.items():
            layer.follow(x)
            layer.step([(px - layer.cx,) + tuple(rest_) for px, *rest_ in routed.get(('own', c), [])])
        for c, layer in inh.items():
            layer.follow(x)
            layer.step([(px - layer.cx,) + tuple(rest_) for px, *rest_ in routed.get(('inh', c), [])])
        if rest and t >= stop_at:
            rest_made += sum(l.made_contacts + l.made_breaking for l in list(own.values()) + list(inh.values())) - before_made

    scenes.FOAM_MODEL = model

    # The picture grid in the boat's frame.
    px = (ahead_m + behind_m) / 560
    xs = np.arange(-behind_m, ahead_m, px)
    ys = np.arange(-side_m, side_m, px)
    R, Y = np.meshgrid(xs, ys)
    X = R + x
    foam = np.zeros_like(R)
    wave = np.zeros_like(R)
    finer = None
    for c in range(first, 3):
        f = own[c].fade(X, Y)
        fc = own[c].sample(own[c].foam, X, Y)
        wc = own[c].sample(own[c].wave, X, Y)
        if c in inh:
            show = 1 - finer
            fc = fc + inh[c].sample(inh[c].foam, X, Y) * show
            wc = wc + inh[c].sample(inh[c].wave, X, Y) * show
        foam += fc * f
        wave += wc * f
        finer = f

    L, B = hull.length, hull.cell * round(len({c[1] for c in hull.cells}))
    behind = (R < -L / 2 - 3) & (R > -L / 2 - min(behind_m * 0.6, 60 if craft != 'frigate' else 200))
    middle = behind & (np.abs(Y) < B / 4)
    sides = behind & (np.abs(Y) >= B / 4)
    near = (np.abs(R) < L / 2 + 6) & (np.abs(Y) < B / 2 + 6)
    made_c = sum(l.made_contacts for l in list(own.values()) + list(inh.values()))
    made_b = sum(l.made_breaking for l in list(own.values()) + list(inh.values()))
    label = f'{scene:11s} {mode:6s}'
    stats = dict(middle=foam[middle].mean(), sides=foam[sides].max(), near=foam[near].max(),
                 breaking=made_b / max(made_c + made_b, 1e-9), rest=rest_made)
    text = (f'{label}: behind the hull, middle of the track mean {stats["middle"]:.2f}, elsewhere max {stats["sides"]:.2f}; '
            f'max near the hull {stats["near"]:.2f}; foam made {made_c + made_b:.0f} m^2, {100 * stats["breaking"]:.0f} % by breaking')
    if rest:
        text += f'; made after the stop {rest_made:.2f} m^2'
    print(text, flush=True)

    top = np.repeat(np.clip(foam, 0, 1)[..., None] * 255, 3, -1)
    bottom = lit(wave, px, foam)
    edge = (np.abs(np.abs(R) - L / 2) < px * 1.5) & (np.abs(Y) <= B / 2) | (np.abs(np.abs(Y) - B / 2) < px * 1.5) & (np.abs(R) <= L / 2)
    for im in (top, bottom):
        im[edge] = (230, 40, 40)
    return top[::-1], bottom[::-1], stats


def picture(scene):
    rows = [run(scene, m) for m in ('before', 'flow')]
    sep = np.full((rows[0][0].shape[0], 6, 3), 255.0)
    top = np.concatenate(sum([[r[0], sep] for r in rows], [])[:-1], 1)
    bottom = np.concatenate(sum([[r[1], sep] for r in rows], [])[:-1], 1)
    image = np.concatenate([top, np.full((6, top.shape[1], 3), 255.0), bottom], 0)
    write_png(os.path.join(HERE, f'wakefoam-{scene}.png'), image)
    return [r[2] for r in rows]


ALL = ['raft-5', 'raft-13', 'raft-30', 'boat-10', 'jetski-30', 'frigate-12', 'rest']

if __name__ == '__main__':
    for name in sys.argv[1:] or ALL:
        if name != 'rest' and (name.split('-')[0] not in CRAFT or '-' not in name):
            sys.exit(__doc__)
        picture(name)
