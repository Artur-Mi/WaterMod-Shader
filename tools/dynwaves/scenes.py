"""M8: test scenes for the dynamic waves (sim.py), written as top-down PNGs next to this file.

    py tools/dynwaves/scenes.py raft [speed m/s]       10 x 7.5 m raft, 1.25 m draft, on the 1 m cascade (default 5)
    py tools/dynwaves/scenes.py boat [speed m/s]       20 x 7.5 m boat, 1.5 m draft, 1 m cascade (default 10)
    py tools/dynwaves/scenes.py frigate [speed m/s]    80 x 20 m frigate, 5 m draft: 1 m cascade, and the 4 m copy (default 12)
    py tools/dynwaves/scenes.py drop [speed m/s]       the frigate dropped flat into the sea (default 20)
    py tools/dynwaves/scenes.py turn                   the 20 m boat turning at 0.25 rad/s
    py tools/dynwaves/scenes.py character [speed m/s]  a character (1 m disc) falling in, 0.25 m cascade (default 8)
    py tools/dynwaves/scenes.py all                    the pictures of the M8 hull fix

Hulls are cut into cells and pushed as WaterContacts.AddGrid and DynamicWaves.BuildContacts do. Each picture shows
before (sim.py legacy: the maths before the hull fix) and after: a top row lit by a low sun with the foam in white, and
a bottom row of heights (red up, blue down, full colour at the scale printed). Prints the heights.
"""
import os
import sys
import numpy as np
import sim
from sim import Cascade, DT, foam_rate
from png import write_png, lit

HERE = os.path.dirname(os.path.abspath(__file__))
OLD_DAMPING = {0: 0.05, 1: 0.15, 2: 0.06}   # own layers before the hull fix (DynamicWaves.Damping)
DEPTH_SPREAD = 2.0      # WaterContacts: a cell's radius grows by twice the depth of the water it displaces
HEAD_DRAFT = 1.2        # WaterContacts: the draft that makes waves is at most 1.2 x v^2 / 2g (v: the grid's speed)
BAND_GUARD = 0.6        # DynamicWaves: a coarser cascade's band is weakened by up to this near the cascade's top speed


def damping(cascade, legacy):
    return OLD_DAMPING[cascade] if legacy else sim_damping(cascade)


def sim_damping(cascade):
    return {0: 0.05, 1: 0.05, 2: 0.05}[cascade]


def heights(h, scale):
    """Red up, blue down, full colour at +-scale."""
    v = np.clip(h / scale, -1, 1)
    r = np.where(v > 0, 235, 235 * (1 + v))
    g = 235 * (1 - np.abs(v))
    b = np.where(v < 0, 235, 235 * (1 - v))
    return np.stack([r, g, b], -1) * 0.85 + 20


class Hull:
    """A box of length x beam x height cut into cells of `cell` m, like WaterContacts.BuildHull; z from the bottom."""

    def __init__(self, length, beam, height, cell):
        nx, ny, nz = (max(1, round(v / cell)) for v in (length, beam, height))
        self.length, self.cell = length, cell
        self.cells = [((i - (nx - 1) / 2) * cell, (j - (ny - 1) / 2) * cell, (k + 0.5) * cell)
                      for i in range(nx) for j in range(ny) for k in range(nz)]

    def contacts(self, x, y, heading, bottom, speed, w=0.0, omega=0.0, agitation=None, legacy=False):
        """WaterContacts.AddGrid on a flat sea: the hull's bottom at `bottom` m (below the surface when negative),
        moving at `speed` along `heading`, turning at omega, sinking at -w; agitation: the grid's speed decaying over a
        few seconds (default: its speed now). legacy: as before the hull fix (a dipole per cell, no displaced water).
        Each contact ends with the horizontal speed, for the band guard."""
        c = self.cell
        r = 0.75 * c
        band = 1.5 * r + 1
        deepest = band - c / 2   # the water a cell displaces counts down to this depth
        a = np.hypot(speed, w) if agitation is None else agitation
        draft_cap = HEAD_DRAFT * a * a / (2 * sim.G)
        boost = max(1.0, speed / np.sqrt(sim.G * self.length))   # WaterContacts: fast hulls (Gravity)
        ch, sh = np.cos(heading), np.sin(heading)
        out = []
        for lx, ly, lz in self.cells:
            yc = bottom + lz
            if abs(yc) > band:
                continue
            s = max(0.0, 1 - abs(yc) / (1.5 * r))
            top, bottom_ = min(yc + c / 2, 0), max(yc - c / 2, -deepest)
            slab = max(top - bottom_, 0.0)
            if s <= 0 and slab <= 0:
                continue
            px, py = x + lx * ch - ly * sh, y + lx * sh + ly * ch
            ux, uy = speed * ch - omega * (py - y), speed * sh + omega * (px - x)
            foam = foam_rate(np.hypot(ux, uy), w)
            if legacy:
                out.append((px, py, r, s, ux, uy, w, foam, 0.0, np.hypot(ux, uy)))
            else:
                depth = -(top + bottom_) / 2 if slab > 0 else 0.0
                rc = np.hypot(r, DEPTH_SPREAD * depth)
                out.append((px, py, rc, s, 0.0, 0.0, w, foam, c * c * min(slab, draft_cap) * boost, np.hypot(ux, uy)))
        return out


def texel(cascade):
    return 0.25 * 4 ** cascade


def own_cascade(r):
    return 0 if r < 1.5 else 1 if r < 6 else 2


def copy_to(contacts, cascade):
    """DynamicWaves.BuildContacts' copy in a coarser cascade's inherited layer: at least 2.5 texels wide, moving the
    same water, without the pressure (the coarser cascades get their own band of it, see bands)."""
    out = []
    for x, y, r, s, ux, uy, w, foam, volume, speed in contacts:
        r_own = max(r, 2.5 * texel(own_cascade(r)))
        rc = max(r, 2.5 * texel(cascade))
        k = r_own / rc
        # the vertical push goes with w |w| / r: scale w by sqrt(k) so that it ends up scaled by k
        out.append((x, y, rc, s, ux * k * k, uy * k * k, w * np.sqrt(k), foam * k * k, 0.0))
    return out


def bands(contacts, cascade):
    """DynamicWaves.BuildContacts: the pressure in the own layer of a coarser cascade, the band of wavelengths the
    finer cascades leave out: the blob of the finer band's outer radius, minus its own (sim.pushes)."""
    out = []
    for x, y, r, s, ux, uy, w, foam, volume, speed in contacts:
        if volume <= 0:
            continue
        rb = max(r, 2.5 * texel(own_cascade(r)))
        for c in range(own_cascade(r), cascade):
            rb = np.sqrt(rb * rb + (sim.BAND_TEXELS * texel(c)) ** 2)
        out.append((x, y, rb, 0.0, 0.0, 0.0, 0.0, 0.0, volume * guard(speed, cascade)))
    return out


def guard(speed, cascade):
    """DynamicWaves: the kernel runs no wave faster than 5.48 m/s x sqrt(texel); a band moving near that speed would
    pile up one long resonant crest, so it is weakened there."""
    top = 5.48 * np.sqrt(texel(cascade))
    return 1 - BAND_GUARD * np.exp(-((speed / top - 1) / 0.2) ** 2)


def upsample(coarse, fine):
    """Bilinear samples of a coarse cascade (same centre) at the texels of a finer one."""
    xs = (fine.X[0] / coarse.dx) + coarse.n / 2 - 0.5
    i = np.clip(np.floor(xs).astype(int), 0, coarse.n - 2)
    f = xs - i
    a = coarse.wave
    rows = a[:, i] * (1 - f) + a[:, i + 1] * f
    return rows[i, :] * (1 - f)[:, None] + rows[i + 1, :] * f[:, None]


def picture(name, panels_before, panels_after, scale):
    """panels: lists of (wave, foam, dx); top row lit, bottom row heights; before and after side by side."""
    top, bottom = [], []
    for before, after in zip(panels_before, panels_after):
        for wave, foam, dx in (before, after):
            top.append(lit(wave, dx, foam))
            bottom.append(heights(wave, scale))
    sep = np.full((top[0].shape[0], 4, 3), 255.0)
    row = lambda ims: np.concatenate(sum([[im, sep] for im in ims], [])[:-1], 1)
    image = np.concatenate([row(bottom), np.full((4, row(top).shape[1], 3), 255.0), row(top)], 0)
    write_png(os.path.join(HERE, f'{name}.png'), image[::-1])


def summary(label, c, x, length):
    wv = c.wave
    behind = (c.X < x - length / 2 - 5)
    ahead = (c.X > x + length / 2 - 2) & (c.X < x + length / 2 + 8) & (np.abs(c.Y) < 8)
    gy, gx = np.gradient(wv, c.dx)
    slope = np.hypot(gx, gy)
    text = (f'{label}: wake crests {wv[behind].max():.2f} m, troughs {wv[behind].min():.2f} m, steepest {slope[behind].max():.2f}; '
            f'bow {wv[ahead].max():.2f} m; foam {c.foam.max():.2f}')
    print(text)
    return text


def run_hull(name, hull, draft, speed, turn_rate=0.0, seconds=None, frac=0.6, scale=1.0, far=False):
    """The hull's own cascade (1 m for the hulls here) as the game shows it near the camera: plus the band of the
    pressure in the 4 m cascade's own layer. far: also the 4 m cascade over its whole window (own and inherited)."""
    first = own_cascade(0.75 * hull.cell)
    runs = []
    for legacy in (True, False):
        own = Cascade(256, texel(first), damping(first, legacy), legacy=legacy)
        coarse = Cascade(256, texel(2), damping(2, legacy), legacy=legacy)          # own layer of the 4 m cascade
        inherited = Cascade(256, texel(2), 0.05, legacy=legacy)                       # its inherited layer
        size = 256 * own.dx
        x, y, heading = -0.42 * size, (-0.25 * size if turn_rate else 0.0), 0.0
        steps = int((seconds or frac * size / speed) / DT)
        for k in range(steps):
            t = k * DT
            omega = turn_rate if 5 < t < 11 else 0.0
            heading += omega * DT
            x += speed * np.cos(heading) * DT
            y += speed * np.sin(heading) * DT
            contacts = hull.contacts(x, y, heading, -draft, speed, omega=omega, legacy=legacy)
            own.step(contacts)
            if not legacy:
                coarse.step(bands(contacts, 2))
            if far:
                inherited.step(copy_to(contacts, 2))
        near = own.wave + (upsample(coarse, own) if not legacy else 0)
        label = f'{name} {"before" if legacy else "after "}'
        view = Cascade.__new__(Cascade)
        view.X, view.Y, view.dx = own.X, own.Y, own.dx
        view.h, view.p, view.foam = near, 0 * near, own.foam
        view.legacy = True   # near is already what is shown: wave = h + 0
        text = summary(label, view, x, hull.length)
        panels = [(near, own.foam, own.dx)]
        if far:
            panels.append((coarse.wave + inherited.wave, coarse.foam + inherited.foam, coarse.dx))
        runs.append((panels, text))
    picture(name, runs[0][0], runs[1][0], scale)
    return [t for _, t in runs]


def drop(speed=20.0, times=(1.0, 3.0, 6.0), scale=1.5):
    hull = Hull(80, 20, 15, 5)
    out = {}
    texts = []
    for legacy in (True, False):
        c = Cascade(256, 1.0, damping(1, legacy), legacy=legacy)
        coarse = Cascade(256, 4.0, damping(2, legacy), legacy=legacy)
        bottom, w, agitation = 3.0, -speed, 0.0
        frames = []
        for k in range(int(max(times) / DT) + 1):
            if bottom < 0:
                w *= np.exp(-DT * 3)   # slowed by the water; settles about 6.7 m deep
            bottom += w * DT
            agitation = max(abs(w), agitation * np.exp(-DT / 4))   # WaterContacts: the grid's speed, fading over 4 s
            contacts = hull.contacts(0.0, 0.0, 0.0, bottom, 0.0, w=w, agitation=agitation, legacy=legacy)
            c.step(contacts)
            if not legacy:
                coarse.step(bands(contacts, 2))
            if any(k == int(t / DT) for t in times):
                near = c.wave + (upsample(coarse, c) if not legacy else 0)
                frames.append((near, c.foam.copy(), c.dx))
                R = np.hypot(c.X, c.Y)
                ring = lambda a, b: np.abs(near[(R > a) & (R < b)]).max()
                texts.append(f'drop {"before" if legacy else "after "} t={k * DT:.0f}s: largest {np.abs(near).max():.2f} m, '
                             f'{ring(45, 55):.2f} m at 50 m, {ring(70, 80):.2f} m at 75 m, {ring(95, 105):.2f} m at 100 m')
                print(texts[-1])
        out[legacy] = frames
    picture('drop', out[True], out[False], scale)
    return texts


def character(speed=8.0, times=(0.3, 1.0, 2.0, 4.0), scale=0.5):
    out = {}
    texts = []
    for legacy in (True, False):
        c = Cascade(256, 0.25, damping(0, legacy), legacy=legacy)
        r, y, w = 1.0, 2.0, -speed
        frames = []
        for k in range(int(max(times) / DT) + 1):
            if y < 0:
                w *= np.exp(-DT * 3)
            y += w * DT
            s = max(0.0, 1 - abs(y) / (1.5 * r))
            c.step([(0.0, 0.0, r, s, 0.0, 0.0, w, foam_rate(0, w))])
            if any(k == int(t / DT) for t in times):
                q = 40
                crop = lambda a: np.kron(a[128 - q:128 + q, 128 - q:128 + q], np.ones((3, 3)))
                frames.append((crop(c.wave), crop(c.foam), 0.25 / 3))
                R = np.hypot(c.X, c.Y)
                ring = lambda a, b: np.abs(c.wave[(R > a) & (R < b)]).max()
                texts.append(f'character {"before" if legacy else "after "} t={k * DT:.1f}s: largest {np.abs(c.wave).max():.2f} m, '
                             f'{ring(1.5, 2.5):.2f} m at 2 m, {ring(4.5, 5.5):.2f} m at 5 m, {ring(7.5, 8.5):.2f} m at 8 m')
                print(texts[-1])
        out[legacy] = frames
    picture('character', out[True], out[False], scale)
    return texts


RAFT = (Hull(10, 7.5, 5, 2.5), 1.25)
BOAT = (Hull(20, 7.5, 5, 2.5), 1.5)
FRIGATE = (Hull(80, 20, 15, 5), 5.0)

if __name__ == '__main__':
    scene = sys.argv[1] if len(sys.argv) > 1 else 'all'
    speed = float(sys.argv[2]) if len(sys.argv) > 2 else None
    if scene == 'raft':
        run_hull(f'raft-{speed or 5:g}', *RAFT, speed or 5.0)
    elif scene == 'boat':
        run_hull('boat', *BOAT, speed or 10.0)
    elif scene == 'frigate':
        run_hull('frigate', *FRIGATE, speed or 12.0, scale=2.0, far=True)
    elif scene == 'drop':
        drop(speed or 20.0)
    elif scene == 'turn':
        run_hull('turn', *BOAT, speed or 9.0, turn_rate=0.25, seconds=17)
    elif scene == 'character':
        character(speed or 8.0)
    elif scene == 'all':
        run_hull('raft-5', *RAFT, 5.0)
        run_hull('raft-20', *RAFT, 20.0)
        run_hull('boat', *BOAT, 10.0)
        run_hull('frigate', *FRIGATE, 12.0, scale=2.0, far=True)
        drop(20.0)
        character(8.0)
    else:
        sys.exit(__doc__)
