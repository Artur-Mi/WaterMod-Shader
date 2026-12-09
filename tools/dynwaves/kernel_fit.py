"""M8: fits the dynamic waves' convolution kernel (the Kernel table in ClientPlugin/Shaders/DynWavesCS.hlsl).

The simulation's height acceleration is -g/dx times a convolution that should act like the vertical derivative |k| of
deep water (w^2 = g |k|, Tessendorf's iWave). The kernel is radially symmetric: one weight per class of offsets
(i, j), 0 <= i <= j <= P, inside a circle of radius P + 0.5, plus the centre weight, which makes the weights sum to 0 (the
operator's symbol is 0 at k = 0). The class weights are fitted by least squares so that the symbol
S(k) = sum K(d) cos(k . d) matches |k| (relative error) for wavelengths of about 2.4 to 25 texels, with a gentle
roll-off above. Prints the accuracy per wavelength and direction, checks that S is never negative (else the simulation
grows without bound) and the stability margin at 60 Hz, and prints the 7 x 7 quarter table for the shader.

Usage: py tools/dynwaves/kernel_fit.py [P]   (P = 6, as the shader)
"""
import sys
import numpy as np

P = int(sys.argv[1]) if len(sys.argv) > 1 else 6
classes = [(i, j) for j in range(P + 1) for i in range(j + 1) if (i, j) != (0, 0) and i * i + j * j <= (P + 0.5) ** 2]


def members(i, j):
    s = set()
    for a, b in [(i, j), (j, i)]:
        for sa in (1, -1):
            for sb in (1, -1):
                s.add((a * sa, b * sb))
    return sorted(s)


M = [members(i, j) for i, j in classes]
n = 64
ks = np.linspace(0, np.pi, n)
KX, KY = np.meshgrid(ks, ks)
kx, ky = KX.ravel(), KY.ravel()
kk = np.hypot(kx, ky)
A = np.zeros((kx.size, len(classes)))
for c, mem in enumerate(M):
    for dx, dy in mem:
        A[:, c] += np.cos(kx * dx + ky * dy) - 1.0
lo, hi = 0.25, 2.6
w = np.where((kk >= lo) & (kk <= hi), 1.0, 0.15) / np.maximum(kk, 0.05)
T = np.where(kk > hi, hi + 0.3 * (kk - hi), kk)
sol, *_ = np.linalg.lstsq(A * w[:, None], T * w, rcond=None)

# The quarter table as the shader holds it (rounded to 8 decimals), with the centre making the rounded sum exactly 0.
Q = np.zeros((P + 1, P + 1))
for (i, j), v in zip(classes, sol):
    Q[i, j] = Q[j, i] = round(float(v), 8)
full = sum(Q[abs(dy), abs(dx)] for dy in range(-P, P + 1) for dx in range(-P, P + 1)
           if (dy, dx) != (0, 0) and dy * dy + dx * dx <= (P + 0.5) ** 2)
Q[0, 0] = round(-full, 8)

# Check the rounded table on a fine grid.
ks = np.linspace(-np.pi, np.pi, 513)
KX, KY = np.meshgrid(ks, ks)
S = np.zeros_like(KX)
for dy in range(-P, P + 1):
    for dx in range(-P, P + 1):
        if dy * dy + dx * dx <= (P + 0.5) ** 2:
            S += Q[abs(dy), abs(dx)] * np.cos(KX * dx + KY * dy)
K2 = np.hypot(KX, KY)
band = (K2 > 2 * np.pi / 16) & (K2 < 2 * np.pi / 3)
print(f"P {P}, {len(classes)} weights; S min {S.min():.2e}, S/|k| in 3-16 texels: {(S[band] / K2[band]).min():.3f}..{(S[band] / K2[band]).max():.3f}")
for dx in (0.25, 1.0, 4.0):
    print(f"  stability at 60 Hz, dx {dx} m: g dt^2 Smax / dx = {9.81 / 3600 * S.max() / dx:.4f} (stable below 4)")
for lam in (2, 3, 4, 6, 8, 12, 16, 24, 32):
    k = 2 * np.pi / lam
    row = []
    for ang in (0, np.pi / 8, np.pi / 4):
        sx, sy = k * np.cos(ang), k * np.sin(ang)
        s = sum(Q[abs(dy), abs(dx)] * np.cos(sx * dx + sy * dy) for dy in range(-P, P + 1) for dx in range(-P, P + 1)
                if dy * dy + dx * dx <= (P + 0.5) ** 2)
        row.append(f"{s / k:.3f}")
    print(f"  wavelength {lam:>2} texels: S/|k| at 0, 22.5, 45 deg = {', '.join(row)}")
print("static const float Kernel[7][7] =\n{")
for a in range(P + 1):
    print("    { " + ", ".join(f"{Q[a, b]:.8f}" for b in range(P + 1)) + " },")
print("};")
