#!/usr/bin/env python3
"""Offline look prototype for the M8 bubble plumes (docs/milestones/m8-foam-bubbles.md).

A character plunges into the sea at an angle. It carries the air it dragged under and lets it go along its path, so a
trail of bubbles follows it down; the bubbles then rise, spread and dissolve, as the planned 3D bubble volume does
(same step: rise, spread, dissolve, emitters). Rendered from the side, under water, by a ray march like the planned
volume pass, with the near bubbles drawn as sparkles. numpy only.

Usage: py tools/foam/bubble_plume.py   -> writes bubble_plume.png next to this script.
"""
import os

import numpy as np

from foam_look import write_png, tonemap, vnoise

HERE = os.path.dirname(os.path.abspath(__file__))

DX = 0.125                     # texel (m)
NX, NY, NZ = 80, 40, 64        # along the dive, across, depth (z = 0 at the surface, down positive)
DT = 1 / 30
RISE = 0.3                     # bubble rise speed (m/s)
SPREAD = 0.04                  # turbulent spreading (m^2/s)
LIFE = 6.0                     # dissolve time (s)
RELEASE = 0.6                  # time constant of the carried air's release (s)

ABSORPTION = np.array([0.45, 0.07, 0.06])     # per metre
SCATTER = np.array([0.012, 0.09, 0.10])       # water body albedo-ish (ScatterColor)
SUN = np.array([1.0, 0.96, 0.88]) * 3.2
SKY = np.array([0.50, 0.62, 0.85]) * 0.75


def diver(t):
    """The character: enters at x = 4 m at 7 m/s down and 3 m/s along, slowed by the water."""
    k = 1.6
    v0 = np.array([3.0, 0.0, 7.0])
    p0 = np.array([2.0, NY * DX / 2, 0.0])
    s = (1 - np.exp(-k * t)) / k
    return p0 + v0 * s, v0 * np.exp(-k * t)


def step(rho, emit):
    # Rise: shift up by RISE dt (semi-Lagrangian, linear between texels).
    sh = RISE * DT / DX
    up = np.roll(rho, -1, axis=2)
    up[:, :, -1] = 0
    rho = rho * (1 - sh) + up * sh
    rho[:, :, 0] *= 0.6                                  # bubbles reaching the surface leave (they make foam there)
    # Spread.
    q = np.pad(rho, 1)                                   # nothing outside the volume
    lap = (q[2:, 1:-1, 1:-1] + q[:-2, 1:-1, 1:-1] + q[1:-1, 2:, 1:-1] + q[1:-1, :-2, 1:-1]
           + q[1:-1, 1:-1, 2:] + q[1:-1, 1:-1, :-2] - 6 * rho)
    rho = rho + SPREAD * DT / (DX * DX) * lap
    # Dissolve, then add this step's air.
    return rho * np.exp(-DT / LIFE) + emit


def splat(pos, radius, amount):
    """A soft sphere of bubbles (amount = volume fraction x m^3, spread over the sphere)."""
    gx, gy, gz = np.meshgrid((np.arange(NX) + 0.5) * DX, (np.arange(NY) + 0.5) * DX, (np.arange(NZ) + 0.5) * DX,
                             indexing='ij')
    d2 = (gx - pos[0]) ** 2 + (gy - pos[1]) ** 2 + (gz - pos[2]) ** 2
    w = np.exp(-d2 / (radius * radius))
    return w * amount / max(w.sum() * DX ** 3, 1e-9)


def render(rho, t):
    """Side view through the volume (looking along y), with water in front and behind."""
    # Light reaching each texel: sun and sky through the water above it and the bubbles above it.
    depth = (np.arange(NZ) + 0.5) * DX
    # Clumps: the march multiplies the density by fine noise that rises with the bubbles (sub-texel detail).
    gx, gy, gz = np.meshgrid((np.arange(NX) + 0.5) * DX, (np.arange(NY) + 0.5) * DX, (np.arange(NZ) + 0.5) * DX,
                             indexing='ij')
    zr = gz + RISE * t
    c = np.clip(0.5 + 0.5 * vnoise(gx / 0.3, zr / 0.3, gy / 0.3) + 0.35 * vnoise(gx / 0.1, zr / 0.1, gy / 0.1), 0, 1.2)
    rho = rho * (0.05 + 2.2 * c * c)
    sigma_b = 120.0 * rho                               # extinction per metre: 1.5 x void fraction / bubble radius (~2 mm)
    above = np.cumsum(sigma_b, axis=2) * DX - sigma_b * DX * 0.5
    down = (SUN * 0.75 + SKY)[None, None, None, :] * np.exp(-ABSORPTION[None, None, None, :] * depth[None, None, :, None])
    down = down * np.exp(-0.08 * above)[..., None]       # light diffuses through the cloud: soft self-shadow
    # March along y (towards the camera at y = 0), 3 m of water before the volume.
    ext = ABSORPTION + 0.04
    T = np.ones((NX, NZ, 3))
    L = np.zeros((NX, NZ, 3))
    water_in = SCATTER * (SUN * 0.75 + SKY) / np.pi
    for j in range(NY - 1, -1, -1):
        sb = sigma_b[:, j, :][..., None]
        tw = np.exp(-ext * DX)
        tb = np.exp(-sb * DX)
        # Bubbles scatter almost everything they stop (albedo 0.95), a little brighter towards the light above.
        Lb = 0.95 * down[:, j, :, :] / np.pi * 1.3
        Lw = water_in * np.exp(-ABSORPTION * depth[None, :, None])
        L = L * tw * tb + (Lb * (1 - tb) + Lw * (1 - tw)) * 1.0
        T = T * tw * tb
    # Background: deep water.
    bg = water_in * np.exp(-ABSORPTION * depth[None, :, None]) * 1.5
    L = L + T * bg
    front = 1.5
    tf = np.exp(-ext * front)
    L = L * tf + water_in * np.exp(-ABSORPTION * depth[None, :, None]) * (1 - tf)
    # Sparkles: single bubbles, more where the cloud is dense (the shader finds them by walking a fine grid near the
    # camera; here random pixels).
    rng = np.random.default_rng(int(t * 1000) + 7)
    near = (1 - np.exp(-sigma_b[:, :20, :].sum(axis=1) * DX * 0.5))
    img = np.transpose(L, (1, 0, 2))                    # rows = depth
    up = 8
    img = np.repeat(np.repeat(img, up, 0), up, 1)
    nearu = np.repeat(np.repeat(near.T, up, 0), up, 1)
    p = np.clip(nearu * 0.12, 0, 0.12)
    dots = rng.random(nearu.shape) < p
    dots = dots | np.roll(dots, 1, 0) | np.roll(dots, 1, 1)    # 2 x 2 pixel bubbles
    lit = (SUN * 0.75 + SKY) / np.pi * 1.6 * np.exp(-ABSORPTION * np.repeat(depth, up)[:, None, None] * 0.5)
    img = np.where(dots[..., None], img + lit[:, 0:1, :] * 1.6, img)
    return img


def main():
    rho = np.zeros((NX, NY, NZ))
    air = 0.0
    shots = {0.4: None, 1.2: None, 2.5: None, 5.0: None}
    t = 0.0
    entered = False
    while t < 5.0 + 1e-6:
        pos, vel = diver(t)
        emit = 0
        if not entered and pos[2] > 0:
            entered = True
            air = 0.12                                  # m^3 of air dragged under (k r^2 v for a body at 7 m/s)
            emit = splat(pos + np.array([0, 0, 0.3]), 0.5, 0.05)  # the cavity at the entry point
        if entered:
            out = air * (1 - np.exp(-DT / RELEASE))
            air -= out
            emit = emit + splat(pos, 0.2 + 0.05 * np.linalg.norm(vel), out)
        rho = step(rho, emit)
        t += DT
        for k in shots:
            if shots[k] is None and t >= k - 1e-6:
                print('t =', k)
                shots[k] = render(rho, k)
    panels = [tonemap(shots[k], 1.4) for k in sorted(shots)]
    for p in panels:
        p[:2] = 1.0                                     # the surface line
    img = np.concatenate([np.concatenate(panels[:2], 1), np.concatenate(panels[2:], 1)], 0)
    w = panels[0].shape[1]
    img[:, w - 1:w + 1] = 0
    img[panels[0].shape[0] - 1:panels[0].shape[0] + 1] = 0
    out = os.path.join(HERE, 'bubble_plume.png')
    write_png(out, img)
    print('wrote', out)


if __name__ == '__main__':
    main()
