"""M8: a numpy model of one dynamic-waves cascade, the maths of ClientPlugin/Shaders/DynWavesCS.hlsl (step mode) on a
fixed grid, for trying constants offline. The kernel is read from the shader file itself; the pushes use the constants
of ClientPlugin/Render/DynamicWaves.cs. Periodic FFT convolution, so keep the action away from the edges (the sponge
does the rest). Used by scenes.py; see README.md.
"""
import os
import re
import numpy as np

G = 9.81
DT = 1 / 60
HORIZONTAL_PUSH = 1.0   # DynamicWaves.HorizontalPush
VERTICAL_PUSH = 2.1     # DynamicWaves.VerticalPush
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
    """dx: texel (m); damping: 1/s (DynamicWaves.Damping); foam_life: s (FoamLife)."""

    def __init__(self, n, dx, damping, foam_life=25.0, viscosity=0.001):
        self.n, self.dx, self.damping, self.viscosity = n, dx, damping, viscosity
        kernel = shader_kernel()
        padded = np.zeros((n, n))
        for dy in range(-6, 7):
            for dxk in range(-6, 7):
                padded[dy % n, dxk % n] = kernel[6 + dy, 6 + dxk]
        self.kernel_f = np.fft.rfft2(padded)
        self.h = np.zeros((n, n))
        self.hp = np.zeros((n, n))
        self.foam = np.zeros((n, n))
        self.decay = np.exp(-DT / foam_life)
        self.diffusion = min(0.3 * DT / (dx * dx), 0.2)
        i = np.arange(n)
        edge = np.minimum.outer(np.minimum(i, n - 1 - i), np.minimum(i, n - 1 - i)).astype(float)
        self.keep = np.where(edge <= 0, 0, 1 - 0.08 * np.clip((16 - edge) / 16, 0, 1) ** 2)
        x = (i + 0.5 - n / 2) * dx
        self.X, self.Y = np.meshgrid(x, x)

    def pushes(self, contacts):
        """contacts: (x, y, r, s, ux, uy, w, foam) in metres, m/s, foam per second; r raised to 2.5 texels."""
        accel = np.zeros_like(self.h)
        emit = np.zeros_like(self.h)
        for x, y, r, s, ux, uy, w, foam in contacts:
            r = max(r, 2.5 * self.dx)
            m = (np.abs(self.X - x) < 2 * r) & (np.abs(self.Y - y) < 2 * r)
            if not m.any():
                continue
            qx = (self.X[m] - x) / r
            qy = (self.Y[m] - y) / r
            rho2 = qx * qx + qy * qy
            g = np.where(rho2 < 4, np.exp(-2 * rho2) * s, 0)
            vz = VERTICAL_PUSH * w * abs(w) / r
            accel[m] += (HORIZONTAL_PUSH * (ux * qx + uy * qy) + vz * (1 - 2 * rho2)) * g
            emit[m] += foam * g
        return accel, emit

    def step(self, contacts=()):
        accel, emit = self.pushes(contacts)
        h, hp = self.h, self.hp
        conv = np.fft.irfft2(np.fft.rfft2(h) * self.kernel_f, s=h.shape)
        v = h - hp
        lap_v = np.roll(v, 1, 0) + np.roll(v, -1, 0) + np.roll(v, 1, 1) + np.roll(v, -1, 1) - 4 * v
        ad = self.damping * DT
        hn = (h * (2 - ad) - hp - G * DT * DT / self.dx * conv + accel * DT * DT + self.viscosity * lap_v) / (1 + ad)
        hn = np.clip(hn, -2.5, 2.5)
        slope = np.hypot(np.roll(h, -1, 1) - np.roll(h, 1, 1), np.roll(h, -1, 0) - np.roll(h, 1, 0)) * 0.5 / self.dx
        f = self.foam
        lap_f = np.roll(f, 1, 0) + np.roll(f, -1, 0) + np.roll(f, 1, 1) + np.roll(f, -1, 1) - 4 * f
        fn = (f + self.diffusion * lap_f) * self.decay + (emit + 0.5 * np.maximum(slope - 0.3, 0)) * DT
        self.hp = h * self.keep
        self.h = hn * self.keep
        self.foam = np.clip(fn, 0, 4) * self.keep


def foam_rate(speed_h, w_rel):
    """WaterContacts.AddBody's foam per second."""
    return 0.08 * max(speed_h - 1, 0) + 0.3 * max(abs(w_rel) - 0.5, 0)
