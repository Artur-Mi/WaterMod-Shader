#!/usr/bin/env python3
"""Offline look prototype for the M8 foam rework (docs/milestones/m8-foam-bubbles.md).

Renders patches of sea with foam in linear light, tone-mapped, next to the M8 step 1 Rich foam, so the look can be judged
against reference photos before any shader work. The maths mirrors what the plan puts in WaterPS.hlsl: a lace of
warped cellular borders whose width grows with the foam density, a thickness that gives the foam a relief normal,
crevice shading and translucency, and milky water under fresh foam. numpy only.

Usage: py tools/foam/foam_look.py   -> writes foam_look.png next to this script.
"""
import os
import struct
import zlib

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))


# ---------------------------------------------------------------- output

def write_png(path, rgb):
    rgb = np.clip(rgb * 255 + 0.5, 0, 255).astype(np.uint8)
    h, w, _ = rgb.shape
    raw = b''.join(b'\x00' + rgb[y].tobytes() for y in range(h))

    def chunk(t, d):
        c = struct.pack('>I', len(d)) + t + d
        return c + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)

    png = (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0))
           + chunk(b'IDAT', zlib.compress(raw, 6)) + chunk(b'IEND', b''))
    with open(path, 'wb') as f:
        f.write(png)


def tonemap(x, exposure=1.0):
    """ACES fit (Narkowicz) and sRGB, roughly what the game's tone mapping does to mid tones."""
    x = np.maximum(x * exposure, 0)
    y = (x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14)
    y = np.clip(y, 0, 1)
    return np.where(y <= 0.0031308, 12.92 * y, 1.055 * np.power(y, 1 / 2.4) - 0.055)


# ---------------------------------------------------------------- noise (the shader has the same functions)

def _mix(x):
    x = x ^ (x >> np.uint32(16))
    x = x * np.uint32(0x7feb352d)
    x = x ^ (x >> np.uint32(15))
    x = x * np.uint32(0x846ca68b)
    return x ^ (x >> np.uint32(16))


def hash3(ix, iy, iz):
    x = ((ix * 1597334677) ^ (iy * 3812015801) ^ (iz * 2798796415)) & 0xffffffff
    a = _mix(x.astype(np.uint32))
    b = _mix(a ^ np.uint32(0x9e3779b9))
    c = _mix(b ^ np.uint32(0x85ebca6b))
    s = 1.0 / 4294967296.0
    return a * s, b * s, c * s


def worley(x, y, z):
    """Nearest two feature points of a jittered 3D lattice: F1, F2 and the vectors to them (cell units)."""
    fx0, fy0, fz0 = np.floor(x), np.floor(y), np.floor(z)
    fx, fy, fz = x - fx0, y - fy0, z - fz0
    ix, iy, iz = fx0.astype(np.int64), fy0.astype(np.int64), fz0.astype(np.int64)
    d1 = np.full(x.shape, 9.0)
    d2 = np.full(x.shape, 9.0)
    v1 = [np.zeros(x.shape) for _ in range(3)]
    v2 = [np.zeros(x.shape) for _ in range(3)]
    for ox in (-1, 0, 1):
        for oy in (-1, 0, 1):
            for oz in (-1, 0, 1):
                hx, hy, hz = hash3(ix + ox, iy + oy, iz + oz)
                dx, dy, dz = ox + hx - fx, oy + hy - fy, oz + hz - fz
                dd = dx * dx + dy * dy + dz * dz
                closer = dd < d1
                second = ~closer & (dd < d2)
                for k, dk in enumerate((dx, dy, dz)):
                    v2[k] = np.where(closer, v1[k], np.where(second, dk, v2[k]))
                    v1[k] = np.where(closer, dk, v1[k])
                d2 = np.where(closer, d1, np.where(second, dd, d2))
                d1 = np.where(closer, dd, d1)
    return np.sqrt(d1), np.sqrt(d2), v1, v2


def border(v1, v2):
    """Distance from the point to the cell border between its two nearest features (cell units)."""
    nx, ny, nz = v2[0] - v1[0], v2[1] - v1[1], v2[2] - v1[2]
    ln = np.sqrt(nx * nx + ny * ny + nz * nz) + 1e-9
    return ((v1[0] + v2[0]) * nx + (v1[1] + v2[1]) * ny + (v1[2] + v2[2]) * nz) * 0.5 / ln


JITTER = 0.7   # feature points within the middle 70 % of their cell: borders stay decided by the 27 cells checked


def lace_cells(x, y, z):
    """For each point: F1, the exact distance to its cell's border and two random numbers of its cell (cell units).
    Pass 1 finds the nearest feature in the 27 cells round the point; pass 2 measures the border against the 27 cells
    round that feature's cell (Quilez's Voronoi edges, in 3D). The shader does the same."""
    fx0, fy0, fz0 = np.floor(x), np.floor(y), np.floor(z)
    fx, fy, fz = x - fx0, y - fy0, z - fz0
    ix, iy, iz = fx0.astype(np.int64), fy0.astype(np.int64), fz0.astype(np.int64)
    lo = 0.5 - JITTER / 2
    d1 = np.full(x.shape, 9.0)
    v1 = [np.zeros(x.shape) for _ in range(3)]
    c1 = [np.zeros(x.shape, np.int64) for _ in range(3)]
    r1 = np.zeros(x.shape)
    k1 = np.zeros(x.shape)
    offs = [(ox, oy, oz) for ox in (-1, 0, 1) for oy in (-1, 0, 1) for oz in (-1, 0, 1)]
    for ox, oy, oz in offs:
        hx, hy, hz = hash3(ix + ox, iy + oy, iz + oz)
        h2, h3, _ = hash3(ix + ox + 7919, iy + oy - 3301, iz + oz + 1777)
        dx, dy, dz = ox + lo + JITTER * hx - fx, oy + lo + JITTER * hy - fy, oz + lo + JITTER * hz - fz
        dd = dx * dx + dy * dy + dz * dz
        closer = dd < d1
        for k, (dk, ok) in enumerate(((dx, ox), (dy, oy), (dz, oz))):
            v1[k] = np.where(closer, dk, v1[k])
            c1[k] = np.where(closer, ok, c1[k])
        d1 = np.where(closer, dd, d1)
        r1 = np.where(closer, h2, r1)
        k1 = np.where(closer, h3, k1)
    b = np.full(x.shape, 9.0)
    for ox, oy, oz in offs:
        cx, cy, cz = c1[0] + ox, c1[1] + oy, c1[2] + oz
        hx, hy, hz = hash3(ix + cx, iy + cy, iz + cz)
        dx, dy, dz = cx + lo + JITTER * hx - fx, cy + lo + JITTER * hy - fy, cz + lo + JITTER * hz - fz
        nx, ny, nz = dx - v1[0], dy - v1[1], dz - v1[2]
        ln2 = nx * nx + ny * ny + nz * nz
        ok = ln2 > 1e-6
        ln = np.sqrt(np.where(ok, ln2, 1.0))
        dist = ((v1[0] + dx) * nx + (v1[1] + dy) * ny + (v1[2] + dz) * nz) * 0.5 / ln
        b = np.where(ok, np.minimum(b, dist), b)
    return np.sqrt(d1), b, r1, k1


def lace_layer(x, y, z, width, radius, keep, soft, cell):
    """One layer of rounded polygonal holes: a hole is the cell minus a border band `width` wide, cut by a disc of
    `radius` x (0.75..1.25) round its feature, so it has round corners and leaves a blob where cells meet. A cell keeps
    its foam with probability `keep`. Returns the foam thickness 0..1, the distance into the foam from the nearest hole
    edge (metres, for the height), and the thin filament of the cell borders alone (for veins across other holes)."""
    f1, b, r, k = lace_cells(x, y, z)
    rad = radius * (0.75 + 0.5 * r)
    inside = np.minimum(b - width - 0.5 * soft, rad - f1)   # > 0 inside the hole; full foam on every cell border
    # A cell that keeps its foam: the nearest hole edge is across its border, in the neighbour's band.
    inside = np.where(k < keep, -(np.maximum(b, 0) + width + 0.5 * soft), inside)
    T = np.clip(0.5 - inside / soft, 0, 1)
    T = T * T * (3 - 2 * T)
    vein = np.clip(1 - b / 0.045, 0, 1)
    return T, np.maximum(-inside, 0) * cell, vein * vein


def holes(x, y, z, radius, var, keep):
    """Signed distance (cell units) to the nearest round hole edge, positive in the foam. One hole per jittered cell,
    radius `radius` x (1 +- var) at random; a cell keeps its foam (no hole) with probability `keep`. Holes may reach
    across cell borders, so the foam left between them is a lace of filaments with blobs where three cells meet."""
    fx0, fy0, fz0 = np.floor(x), np.floor(y), np.floor(z)
    fx, fy, fz = x - fx0, y - fy0, z - fz0
    ix, iy, iz = fx0.astype(np.int64), fy0.astype(np.int64), fz0.astype(np.int64)
    e = np.full(x.shape, 9.0)
    for ox in (-1, 0, 1):
        for oy in (-1, 0, 1):
            for oz in (-1, 0, 1):
                hx, hy, hz = hash3(ix + ox, iy + oy, iz + oz)
                dx, dy, dz = ox + hx - fx, oy + hy - fy, oz + hz - fz
                h2, _, _ = hash3(ix + ox + 7919, iy + oy - 3301, iz + oz + 1777)
                r = radius * (1 - var + 2 * var * h2)
                r = np.where(hz < keep, -9.0, r)       # no hole in this cell
                e = np.minimum(e, np.sqrt(dx * dx + dy * dy + dz * dz) - r)
    return e


def vnoise(x, y, z=0.0):
    """Smooth value noise in [-1, 1]."""
    z = np.broadcast_to(z, x.shape)
    x0, y0, z0 = np.floor(x), np.floor(y), np.floor(z)
    fx, fy, fz = x - x0, y - y0, z - z0
    ux, uy, uz = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy), fz * fz * (3 - 2 * fz)
    ix, iy, iz = x0.astype(np.int64), y0.astype(np.int64), z0.astype(np.int64)
    out = 0
    for ox in (0, 1):
        for oy in (0, 1):
            for oz in (0, 1):
                h = hash3(ix + ox, iy + oy, iz + oz)[0] * 2 - 1
                w = (ux if ox else 1 - ux) * (uy if oy else 1 - uy) * (uz if oz else 1 - uz)
                out = out + h * w
    return out


def smoothstep(a, b, x):
    t = np.clip((x - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def blur(a, sigma_px):
    """Three box blurs: close to a Gaussian."""
    r = max(int(sigma_px * 0.9), 1)
    k = np.ones(2 * r + 1) / (2 * r + 1)
    for _ in range(3):
        a = np.apply_along_axis(lambda m: np.convolve(m, k, mode='same'), 0, a)
        a = np.apply_along_axis(lambda m: np.convolve(m, k, mode='same'), 1, a)
    return a


def normalize(v):
    return v / np.linalg.norm(v, axis=-1, keepdims=True)


# ---------------------------------------------------------------- foam

def lace(X, Y, d, t=0.0):
    """Foam for density d: thickness 0..1 and height (m). Rounded polygonal holes in two sizes: dense, fresh foam is a
    sheet with a few small holes; as it thins the holes grow and press against each other until only filaments of
    fairly even width are left, with blobs where they meet and thin veins across the holes; old foam then breaks into
    streaks and islands. The height grows with the distance from the nearest hole edge and levels off: rounded
    mounds on thick foam, low filaments. Warped so nothing looks like a lattice; lumpy on top."""
    dc = np.clip(d, 0, 1.5)
    thin = 1 - np.clip(dc / 1.25, 0, 1)                    # 0 = fresh dense sheet, 1 = almost gone
    wx = 0.32 * vnoise(X / 1.2, Y / 1.2, 0.3 + t * 0.01) + 0.1 * vnoise(X / 0.4, Y / 0.4, 4.1)
    wy = 0.32 * vnoise(X / 1.2 + 17.1, Y / 1.2 - 9.3, 0.7 + t * 0.01) + 0.1 * vnoise(X / 0.4 - 3.3, Y / 0.4 + 8.8, 2.9)
    Xw, Yw = X + wx, Y + wy
    vary = 0.55 + 0.9 * (0.5 + 0.5 * vnoise(X / 0.5, Y / 0.5, 8.8))      # filaments thicker and thinner along their length
    # Big holes, cells ~1 m.
    cb = 1.0
    Tb, eb, _ = lace_layer(Xw / cb, Yw / cb, np.full_like(X, 0.37 + t * 0.02),
                           (0.018 + 0.5 * (1 - thin) ** 2.2) * vary, 0.12 + 0.85 * thin, 0.5 * (1 - thin) ** 2, 0.05, cb)
    # Small holes, cells ~0.3 m: perforate the thick foam; their borders alone are the veins across the big holes.
    cs = 0.3
    Ts, es, vein = lace_layer((Xw + 0.06 * wy) / cs, (Yw + 0.06 * wx) / cs, np.full_like(X, 5.71 + t * 0.06),
                              (0.02 + 0.3 * (1 - thin) ** 2) * vary, 0.2 + 0.7 * thin, 0.25 * (1 - thin), 0.1, cs)
    veins = vein * smoothstep(-0.1, 0.5, vnoise(X / 1.5, Y / 1.5, 6.4)) * 0.6 * smoothstep(0.1, 0.4, thin)
    T = np.maximum(Tb * Ts, veins)
    e = np.minimum(eb, es)
    # Streams: old foam gathers in meandering bands a few metres apart (the water's surface currents).
    br = vnoise(X / 2.4, Y / 2.4, 5.0) * 0.55 + vnoise(X / 0.8, Y / 0.8, 9.0) * 0.3 + vnoise(X / 0.3, Y / 0.3, 2.0) * 0.15
    keep = smoothstep(-0.6, -0.1, br - thin * 0.75 + 0.4) * (1 - 0.4 * thin)
    lumps = 0.55 + 0.3 * (0.5 + 0.5 * vnoise(X / 0.25, Y / 0.25, 3.7)) + 0.15 * (0.5 + 0.5 * vnoise(X / 0.07, Y / 0.07, 1.9))
    fade = np.clip(dc * 8, 0, 1)
    T = T * keep * lumps * fade
    # Height: up from each hole edge over ~20 cm, then level; thick fresh foam piles higher.
    hmax = 0.03 + 0.09 * (1 - thin)
    h = hmax * smoothstep(0.0, 0.22, e) ** 0.7 * keep * fade * (0.6 + 0.4 * lumps)
    return T, h


def micro_bubbles(X, Y, cell=0.035):
    """Froth: 1 on bubble walls, lower in a bubble's clear middle. Two bubble sizes."""
    a1, a2, _, _ = worley(X / cell, Y / cell, np.full_like(X, 2.2))
    b1, b2, _, _ = worley(X / (cell * 0.4), Y / (cell * 0.4), np.full_like(X, 7.3))
    wall_a = 1 - smoothstep(0.0, 0.18, a2 - a1)
    wall_b = 1 - smoothstep(0.0, 0.25, b2 - b1)
    return np.clip(0.55 + 0.3 * wall_a + 0.25 * wall_b, 0, 1)


def old_rich_coverage(X, Y, d):
    """M8 step 1 FoamBubbles (WaterPS.hlsl): cellular holes in a sheet, as built. Cells 3/m, warp 0.3/m, fine 7/m."""
    dd = np.clip(d, 0, 1)
    wx = vnoise(X * 0.3, Y * 0.3, 0.3)
    wy = vnoise(X * 0.3 + 17.1, Y * 0.3 - 9.3, 0.7)
    f1, _, _, _ = worley(X * 3 + 0.6 * wx, Y * 3 + 0.6 * wy, np.full_like(X, 0.37))
    f2, _, _, _ = worley(X * 7 + 0.6 * 2.3 * wx, Y * 7 + 0.6 * 2.3 * wy, np.full_like(X, 1.9))
    hole = 0.7 + (0.05 - 0.7) * np.clip(dd * 1.6, 0, 1)
    sheet = smoothstep(hole - 0.12, hole + 0.08, f1)
    fine = smoothstep(hole * 0.9 - 0.1, hole * 0.9 + 0.1, f2)
    return np.clip(sheet * (1 + (fine - 1) * 0.6) * np.clip(dd * 3, 0, 1), 0, 1)


# ---------------------------------------------------------------- lighting (linear, the game's units roughly)

SUN_DIR = normalize(np.array([-0.55, 0.35, 0.76]))      # ~50 degrees up
SUN = np.array([1.0, 0.96, 0.88]) * 3.2                 # irradiance on a surface facing the sun
SKY = np.array([0.50, 0.62, 0.85]) * 0.75               # sky irradiance on a level surface
FOAM_ALBEDO = 0.9


class Sea:
    def __init__(self, scatter, absorption):
        self.scatter = np.array(scatter)        # ScatterColor
        self.absorption = np.array(absorption)  # per metre


TEAL = Sea([0.006, 0.030, 0.034], [0.55, 0.14, 0.12])         # dark open sea (photo 1)
TURQUOISE = Sea([0.012, 0.090, 0.100], [0.45, 0.065, 0.05])   # clear sunny water (photo 2)


def water_normal(X, Y, rough):
    h = rough * (0.02 * vnoise(X / 0.7, Y / 0.7, 1.3) + 0.008 * vnoise(X / 0.22, Y / 0.22, 7.7)
                 + 0.003 * vnoise(X / 0.08, Y / 0.08, 3.1))
    px = X[0, 1] - X[0, 0]
    gy, gx = np.gradient(h, px)
    return normalize(np.stack([-gx, -gy, np.ones_like(h)], -1)), h


def water_colour(sea, n, V):
    body_light = SUN * SUN_DIR[2] / np.pi + SKY / np.pi
    body = sea.scatter * body_light
    F = 0.02 + 0.98 * (1 - np.clip(np.sum(n * V, -1), 0, 1)) ** 5
    sky_radiance = SKY / np.pi * 1.3
    R = 2 * np.sum(n * V, -1, keepdims=True) * n - V
    glint = np.clip(np.sum(R * SUN_DIR, -1), 0, 1) ** 400 * 40
    return body + F[..., None] * (sky_radiance + glint[..., None] * SUN / 3.2)


def foam_above_new(X, Y, d, sea, rough=1.0, fresh=None, height=0.05, sun_dir=None):
    """The planned look from above."""
    V = normalize(np.array([0.1, -0.25, 0.96]))
    n_w, _ = water_normal(X, Y, rough)
    T, hf = lace(X, Y, d)
    micro = micro_bubbles(X, Y)
    px = X[0, 1] - X[0, 0]
    # Relief: the foam's own height; the froth adds a little roughness on top.
    h = hf * height / 0.05 + 0.005 * T * micro
    gy, gx = np.gradient(h, px)
    n_f = normalize(n_w + np.stack([-gx, -gy, np.zeros_like(h)], -1))
    # Wrapped diffuse (light spreads through the froth), crevices darker, the froth's dark bubble middles.
    L = SUN_DIR if sun_dir is None else sun_dir
    wrap = 0.25
    diff = np.clip((np.sum(n_f * L, -1) + wrap) / (1 + wrap), 0, 1)
    ao = 0.35 + 0.65 * np.clip(T / 0.9, 0, 1) ** 0.7
    alb = FOAM_ALBEDO * (0.78 + 0.22 * micro)
    lit = alb[..., None] * (SUN * diff[..., None] * (0.55 + 0.45 * ao[..., None]) + SKY * ao[..., None]) / np.pi
    # Translucent where thin: the water shows through the edges of the lace.
    alpha = 1 - np.exp(-3.2 * T * (0.8 + 0.2 * micro))
    # Milky water under fresh foam: bubbles a few decimetres down, seen through the water above them.
    fresh = d if fresh is None else fresh
    under = blur(T * np.clip(fresh, 0, 1.2), 0.07 / px) * 1.1
    m = 1 - np.exp(-2.2 * under)
    depth = 0.5
    bubble = FOAM_ALBEDO * (SUN * SUN_DIR[2] + SKY) / np.pi * np.exp(-sea.absorption * depth * 2)
    water = water_colour(sea, n_w, V)
    body_light = SUN * SUN_DIR[2] / np.pi + SKY / np.pi
    water = water - sea.scatter * body_light * m[..., None] + bubble * 0.55 * m[..., None]
    return water * (1 - alpha[..., None]) + lit * alpha[..., None]


def foam_above_old(X, Y, d, sea, rough=1.0):
    """M8 step 1 Rich foam: coverage blended to a flat diffuse white."""
    V = normalize(np.array([0.1, -0.25, 0.96]))
    n_w, _ = water_normal(X, Y, rough)
    cov = old_rich_coverage(X, Y, d)
    lit = 0.75 * (SUN * SUN_DIR[2] + SKY) / np.pi
    water = water_colour(sea, n_w, V)
    return water * (1 - cov[..., None]) + lit * cov[..., None]


def foam_below(X, Y, d, sea, new=True, depth=3.0):
    """Looking straight up at the surface from `depth` metres under it: the bright window, the foam in it."""
    # Light arriving at the underside of the surface from above (sun and sky through the surface).
    down = (SUN * SUN_DIR[2] + SKY) * 0.95
    window = down / np.pi * 2.2  # the bright sky seen through Snell's window, roughly
    fog = np.exp(-(sea.absorption + 0.04) * depth)
    inscatter = sea.scatter * down / np.pi * (1 - fog) * 2.0
    if new:
        T, _ = lace(X, Y, d)
        micro = micro_bubbles(X, Y)
        tau = 3.2 * T * (0.8 + 0.2 * micro)
        # Thin foam glows, thick foam blocks: diffuse transmission of a scattering slab, ~1 / (1 + 0.75 tau).
        through = np.exp(-tau)[..., None] * window + (1 - np.exp(-tau))[..., None] * (down / np.pi) / (1 + 0.75 * tau)[..., None] * 0.9
        px = X[0, 1] - X[0, 0]
        cloud = blur(T * np.clip(d, 0, 1.2), 0.12 / px)
        m = 1 - np.exp(-0.3 * cloud)
        bubble = FOAM_ALBEDO * down / np.pi * np.exp(-sea.absorption * 0.6) * 0.6
        seen = through * fog * (1 - m[..., None]) + bubble * m[..., None] * np.sqrt(fog)
    else:
        cov = old_rich_coverage(X, Y, d)
        lit = 0.5 * 0.75 * down / np.pi
        seen = (window * (1 - cov[..., None]) + lit * cov[..., None]) * fog
    return seen + inscatter


# ---------------------------------------------------------------- scenes

def grid(width_m, w_px, h_px, x0=0.0, y0=0.0):
    px = width_m / w_px
    X, Y = np.meshgrid(x0 + np.arange(w_px) * px, y0 + np.arange(h_px) * px)
    return X, Y


def density_wake_edge(X, Y):
    """Photo 1: a fresh, dense foam field (bottom left) whose edge breaks into lace and streaks. Panel 6 x 4 m."""
    s = Y / 4.0 - 0.55 * X / 6.0 + 0.1
    edge = 0.5 + 0.1 * vnoise(X / 2.2, Y / 2.2, 3.3) + 0.05 * vnoise(X / 0.7, Y / 0.7, 6.6)
    return 1.5 * smoothstep(edge - 0.05, edge + 0.3, s) + 0.3 * smoothstep(edge - 0.3, edge - 0.02, s)


def density_aged(X, Y):
    """Photo 2: older foam all over: a lace with big open holes."""
    return 0.36 + 0.14 * vnoise(X / 3.0, Y / 3.0, 1.1) + 0.06 * vnoise(X / 1.0, Y / 1.0, 2.2)


def density_whitewater(X, Y):
    """Photo 4: dense whitewater after a breaking wave: thick foam with holes of mixed sizes."""
    return 0.78 + 0.16 * vnoise(X / 2.5, Y / 2.5, 7.7) + 0.08 * vnoise(X / 0.9, Y / 0.9, 1.4)


def label(img, text_rows):
    """No font here: a thin dark bar at the top of each panel keeps them apart."""
    img[:3] = 0.0
    img[:, :3] = 0.0
    return img


def main():
    W, H = 640, 427
    panels = []
    X, Y = grid(6.0, W, H)
    dA = density_wake_edge(X, Y)
    print('panel 1/6: current Rich foam, fresh field')
    panels.append(tonemap(foam_above_old(X, Y, dA, TEAL, rough=1.6), 1.1))
    print('panel 2/6: planned foam, fresh field')
    panels.append(tonemap(foam_above_new(X, Y, dA, TEAL, rough=1.6), 1.1))
    dB = density_aged(X, Y)
    print('panel 3/6: planned foam, aged lace')
    panels.append(tonemap(foam_above_new(X, Y, dB, TURQUOISE, rough=0.8, fresh=dB * 0.6), 1.1))
    print('panel 4/6: current foam from below')
    panels.append(tonemap(foam_below(X, Y, dA, TEAL, new=False), 1.0))
    print('panel 5/6: planned foam from below')
    panels.append(tonemap(foam_below(X, Y, dA, TEAL, new=True), 1.0))
    print('panel 6/6: planned foam, dense whitewater, low sun from the left')
    dC = density_whitewater(X, Y)
    low_sun = normalize(np.array([-0.75, 0.2, 0.62]))
    panels.append(tonemap(foam_above_new(X, Y, dC, TEAL, rough=1.6, fresh=dC, sun_dir=low_sun), 1.1))
    rows = [np.concatenate(panels[0:3], 1), np.concatenate(panels[3:6], 1)]
    img = np.concatenate(rows, 0)
    for p in range(1, 3):
        img[:, p * W - 1:p * W + 1] = 0
    img[H - 1:H + 1] = 0
    out = os.path.join(HERE, 'foam_look.png')
    write_png(out, img)
    print('wrote', out)


if __name__ == '__main__':
    main()
