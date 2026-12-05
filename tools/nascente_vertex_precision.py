# Checks NascenteVS.hlsl's chunk mapping (emulated in float32) against Nascente.Mundo (double): vertex error and the gap
# between neighbouring chunks, for three planets, chunks up to ~10 km from the spring and cameras 5 m to 4 km away.
# Usage: python tools/nascente_vertex_precision.py   (needs numpy)
import numpy as np
f32 = np.float32
rng = np.random.default_rng(1)

def norm(v): return v / np.linalg.norm(v)

def setup(planet_r, spring_alt):
    C = np.array([1.2e5, -3.4e5, 7.7e4])           # planet centre, far from the world origin like real planets
    u0 = norm(np.array([0.3, 0.8, -0.52]))
    O = C + u0 * (planet_r + spring_alt)
    D = norm(np.cross(u0, [0.1, 0.2, 0.97]))       # spring Dir, tangent
    F = np.cross(u0, D)                            # Frente = cross(up, Dir)
    R0 = np.linalg.norm(O - C)
    return C, O, D, F, R0

def mundo(C, O, D, F, R0, x, y, h):
    v = O + D * x + F * y - C
    return C + norm(v) * (R0 + h)

def vs(Pc, Lc, dirC, R0, D, F, cs, gx, gy, h):
    # exactly the HLSL, every value float32
    xy = (f32(gx) - f32(16)) * cs, (f32(gy) - f32(16)) * cs
    delta = D * xy[0] + F * xy[1]
    s = f32(np.dot(dirC, delta)); dd = f32(np.dot(delta, delta))
    L = f32(np.sqrt(Lc * Lc + f32(2) * Lc * s + dd))
    dL = (f32(2) * Lc * s + dd) / (L + Lc)
    dirMinus = (delta - dirC * dL) / L
    d = dirC + dirMinus
    return (Pc + dirMinus * R0 + d * h).astype(np.float64)

def instance(C, O, D, F, R0, cs, bx, by, cam):
    xc = (bx * 32 + 16) * cs; yc = (by * 32 + 16) * cs
    vc = (O - C) + D * xc + F * yc
    Lc = np.linalg.norm(vc); dirC = vc / Lc
    Pc = (C - cam) + dirC * R0
    return Pc.astype(f32), f32(Lc), dirC.astype(f32), f32(R0), D.astype(f32), F.astype(f32), f32(cs)

res = {}
for planet_r, alt in ((60000, 150), (120000, -40), (19000, 900)):
    C, O, D, F, R0 = setup(planet_r, alt)
    cs = 2.0
    for bx, by in ((0, 0), (-1, 3), (40, -25), (-78, 60)):       # up to ~10 km from the spring
        for cam_dist in (5.0, 300.0, 4000.0):
            centre = mundo(C, O, D, F, R0, (bx * 32 + 16) * cs, (by * 32 + 16) * cs, 0)
            cam = centre + norm(rng.normal(size=3)) * cam_dist
            inst = instance(C, O, D, F, R0, cs, bx, by, cam)
            east = instance(C, O, D, F, R0, cs, bx + 1, by, cam)
            for _ in range(60):
                gx, gy = int(rng.integers(0, 33)), int(rng.integers(0, 33))
                h = float(rng.uniform(-60, 60))
                exact = mundo(C, O, D, F, R0, (bx * 32 + gx) * cs, (by * 32 + gy) * cs, h) - cam
                got = vs(*inst, gx, gy, f32(h))
                res.setdefault(cam_dist, [0, 0]); res[cam_dist][0] = max(res[cam_dist][0], np.linalg.norm(got - exact))
                if gx == 32 or _ % 3 == 0:  # seam: corner 32 of this chunk = corner 0 of the east chunk
                    a = vs(*inst, 32, gy, f32(h)); b = vs(*east, 0, gy, f32(h))
                    res[cam_dist][1] = max(res[cam_dist][1], np.linalg.norm(a - b))
[print(f"camera {k:6.0f} m from the chunk: vertex error {v[0]*1000:.4f} mm, seam gap {v[1]*1000:.4f} mm") for k, v in sorted(res.items())]
