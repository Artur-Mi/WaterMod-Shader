"""M8: test scenes for the dynamic waves (sim.py), written as top-down PNGs next to this file.

    py tools/dynwaves/scenes.py boat [speed m/s]     20 x 7.5 m hull on the 1 m cascade
    py tools/dynwaves/scenes.py ship [speed m/s]     60 x 15 m hull on the 4 m cascade
    py tools/dynwaves/scenes.py turn                 the 20 m boat turning at 0.25 rad/s
    py tools/dynwaves/scenes.py splash               a character (1.0 m) falling in at 6 m/s, 0.25 m cascade, 4 times
Each picture: left the lit surface, right with the foam. Prints the largest height.
"""
import os
import sys
import numpy as np
from sim import Cascade, DT, foam_rate
from png import write_png, lit

HERE = os.path.dirname(os.path.abspath(__file__))


def hull(length, width, cell):
    nx, ny = max(1, round(length / cell)), max(1, round(width / cell))
    return [((i - (nx - 1) / 2) * cell, (j - (ny - 1) / 2) * cell) for i in range(nx) for j in range(ny)]


def run_hull(name, length, width, cell, dx, damping, speed, turn_rate=0.0, seconds=None):
    c = Cascade(256, dx, damping)
    body = hull(length, width, cell)
    size = 256 * dx
    x, y, heading = -0.42 * size, (-0.25 * size if turn_rate else 0.0), 0.0
    seconds = seconds or 0.72 * size / speed
    r = cell * 0.75 if cell > 2.5 else cell
    for k in range(int(seconds / DT)):
        t = k * DT
        omega = turn_rate if 5 < t < 11 else 0.0
        heading += omega * DT
        ch, sh = np.cos(heading), np.sin(heading)
        x += speed * ch * DT
        y += speed * sh * DT
        contacts = []
        for ox, oy in body:
            px, py = x + ox * ch - oy * sh, y + ox * sh + oy * ch
            ux, uy = speed * ch - omega * (py - y), speed * sh + omega * (px - x)
            contacts.append((px, py, r, 1.0, ux, uy, 0.0, foam_rate(np.hypot(ux, uy), 0.0)))
        c.step(contacts)
    print(f'{name}: largest height {np.abs(c.h).max():.3f} m, foam {c.foam.max():.2f}')
    write_png(os.path.join(HERE, f'{name}.png'), np.concatenate([lit(c.h, dx), lit(c.h, dx, c.foam)], 1)[::-1])


def splash():
    c = Cascade(256, 0.25, 0.05)
    r, y, w = 1.0, 2.0, -6.0
    frames = []
    for k in range(int(4.0 / DT) + 1):
        if y < 0:
            w *= np.exp(-DT * 3)
        y += w * DT
        s = max(0.0, 1 - abs(y) / (1.5 * r))
        c.step([(0.0, 0.0, r, s, 0.0, 0.0, w, foam_rate(0, w))])
        if k in [int(t / DT) for t in (0.3, 1.0, 2.0, 4.0)]:
            q = 32
            im = lit(c.h[128 - q:128 + q, 128 - q:128 + q], 0.25, c.foam[128 - q:128 + q, 128 - q:128 + q], exag=3)
            frames.append(np.kron(im, np.ones((4, 4, 1))))
            print(f'splash t={k * DT:.1f}s largest height {np.abs(c.h).max():.3f} m')
    write_png(os.path.join(HERE, 'splash.png'), np.concatenate(frames, 1)[::-1])


if __name__ == '__main__':
    scene = sys.argv[1] if len(sys.argv) > 1 else 'boat'
    speed = float(sys.argv[2]) if len(sys.argv) > 2 else None
    if scene == 'boat':
        run_hull('boat', 20, 7.5, 2.5, 1.0, 0.15, speed or 10.0)
    elif scene == 'ship':
        run_hull('ship', 60, 15, 5.0, 4.0, 0.06, speed or 12.0)
    elif scene == 'turn':
        run_hull('turn', 20, 7.5, 2.5, 1.0, 0.15, speed or 9.0, turn_rate=0.25, seconds=17)
    elif scene == 'splash':
        splash()
    else:
        sys.exit(__doc__)
