"""M8: a numpy model of one dynamic-waves cascade, the maths of ClientPlugin/Shaders/DynWavesCS.hlsl (step mode) on a
fixed grid, for trying constants offline. The kernel is read from the shader file itself; the pushes use the constants
of ClientPlugin/Render/DynamicWaves.cs. Periodic FFT convolution, so keep the action away from the edges (the sponge
does the rest). Used by scenes.py; see README.md.

legacy=True gives the maths before the hull fix (M8 fix, 2026-12-09), for before/after pictures: the iWave damping
form (which also pulls every height back to 0, a spring that made all waves longer than a few metres swing at the same
period) and no pressure from the hulls.
"""
import os
import re
import numpy as np

G = 9.81
DT = 1 / 60
HORIZONTAL_PUSH = 1.0   # DynamicWaves.HorizontalPush
VERTICAL_PUSH = 2.1     # DynamicWaves.VerticalPush
PRESSURE_PUSH = 0.5     # DynamicWaves.PressurePush
BAND_TEXELS = 9.0       # DynWavesCS.hlsl: the pressure's band edge (texels)
MAX_HEIGHT = 2.5        # DynamicWaves.MaxHeight
SHADER = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'ClientPlugin', 'Shaders', 'DynWavesCS.hlsl')


def shader_kernel():
    """The 13 x 13 kernel of DynWavesCS.hlsl, from its 7 x 7 quarter table."""
    text = open(SHADER, encoding='utf-8-sig').read()
    body = text.split('static const float Kernel[7][7] =', 1)[1].split('};', 1)[0]
    q = np.array([float(v) for v in re.findall(r'-?\d+\.\d+', body)]).reshape(7, 7)
    k = np.zeros((13, 13))
    for dy in range(-6, 7):
        for dx in range(-6, 7):
            if dy * dy + dx * dx <= 42:
                k[6 + dy, 6 + dx] = q[abs(dy), abs(dx)]
    return k


class Cascade:
    """dx: texel (m); damping: 1/s (DynamicWaves.Damping); foam_life: s (FoamLife).

    State: h the true height of the water (m), hp the same one step earlier, p the pressure head of the hulls (m of
    water) at h's time, foam. The waves (what the shaders draw) are h + p: under a hull at rest h settles at -p and the
    waves are flat.
    """

    def __init__(self, n, dx, damping, foam_life=25.0, viscosity=0.001, legacy=False):
        self.n, self.dx, self.damping, self.viscosity, self.legacy = n, dx, damping, viscosity, legacy
        kernel = shader_kernel()
        padded = np.zeros((n, n))
        for dy in range(-6, 7):
            for dxk in range(-6, 7):
                padded[dy % n, dxk % n] = kernel[6 + dy, 6 + dxk]
        self.kernel_f = np.fft.rfft2(padded)
        self.h = np.zeros((n, n))
        self.hp = np.zeros((n, n))
        self.p = np.zeros((n, n))
        self.foam = np.zeros((n, n))
        self.decay = np.exp(-DT / foam_life)
        self.diffusion = min(0.3 * DT / (dx * dx), 0.2)
        i = np.arange(n)
        edge = np.minimum.outer(np.minimum(i, n - 1 - i), np.minimum(i, n - 1 - i)).astype(float)
        self.keep = np.where(edge <= 0, 0, 1 - 0.08 * np.clip((16 - edge) / 16, 0, 1) ** 2)
        x = (i + 0.5 - n / 2) * dx
        self.X, self.Y = np.meshgrid(x, x)

    @property
    def wave(self):
        """What the shaders draw (ShownWaves): the height of the waves over the swell (m). The pressure head hides the
        dent it presses, up to |p| in its own direction, and never lifts the water above its height (a fast hull
        outruns its dent; legacy: h + p, which put the water it displaces on top of it)."""
        if self.legacy:
            return self.h + self.p
        return self.h + np.clip(-self.h, np.minimum(self.p, 0), np.maximum(self.p, 0))

    def pushes(self, contacts):
        """contacts: (x, y, r, s, ux, uy, w, foam[, volume, ...]) in metres, m/s, foam per second, m^3; r raised to 2.5
        texels; ux, uy the horizontal velocity that pushes as a dipole (0 for hulls). volume: the water the piece displaces, pressed down as a pressure head of the same volume, minus the
        same head spread over R^2 = r^2 + (BAND_TEXELS dx)^2: only the waves this cascade runs well (the longer ones
        go to a coarser cascade, see scenes.bands)."""
        accel = np.zeros_like(self.h)
        emit = np.zeros_like(self.h)
        press = np.zeros_like(self.h)
        if len(contacts) == 0:
            return accel, emit, press
        a = np.array([tuple(c[:8]) + ((c[8],) if len(c) > 8 else (0.0,)) for c in contacts], dtype=float)
        x, y, r, s, ux, uy, w, foam, volume = a.T
        if self.legacy:
            volume = volume * 0
        r = np.maximum(r, 2.5 * self.dx)
        vz = VERTICAL_PUSH * w * np.abs(w) / r
        amp = PRESSURE_PUSH * volume / (np.pi * r * r / 2)
        big = np.sqrt(r * r + (BAND_TEXELS * self.dx) ** 2)
        reach = np.where(amp != 0, 2 * big, 2 * r)
        # All contacts at once over their common bounding box (the shader culls per tile; the sum is the same).
        n, dx, x0 = self.n, self.dx, self.X[0, 0]
        i0 = max(int(np.floor((np.min(x - reach) - x0) / dx)), 0)
        i1 = min(int(np.ceil((np.max(x + reach) - x0) / dx)) + 1, n)
        j0 = max(int(np.floor((np.min(y - reach) - x0) / dx)), 0)
        j1 = min(int(np.ceil((np.max(y + reach) - x0) / dx)) + 1, n)
        if i0 >= i1 or j0 >= j1:
            return accel, emit, press
        X = self.X[j0:j1, i0:i1]
        Y = self.Y[j0:j1, i0:i1]
        for k in range(0, len(a), 64):
            sl = slice(k, k + 64)
            col = lambda v: v[sl, None, None]
            qx = (X[None] - col(x)) / col(r)
            qy = (Y[None] - col(y)) / col(r)
            rho2 = qx * qx + qy * qy
            g = np.where(rho2 < 4, np.exp(-2 * rho2), 0)
            accel[j0:j1, i0:i1] += ((HORIZONTAL_PUSH * (col(ux) * qx + col(uy) * qy) + col(vz) * (1 - 2 * rho2)) * g * col(s)).sum(0)
            emit[j0:j1, i0:i1] += (col(foam) * g * col(s)).sum(0)
            rho2b = rho2 * (col(r) / col(big)) ** 2
            gb = np.where(rho2b < 4, np.exp(-2 * rho2b), 0) * (col(r) / col(big)) ** 2
            press[j0:j1, i0:i1] += (col(amp) * (g - gb)).sum(0)
        return accel, emit, press

    def step(self, contacts=()):
        accel, emit, press = self.pushes(contacts)
        h, hp, p = self.h, self.hp, self.p
        wave = h + p
        conv = np.fft.irfft2(np.fft.rfft2(wave) * self.kernel_f, s=h.shape)
        v = h - hp
        lap_v = np.roll(v, 1, 0) + np.roll(v, -1, 0) + np.roll(v, 1, 1) + np.roll(v, -1, 1) - 4 * v
        ad = self.damping * DT
        force = - G * DT * DT / self.dx * conv + accel * DT * DT + self.viscosity * lap_v
        if self.legacy:
            hn = np.clip((h * (2 - ad) - hp + force) / (1 + ad), -MAX_HEIGHT, MAX_HEIGHT)
        else:
            hn = (2 * h - (1 - ad) * hp + force) / (1 + ad)
            # the cap is on what can be shown: the height beyond the dent the pressure hides
            hn = np.clip(hn, -MAX_HEIGHT - np.maximum(press, 0), MAX_HEIGHT + np.maximum(-press, 0))
        slope = np.hypot(np.roll(wave, -1, 1) - np.roll(wave, 1, 1), np.roll(wave, -1, 0) - np.roll(wave, 1, 0)) * 0.5 / self.dx
        f = self.foam
        lap_f = np.roll(f, 1, 0) + np.roll(f, -1, 0) + np.roll(f, 1, 1) + np.roll(f, -1, 1) - 4 * f
        fn = (f + self.diffusion * lap_f) * self.decay + (emit + 0.5 * np.maximum(slope - 0.3, 0)) * DT
        # The sponge damps the waves (h + p), not the hulls' dents.
        self.hp = (h + p) * self.keep - p
        self.h = (hn + press) * self.keep - press
        self.p = press
        self.foam = np.clip(fn, 0, 4) * self.keep


def foam_rate(speed_h, w_rel):
    """WaterContacts.AddBody's foam per second."""
    return 0.08 * max(speed_h - 1, 0) + 0.3 * max(abs(w_rel) - 0.5, 0)
