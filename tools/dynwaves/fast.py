"""M8: hulls at any speed, with the cascades' windows following the boat as they follow the camera in game.

    py tools/dynwaves/fast.py [craft] [speeds...]

craft: jetski (small grid, 4 x 1.5 m, 0.4 m draft, 0.5 m cells), raft (10 x 7.5 m, 1.25 m draft, 2.5 m cells) or
frigate (80 x 20 m, 5 m draft, 5 m cells). Speeds in m/s (default 5 13 30 60), or 'acc': from 0 to 14 m/s over 10 s,
then held. Every cascade from the hull's own one up runs (0.25 / 1 / 4 m), each pushed as DynamicWaves.BuildContacts
pushes it (the own pressure in the own cascade, the bands in the coarser ones), with the fast-hull boost of
WaterContacts (scenes.Hull). Prints, in the boat's frame, the highest and mean water shown over the hull's footprint
(the hull is there: it should stay near 0), the bow wave just ahead, the wake behind, and the mean over the hull per
cascade; writes fast-<craft>-<speed>.png (heights from above, red up, blue down, the footprint shaded, boat moving
right, full colour at the 99.5th percentile).
"""
import os
import sys
import numpy as np
import sim
from scenes import Hull, texel, own_cascade, bands, heights
from png import write_png

CRAFT = {
    'jetski': (Hull(4, 1.5, 1.0, 0.5), 0.4),
    'raft': (Hull(10, 7.5, 5, 2.5), 1.25),
    'frigate': (Hull(80, 20, 15, 5), 5.0),
}


class Follow(sim.Cascade):
    """A cascade whose window moves in whole texels to stay centred on the boat (the torus of the shader)."""

    def __init__(self, cascade):
        super().__init__(256, texel(cascade), 0.05)
        self.cx = 0.0

    def follow(self, x):
        s = int(np.floor((x - self.cx) / self.dx + 0.5))
        if s == 0:
            return
        self.cx += s * self.dx
        for name in ('h', 'hp', 'p', 'foam'):
            a = np.roll(getattr(self, name), -s, 1)
            if s > 0:
                a[:, -s:] = 0
            else:
                a[:, :-s] = 0
            setattr(self, name, a)

    def sample(self, x, y):
        """Bilinear samples of the waves shown at world points; 0 outside the window less the sponge."""
        fx = (x - self.cx) / self.dx + self.n / 2 - 0.5
        fy = y / self.dx + self.n / 2 - 0.5
        inside = (np.abs(fx - self.n / 2) < self.n / 2 - 16) & (np.abs(fy - self.n / 2) < self.n / 2 - 16)
        fx, fy = np.clip(fx, 0, self.n - 1.001), np.clip(fy, 0, self.n - 1.001)
        i, j = np.floor(fx).astype(int), np.floor(fy).astype(int)
        u, v = fx - i, fy - j
        a = self.wave
        return inside * ((a[j, i] * (1 - u) + a[j, i + 1] * u) * (1 - v) + (a[j + 1, i] * (1 - u) + a[j + 1, i + 1] * u) * v)


def run(craft, speed):
    hull, draft = CRAFT[craft]
    first = own_cascade(0.75 * hull.cell)
    cs = {c: Follow(c) for c in range(first, 3)}
    accel = speed == 'acc'
    x, v = 0.0, 0.0
    seconds = 16.0 if accel else max(8.0, min(20.0, 300.0 / float(speed)))
    for k in range(int(seconds / sim.DT)):
        v = min(14.0 * k * sim.DT / 10.0, 14.0) if accel else float(speed)
        x += v * sim.DT
        contacts = hull.contacts(x, 0.0, 0.0, -draft, v)
        for c, cas in cs.items():
            cas.follow(x)
            local = [(px - cas.cx,) + tuple(rest) for px, *rest in contacts]
            cas.step(local if c == first else bands(local, c))
    L = hull.length
    B = max(L * 0.4, 1.5 if craft == 'jetski' else 7.5)
    xs = np.arange(-3 * L - 10, 3 * L + 10, min(0.25, L / 40))
    X, Y = np.meshgrid(x + xs, xs * 0.6)
    parts = {c: cas.sample(X, Y) for c, cas in cs.items()}
    W = sum(parts.values())
    R = X - x
    foot = (np.abs(R) < L / 2) & (np.abs(Y) < B / 2)
    ahead = (R > L / 2) & (R < L / 2 + max(L, 6)) & (np.abs(Y) < B)
    behind = R < -L / 2 - 2
    label = f'{craft} {speed}{"" if accel else " m/s"}'
    print(f'{label:16s} v={v:5.1f}: over the hull {W[foot].max():5.2f} m (mean {W[foot].mean():5.2f}), '
          f'bow {W[ahead].max():5.2f} m, wake {W[behind].max():5.2f} / {W[behind].min():5.2f} m; over the hull by '
          'cascade ' + ', '.join(f'{texel(c):g} m: {parts[c][foot].mean():.2f}' for c in parts))
    img = heights(W, max(0.5, float(np.percentile(np.abs(W), 99.5))))
    img[foot] *= 0.6
    write_png(os.path.join(os.path.dirname(os.path.abspath(__file__)), f'fast-{craft}-{speed}.png'), img[::-1])


if __name__ == '__main__':
    craft = sys.argv[1] if len(sys.argv) > 1 else 'jetski'
    if craft not in CRAFT:
        sys.exit(__doc__)
    for s in sys.argv[2:] or ['5', '13', '30', '60']:
        run(craft, s)
