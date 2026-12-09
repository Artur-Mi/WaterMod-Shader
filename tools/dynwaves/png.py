import zlib, struct
import numpy as np
def write_png(path, rgb):
    rgb = np.clip(rgb, 0, 255).astype(np.uint8)
    h, w, _ = rgb.shape
    raw = b''.join(b'\x00' + rgb[y].tobytes() for y in range(h))
    def chunk(t, d):
        c = struct.pack('>I', len(d)) + t + d
        return c + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
    png = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(raw, 6)) + chunk(b'IEND', b'')
    open(path, 'wb').write(png)
def shade(h, foam=None, scale=0.5):
    # height: blue/white diverging; foam overlay white
    v = np.clip(h / scale, -1, 1)
    r = np.where(v > 0, 40 + 215 * v, 40 * (1 + v))
    g = np.where(v > 0, 80 + 175 * v, 80 * (1 + v))
    b = np.where(v > 0, 140 + 115 * v, 140 + 60 * v)
    img = np.stack([r, g, b], -1)
    if foam is not None:
        f = np.clip(foam, 0, 1)[..., None]
        img = img * (1 - f) + 255 * f
    return img
def lit(h, dx, foam=None, exag=4.0, sun=(0.6, 0.2, 0.35)):
    gy, gx = np.gradient(h, dx)
    n = np.stack([-gx*exag, -gy*exag, np.ones_like(h)], -1)
    n /= np.linalg.norm(n, axis=-1, keepdims=True)
    L = np.array(sun); L = L/np.linalg.norm(L)
    V = np.array([-0.5, 0.0, 0.8]); V = V/np.linalg.norm(V)
    Hh = (L + V); Hh /= np.linalg.norm(Hh)
    diff = np.clip(n @ L, 0, 1)
    spec = np.clip(n @ Hh, 0, 1)**60
    fres = 0.02 + 0.98*(1 - np.clip(n @ V, 0, 1))**5
    base = np.array([20, 60, 90])*(0.4 + 0.6*diff[..., None])
    sky = np.array([150, 180, 210])*fres[..., None]
    img = base + sky + 255*spec[..., None]*2
    if foam is not None:
        f = np.clip(foam, 0, 1)[..., None]
        img = img*(1 - f) + (200 + 50*diff[..., None])*f
    return img
