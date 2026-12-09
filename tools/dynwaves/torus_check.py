"""M8: checks the torus window logic of DynWavesCS.hlsl (WorldTexel, recycled texels, sponge) against a fixed
512 x 512 grid with the same physics: a boat runs 72 m while the window follows it and moves several times; inside
the window the two must agree. Prints the largest difference (5e-7 m when it was written).

    py tools/dynwaves/torus_check.py
"""
import numpy as np
G = 9.81; DT = 1/60
from sim import shader_kernel
Kq = shader_kernel()[6:, 6:]  # the shader's 7 x 7 quarter table
P = 6
offs = [(dy, dx, Kq[abs(dy), abs(dx)]) for dy in range(-P, P+1) for dx in range(-P, P+1) if dy*dy + dx*dx <= 42]

def world_texel(s, origin, N):
    base = origin - N//2
    return base + ((s - base) & (N - 1))

def cs_step(state, Ox, Oy, Pox, Poy, N, dx, alpha, visc, contacts, maxh=2.5):
    # state: (N,N,3) indexed [row y][col x]; returns new state. Faithful to DynWavesCS STEP.
    sy, sx = np.mgrid[0:N, 0:N]
    def load(oy, ox):
        yy = (sy + oy) & (N - 1); xx = (sx + ox) & (N - 1)
        same = (world_texel(xx, Ox, N) == world_texel(xx, Pox, N)) & (world_texel(yy, Oy, N) == world_texel(yy, Poy, N))
        v = state[yy, xx]
        return v * same[..., None]
    H = {}
    def hat(oy, ox):
        if (oy, ox) not in H: H[(oy, ox)] = load(oy, ox)[..., 0]
        return H[(oy, ox)]
    conv = sum(w * hat(dy, dxk) for dy, dxk, w in offs)
    here = load(0, 0); h = here[..., 0]; hp = here[..., 1]; foam = here[..., 2]
    wx = world_texel(sx, Ox, N); wy = world_texel(sy, Oy, N)
    xm = (wx - Ox + 0.5) * dx; ym = (wy - Oy + 0.5) * dx
    accel = np.zeros((N, N)); emit = np.zeros((N, N))
    for (cx, cy, r, s, ax, ay, vz, fe) in contacts:
        qx = (xm - cx) / r; qy = (ym - cy) / r; rho2 = qx*qx + qy*qy
        g = np.where(rho2 < 4, np.exp(-2*rho2) * s, 0)
        accel += (ax*qx + ay*qy + vz*(1 - 2*rho2)) * g
        emit += fe * g
    lapV = (hat(1, 0) - load(1, 0)[..., 1]) + (hat(-1, 0) - load(-1, 0)[..., 1]) + (hat(0, 1) - load(0, 1)[..., 1]) + (hat(0, -1) - load(0, -1)[..., 1]) - 4*(h - hp)
    ad = alpha * DT
    hn = (h*(2 - ad) - hp - G*DT*DT/dx*conv + accel*DT*DT + visc*lapV) / (1 + ad)
    hn = np.clip(hn, -maxh, maxh)
    base_x = Ox - N//2; base_y = Oy - N//2
    edge = np.minimum(np.minimum(wx - base_x, wy - base_y), np.minimum(base_x + N - 1 - wx, base_y + N - 1 - wy)).astype(float)
    keep = np.where(edge <= 0, 0, 1 - 0.08*np.clip((16 - edge)/16, 0, 1)**2)
    out = np.zeros_like(state)
    out[..., 0] = hn*keep; out[..., 1] = h*keep; out[..., 2] = foam*keep  # foam path checked separately
    return out

# Reference: big fixed grid (no torus), same physics, no sponge except at its own far edges.
def ref_step(h, hp, Xc, Yc, dx, alpha, visc, contacts):
    conv = sum(w * np.roll(np.roll(h, -dy, 0), -dxk, 1) for dy, dxk, w in offs)
    accel = np.zeros_like(h)
    for (cx, cy, r, s, ax, ay, vz, fe) in contacts:  # cx, cy in absolute metres here
        qx = (Xc - cx)/r; qy = (Yc - cy)/r; rho2 = qx*qx + qy*qy
        g = np.where(rho2 < 4, np.exp(-2*rho2)*s, 0)
        accel += (ax*qx + ay*qy + vz*(1 - 2*rho2))*g
    v = h - hp
    lapV = np.roll(v, -1, 0) + np.roll(v, 1, 0) + np.roll(v, -1, 1) + np.roll(v, 1, 1) - 4*v
    ad = alpha*DT
    hn = (h*(2 - ad) - hp - G*DT*DT/dx*conv + accel*DT*DT + visc*lapV)/(1 + ad)
    return np.clip(hn, -2.5, 2.5), h

N = 128; dx = 1.0; alpha = 0.15; visc = 0.001
M = 512  # reference grid, world texels [-256, 256)
yr, xr = np.mgrid[-M//2:M//2, -M//2:M//2]
Xc = (xr + 0.5)*dx; Yc = (yr + 0.5)*dx
rh = np.zeros((M, M)); rhp = np.zeros((M, M))
state = np.zeros((N, N, 3))
O = np.array([0, 0]); Pr = O.copy()
U = 8.0; boat_x, boat_y = -40.0, 5.0
for k in range(int(9/DT)):
    boat_x += U*DT
    foot = np.array([boat_x - 10, boat_y])           # the camera follows behind the boat
    f_t = foot/dx
    Pr = O.copy()
    if np.max(np.abs(f_t - O)) > 8: O = np.round(f_t).astype(int)
    cl = []; cr = []
    for i in range(6):
        for j in range(2):
            ex, ey = boat_x - 6 + i*2.5, boat_y - 1.25 + j*2.5
            cl.append((ex - O[0]*dx, ey - O[1]*dx, 2.5, 1.0, 1.0*U, 0.0, 0.0, 0.0))
            cr.append((ex, ey, 2.5, 1.0, 1.0*U, 0.0, 0.0, 0.0))
    state = cs_step(state, O[0], O[1], Pr[0], Pr[1], N, dx, alpha, visc, cl)
    rh, rhp = ref_step(rh, rhp, Xc, Yc, dx, alpha, visc, cr)
# compare over the inner part of the current window (more than 24 texels from its edge)
sy, sx = np.mgrid[0:N, 0:N]
wx = world_texel(sx, O[0], N); wy = world_texel(sy, O[1], N)
inner = (np.abs(wx - O[0]) < N//2 - 24) & (np.abs(wy - O[1]) < N//2 - 24)
ref_vals = rh[wy + M//2, wx + M//2]
err = np.abs(state[..., 0] - ref_vals)[inner]
print('window origin', O, 'max |h| ref inner', np.abs(ref_vals[inner]).max())
print('max abs diff inner', err.max(), 'mean', err.mean())
