using System;
using System.Collections.Generic;

namespace FluidBox
{
    /// <summary>A small software renderer for the prototype's pictures: triangles with per-vertex colour and a depth
    /// buffer, points, and a pinhole camera. Plain look (sky, sun, Fresnel): enough to judge shapes, not the game's look.
    /// </summary>
    public sealed class Canvas
    {
        public readonly int W, H;
        readonly Vec3[] col;
        readonly float[] depth;
        Vec3 eye, fwd, right, up;
        float focal;

        public Canvas(int w, int h, Vec3 background)
        {
            W = w; H = h;
            col = new Vec3[w * h];
            depth = new float[w * h];
            for (int i = 0; i < col.Length; i++) { col[i] = background; depth[i] = float.MaxValue; }
        }

        public void Camera(Vec3 eye, Vec3 target, float fovDeg)
        {
            this.eye = eye;
            fwd = (target - eye).Normalized;
            right = Vec3.Cross(fwd, new Vec3(0, 1, 0)).Normalized;
            if (right.Length < 0.5f) right = new Vec3(1, 0, 0);
            up = Vec3.Cross(right, fwd);
            focal = H / 2f / (float)Math.Tan(fovDeg * Math.PI / 360);
        }

        public Vec3 Eye => eye;

        bool Project(Vec3 p, out float sx, out float sy, out float z)
        {
            var d = p - eye;
            z = Vec3.Dot(d, fwd);
            sx = sy = 0;
            if (z < 0.1f) return false;
            sx = W / 2f + Vec3.Dot(d, right) / z * focal;
            sy = H / 2f - Vec3.Dot(d, up) / z * focal;
            return true;
        }

        public void Triangle(Vec3 a, Vec3 b, Vec3 c, Vec3 ca, Vec3 cb, Vec3 cc)
        {
            if (!Project(a, out float ax, out float ay, out float az) || !Project(b, out float bx, out float by, out float bz) ||
                !Project(c, out float cx, out float cy, out float cz)) return;
            float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (Math.Abs(area) < 1e-6f) return;
            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
            int x1 = Math.Min(W - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
            int y1 = Math.Min(H - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
            float iaz = 1 / az, ibz = 1 / bz, icz = 1 / cz;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float w0 = ((bx - px) * (cy - py) - (by - py) * (cx - px)) / area;
                    float w1 = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) / area;
                    float w2 = 1 - w0 - w1;
                    if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                    float z = 1 / (w0 * iaz + w1 * ibz + w2 * icz);
                    int i = x + W * y;
                    if (z >= depth[i]) continue;
                    depth[i] = z;
                    col[i] = ca * w0 + cb * w1 + cc * w2;
                }
        }

        public void Point(Vec3 p, Vec3 c, float radiusM)
        {
            if (!Project(p, out float sx, out float sy, out float z)) return;
            int r = Math.Max(0, (int)(radiusM / z * focal));
            for (int y = (int)sy - r; y <= (int)sy + r; y++)
                for (int x = (int)sx - r; x <= (int)sx + r; x++)
                {
                    if (x < 0 || y < 0 || x >= W || y >= H) continue;
                    int i = x + W * y;
                    if (z - 0.05f >= depth[i]) continue;
                    depth[i] = z;
                    col[i] = c;
                }
        }

        /// <summary>P5: a soft round dot blended over the picture (alpha, falling off from the centre), behind nearer
        /// surfaces, writing no depth: many overlapping dots build up into white. Dots under a pixel fade by their
        /// area, so far spray is a haze.</summary>
        public void Splat(Vec3 p, Vec3 c, float radiusM, float alpha)
        {
            if (!Project(p, out float sx, out float sy, out float z)) return;
            float r = radiusM / z * focal;
            if (r < 0.7f) { alpha *= r * r / 0.49f; r = 0.7f; }
            r = Math.Min(r, 3);   // a drop next to the camera stays a small dot
            int R = (int)Math.Ceiling(r * 1.5f);
            for (int y = (int)sy - R; y <= (int)sy + R; y++)
                for (int x = (int)sx - R; x <= (int)sx + R; x++)
                {
                    if (x < 0 || y < 0 || x >= W || y >= H) continue;
                    float ddx = x + 0.5f - sx, ddy = y + 0.5f - sy;
                    float d2 = (ddx * ddx + ddy * ddy) / (r * r);
                    if (d2 > 2.25f) continue;
                    int i = x + W * y;
                    if (z - 0.05f >= depth[i]) continue;
                    float a = alpha * (float)Math.Exp(-1.5f * d2);
                    col[i] = col[i] * (1 - a) + c * a;
                }
        }

        public void Set(int x, int y, Vec3 c) { if (x >= 0 && y >= 0 && x < W && y < H) col[x + W * y] = c; }

        public Image ToImage(string label)
        {
            var img = new Image(W, H);
            for (int i = 0; i < col.Length; i++)
            {
                var c = col[i];
                uint r = Byte(c.X), g = Byte(c.Y), b = Byte(c.Z);
                img.Px[i] = 0xFF000000u | (r << 16) | (g << 8) | b;
            }
            img.Text(label);
            return img;
        }

        static uint Byte(float v) => (uint)(255 * Math.Pow(Math.Max(0, Math.Min(1, v)), 1 / 2.2));
    }

    /// <summary>What the pictures need from one moment of the simulation: the water's surface height per column (from
    /// the particle counts), the spray (particles more than a cell above the surface), and the hull.</summary>
    public sealed class Snapshot
    {
        public FluidSettings S;
        public float[] Height;        // per column (i + Nx k), metres from the floor
        public bool[] UnderHull;      // column centre inside the hull at the rest waterline
        public Particle[] Particles;
        public List<Vec3> Spray = new List<Vec3>();
        public List<Vec3> SprayVel = new List<Vec3>();       // per spray particle: velocity (m/s)
        public List<float> SprayAbove = new List<float>();   // per spray particle: height over its column's surface (m)
        public List<bool> SprayOnHull = new List<bool>();    // per spray particle: within a cell of the hull
        public Hull Hull;
        public float Rest, T;
        public float ThinFraction;    // of the cells under the surface, the share holding under half their particles
        // P5: white water. The living secondary particles (metres, box coordinates) and their kind (0 spray, 1 foam,
        // 2 bubble); per column the foam particles, the bubbles within BubbleTint m under the surface, and the foam
        // cover drawn into the surface (0..1).
        public bool White;
        public List<Vec3> DPos = new List<Vec3>();
        public List<byte> DKind = new List<byte>();
        public int[] KindCount = new int[3];
        public float[] FoamN, BubbleN, FoamCover;
        public long Emitted;
        public static float FoamArea = 0.012f;   // m^2 of surface one foam particle covers (--foamarea)
        public static float FoamFade = 1;        // s: foam thins over the last this much of its life (--foamfade)
        public const float BubbleTint = 0.75f, BubbleWeight = 0.3f;

        public static Snapshot Take(Fluid fluid, Hull hull, float rest, float t)
        {
            var s = fluid.S;
            var count = fluid.Count.Read<int>();
            var flag = fluid.Flag.Read<int>();
            var snap = new Snapshot { S = s, Hull = hull, Rest = rest, T = t };
            snap.Particles = fluid.ReadParticles();
            // The surface: per column, the highest particle of the unbroken run of water cells (Fluid.Flag: cells with
            // particles, and gaps mostly surrounded by water) that starts at the floor. Particles above a gap are spray. (Two earlier measures read low: summing min(count / PPC, 1) by
            // about 8 % of the depth once the water moves, and "the highest particle in a half-full cell" by up to a
            // cell where the particles thin out, as they do past the hull.)
            var top = new float[s.Nx * s.Ny * s.Nz];
            foreach (var q in snap.Particles)
            {
                if (q.PadP == 0) continue;   // a dead slot of the pool
                int c = Math.Min((int)q.X, s.Nx - 1) + s.Nx * (Math.Min((int)q.Y, s.Ny - 1) + s.Ny * Math.Min((int)q.Z, s.Nz - 1));
                top[c] = Math.Max(top[c], q.Y * s.Dx);
            }
            var h = new float[s.Nx * s.Nz];
            var runTop = new int[s.Nx * s.Nz];
            int thin = 0, wet = 0;
            int half = s.PPC / 2;
            for (int k = 0; k < s.Nz; k++)
                for (int i = 0; i < s.Nx; i++)
                {
                    int j = 0;
                    while (j < s.Ny && flag[i + s.Nx * (j + s.Ny * k)] > 0) j++;
                    runTop[i + s.Nx * k] = j - 1;
                    float tp = j > 0 ? top[i + s.Nx * (j - 1 + s.Ny * k)] : 0;
                    h[i + s.Nx * k] = tp > 0 ? tp : (j - 0.5f) * s.Dx;   // a filled gap at the top: its middle
                    // Thinly filled cells at least two cells under the surface (the surface cells are partly full),
                    // in the narrow band only when there is one (P6: the cells under it hold no particles).
                    for (int jj = fluid.BandBottom; jj < j - 2; jj++)
                    {
                        if (hull.Sdf((i + 0.5f) * s.Dx, (jj + 0.5f) * s.Dx, (k + 0.5f) * s.Dx) < s.Dx) continue;
                        wet++;
                        if (count[i + s.Nx * (jj + s.Ny * k)] < half) thin++;
                    }
                }
            snap.ThinFraction = wet > 0 ? thin / (float)wet : 0;
            snap.UnderHull = new bool[h.Length];
            for (int k = 0; k < s.Nz; k++)
                for (int i = 0; i < s.Nx; i++)
                    snap.UnderHull[i + s.Nx * k] = hull.Sdf((i + 0.5f) * s.Dx, rest, (k + 0.5f) * s.Dx) < 0;
            // Columns under the hull hold only the water below it: give them their neighbours' surface for drawing.
            snap.Height = Blur(s, h, snap.UnderHull);
            foreach (var q in snap.Particles)
            {
                if (q.PadP == 0) continue;   // a dead slot of the pool
                int i = Math.Min((int)q.X, s.Nx - 1), j = Math.Min((int)q.Y, s.Ny - 1), k = Math.Min((int)q.Z, s.Nz - 1);
                if (j > runTop[i + s.Nx * k] + 1)
                {
                    snap.Spray.Add(new Vec3(q.X * s.Dx, q.Y * s.Dx, q.Z * s.Dx));
                    snap.SprayVel.Add(new Vec3(q.Vx, q.Vy, q.Vz));
                    snap.SprayAbove.Add(q.Y * s.Dx - snap.Height[i + s.Nx * k]);
                    snap.SprayOnHull.Add(hull.Sdf(q.X * s.Dx, q.Y * s.Dx, q.Z * s.Dx) < s.Dx);
                }
            }
            if (s.White) snap.ReadWhite(fluid);
            return snap;
        }

        void ReadWhite(Fluid fluid)
        {
            var s = S;
            White = true;
            var d = fluid.Diffuse.Read<float>();
            Emitted = (uint)fluid.WCounter.Read<int>()[0];
            int cols = s.Nx * s.Nz;
            FoamN = new float[cols];
            BubbleN = new float[cols];
            for (int n = 0; n < d.Length / 8; n++)
            {
                float life = d[n * 8 + 3];
                if (life <= 0) continue;
                var p = new Vec3(d[n * 8] * s.Dx, d[n * 8 + 1] * s.Dx, d[n * 8 + 2] * s.Dx);
                byte kind = (byte)Math.Round(d[n * 8 + 7]);
                DPos.Add(p);
                DKind.Add(kind);
                KindCount[kind]++;
                int i = Math.Max(0, Math.Min(s.Nx - 1, (int)(p.X / s.Dx))), k = Math.Max(0, Math.Min(s.Nz - 1, (int)(p.Z / s.Dx)));
                int c = i + s.Nx * k;
                if (kind == 1) FoamN[c] += Math.Min(1, life / FoamFade);
                else if (kind == 2 && Height[c] - p.Y < BubbleTint) BubbleN[c]++;
            }
            var none = new bool[cols];
            var f = Blur(s, FoamN, none);
            var b = Blur(s, BubbleN, none);
            FoamCover = new float[cols];
            float a = FoamArea / (s.Dx * s.Dx);
            for (int c = 0; c < cols; c++) FoamCover[c] = 1 - (float)Math.Exp(-a * (f[c] + BubbleWeight * b[c]));
        }

        static float[] Blur(FluidSettings s, float[] h, bool[] skip)
        {
            var o = new float[h.Length];
            for (int k = 0; k < s.Nz; k++)
                for (int i = 0; i < s.Nx; i++)
                {
                    float sum = 0, w = 0;
                    for (int dk = -1; dk <= 1; dk++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int ii = i + di, kk = k + dk;
                            if (ii < 0 || kk < 0 || ii >= s.Nx || kk >= s.Nz || skip[ii + s.Nx * kk]) continue;
                            float wt = (di == 0 ? 2 : 1) * (dk == 0 ? 2 : 1);
                            sum += wt * h[ii + s.Nx * kk];
                            w += wt;
                        }
                    o[i + s.Nx * k] = w > 0 ? sum / w : h[i + s.Nx * k];
                }
            return o;
        }

        public float HeightAt(int i, int k) => Height[Math.Max(0, Math.Min(S.Nx - 1, i)) + S.Nx * Math.Max(0, Math.Min(S.Nz - 1, k))];
    }

    public static class Views
    {
        static readonly Vec3 Sun = new Vec3(-0.45f, 0.4f, -0.8f).Normalized;   // low sun from behind-left of a boat going +x
        static readonly Vec3 Deep = new Vec3(0.01f, 0.07f, 0.11f);
        static readonly Vec3 Horizon = new Vec3(0.72f, 0.80f, 0.88f);
        static readonly Vec3 Zenith = new Vec3(0.25f, 0.45f, 0.80f);

        static Vec3 Sky(Vec3 d)
        {
            float t = Math.Max(0, d.Y);
            var c = Horizon * (1 - t) + Zenith * t;
            float s = Math.Max(0, Vec3.Dot(d, Sun));
            return c + new Vec3(1.0f, 0.9f, 0.7f) * (float)(Math.Pow(s, 300) * 20);
        }

        static Vec3 WaterColour(Vec3 p, Vec3 n, Vec3 eye)
        {
            var v = (eye - p).Normalized;
            float nv = Math.Max(0, Vec3.Dot(n, v));
            float f = 0.02f + 0.98f * (float)Math.Pow(1 - nv, 5);
            var r = n * (2 * Vec3.Dot(n, v)) - v;
            if (r.Y < 0.02f) r = new Vec3(r.X, 0.02f, r.Z).Normalized;
            var body = Deep * (0.6f + 0.8f * Math.Max(0, Vec3.Dot(n, Sun)));
            return body * (1 - f) + Sky(r) * f;
        }

        static void DrawWater(Canvas cv, Snapshot s)
        {
            var S = s.S;
            float dx = S.Dx;
            var pos = new Vec3[S.Nx * S.Nz];
            var colr = new Vec3[S.Nx * S.Nz];
            for (int k = 0; k < S.Nz; k++)
                for (int i = 0; i < S.Nx; i++)
                {
                    float hx = (s.HeightAt(i + 1, k) - s.HeightAt(i - 1, k)) / (2 * dx);
                    float hz = (s.HeightAt(i, k + 1) - s.HeightAt(i, k - 1)) / (2 * dx);
                    var n = new Vec3(-hx, 1, -hz).Normalized;
                    var p = new Vec3((i + 0.5f) * dx, s.HeightAt(i, k), (k + 0.5f) * dx);
                    pos[i + S.Nx * k] = p;
                    var wc = WaterColour(p, n, cv.Eye);
                    if (s.White)
                    {
                        // P5: foam is white in the surface colour, lit by the sun.
                        float cover = s.FoamCover[i + S.Nx * k];
                        var foam = new Vec3(0.80f, 0.82f, 0.85f) * (0.45f + 0.55f * Math.Max(0, Vec3.Dot(n, Sun)));
                        wc = wc * (1 - cover) + foam * cover;
                    }
                    colr[i + S.Nx * k] = wc;
                }
            for (int k = 0; k + 1 < S.Nz; k++)
                for (int i = 0; i + 1 < S.Nx; i++)
                {
                    int a = i + S.Nx * k, b = a + 1, c = a + S.Nx, d = c + 1;
                    if (s.UnderHull[a] || s.UnderHull[b] || s.UnderHull[c] || s.UnderHull[d]) continue;
                    cv.Triangle(pos[a], pos[b], pos[d], colr[a], colr[b], colr[d]);
                    cv.Triangle(pos[a], pos[d], pos[c], colr[a], colr[d], colr[c]);
                }
        }

        static readonly int[][] BoxFaces =
        {
            new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 },
            new[] { 4, 6, 7, 5 },
        };

        static void DrawHull(Canvas cv, Hull hull)
        {
            foreach (var (prim, v) in hull.WorldBoxes())
            {
                var centre = new Vec3(0, 0, 0);
                foreach (var p in v) centre = centre + p * 0.125f;
                foreach (var f in BoxFaces)
                {
                    var n = Vec3.Cross(v[f[1]] - v[f[0]], v[f[2]] - v[f[0]]);
                    if (n.Length < 1e-4f) n = Vec3.Cross(v[f[2]] - v[f[0]], v[f[3]] - v[f[0]]);
                    if (n.Length < 1e-4f) continue;
                    n = n.Normalized;
                    var fc = (v[f[0]] + v[f[1]] + v[f[2]] + v[f[3]]) * 0.25f;
                    if (Vec3.Dot(n, fc - centre) < 0) n = n * -1;
                    var c = new Vec3(0.42f, 0.42f, 0.40f) * (0.25f + 0.75f * Math.Max(0, Vec3.Dot(n, Sun)));
                    cv.Triangle(v[f[0]], v[f[1]], v[f[2]], c, c, c);
                    cv.Triangle(v[f[0]], v[f[2]], v[f[3]], c, c, c);
                }
            }
        }

        public static float SprayRadius = 0.025f, SprayAlpha = 0.6f;   // --sprayradius, --sprayalpha

        static void DrawSpray(Canvas cv, Snapshot s)
        {
            var white = new Vec3(0.95f, 0.97f, 1f);
            if (!s.White)
            {
                foreach (var p in s.Spray) cv.Point(p, white, 0.05f);
                return;
            }
            // P5: the spray secondary particles as soft dots; the water particles are not drawn.
            for (int n = 0; n < s.DPos.Count; n++)
                if (s.DKind[n] == 0) cv.Splat(s.DPos[n], white, SprayRadius, SprayAlpha);
        }

        public static Image Lit(Snapshot s, Vec3 eyeOffset, Vec3 targetOffset, float fov, string label, int w, int h)
        {
            var hull = s.Hull;
            var origin = new Vec3(hull.X, s.Rest, hull.Z);
            var cv = new Canvas(w, h, Horizon);
            cv.Camera(origin + eyeOffset, origin + targetOffset, fov);
            DrawWater(cv, s);
            DrawHull(cv, hull);
            DrawSpray(cv, s);
            return cv.ToImage(label);
        }

        /// <summary>Top-down map of the surface height against the rest level: red up, blue down, full colour at
        /// ±scale m; the hull grey; spray white.</summary>
        public static Image HeightMap(Snapshot s, float scale, string label, int w, int h)
        {
            var S = s.S;
            var cv = new Canvas(w, h, new Vec3(0, 0, 0));
            float sx = (float)w / S.Nx, sz = (float)h / S.Nz;
            float px = Math.Min(sx, sz);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (int)(x / px), k = (int)(y / px);
                    if (i >= S.Nx || k >= S.Nz) continue;
                    Vec3 c;
                    if (s.UnderHull[i + S.Nx * k]) c = new Vec3(0.35f, 0.35f, 0.35f);
                    else
                    {
                        float d = Math.Max(-1, Math.Min(1, (s.Height[i + S.Nx * k] - s.Rest) / scale));
                        c = d >= 0 ? new Vec3(0.9f, 0.9f * (1 - d), 0.9f * (1 - d)) : new Vec3(0.9f * (1 + d), 0.9f * (1 + d), 0.9f);
                        c = Linear(c);
                    }
                    cv.Set(x, y, c);
                }
            if (!s.White)
                foreach (var p in s.Spray) cv.Set((int)(p.X / S.Dx * px), (int)(p.Z / S.Dx * px), new Vec3(1, 1, 1));
            return cv.ToImage(label);
        }

        /// <summary>P5: top-down map of the white water: foam cover white, bubbles near the surface cyan, spray yellow,
        /// the hull grey.</summary>
        public static Image WhiteMap(Snapshot s, string label, int w, int h)
        {
            var S = s.S;
            var cv = new Canvas(w, h, new Vec3(0, 0, 0));
            float px = Math.Min((float)w / S.Nx, (float)h / S.Nz);
            var navy = Linear(new Vec3(0.05f, 0.12f, 0.20f));
            var cyan = Linear(new Vec3(0.2f, 0.8f, 0.9f));
            var white = new Vec3(1, 1, 1);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (int)(x / px), k = (int)(y / px);
                    if (i >= S.Nx || k >= S.Nz) continue;
                    int c = i + S.Nx * k;
                    Vec3 col;
                    if (s.UnderHull[c]) col = new Vec3(0.35f, 0.35f, 0.35f);
                    else
                    {
                        float b = Math.Min(1, s.BubbleN[c] / 6f);
                        float foam = 1 - (float)Math.Exp(-Snapshot.FoamArea / (S.Dx * S.Dx) * s.FoamN[c]);
                        col = navy * (1 - b) + cyan * b;
                        col = col * (1 - foam) + white * foam;
                    }
                    cv.Set(x, y, col);
                }
            var yellow = Linear(new Vec3(1, 0.85f, 0.1f));
            for (int n = 0; n < s.DPos.Count; n++)
                if (s.DKind[n] == 0) cv.Set((int)(s.DPos[n].X / S.Dx * px), (int)(s.DPos[n].Z / S.Dx * px), yellow);
            return cv.ToImage(label);
        }

        /// <summary>Side view of the particles in a slab one cell thick at z = zm, coloured by speed (0..vmax), over the
        /// stretch of box x0..x1 m; the hull's outline in that slab grey.</summary>
        public static Image Slice(Snapshot s, float zm, float x0, float x1, float vmax, string label, int w, int h)
        {
            var S = s.S;
            var cv = new Canvas(w, h, new Vec3(0.004f, 0.006f, 0.008f));
            float scale = w / (x1 - x0);
            float yTop = S.Ny * S.Dx;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float wx = x0 + x / scale, wy = yTop - y / scale;
                    if (s.Hull.Sdf(wx, wy, zm) < 0) cv.Set(x, y, new Vec3(0.12f, 0.12f, 0.12f));
                    else if (Math.Abs(wy - s.Rest) < 0.5f / scale) cv.Set(x, y, new Vec3(0.05f, 0.05f, 0.05f));
                }
            foreach (var q in s.Particles)
            {
                if (q.PadP == 0) continue;
                float z = q.Z * S.Dx;
                if (Math.Abs(z - zm) > S.Dx / 2) continue;
                float wx = q.X * S.Dx, wy = q.Y * S.Dx;
                if (wx < x0 || wx > x1) continue;
                float speed = (float)Math.Sqrt(q.Vx * q.Vx + q.Vy * q.Vy + q.Vz * q.Vz);
                var c = Ramp(speed / vmax);
                if (s.White) c = c * 0.12f;   // P5: dimmed, so the secondary particles show
                int px = (int)((wx - x0) * scale), py = (int)((yTop - wy) * scale);
                cv.Set(px, py, c); cv.Set(px + 1, py, c); cv.Set(px, py + 1, c); cv.Set(px + 1, py + 1, c);
            }
            if (s.White)
            {
                // P5: the secondary particles in the slab: bubbles white, foam yellow, spray orange.
                var kc = new[] { Linear(new Vec3(1, 0.45f, 0.1f)), Linear(new Vec3(1, 0.9f, 0.2f)), new Vec3(1, 1, 1) };
                for (int n = 0; n < s.DPos.Count; n++)
                {
                    var q = s.DPos[n];
                    if (Math.Abs(q.Z - zm) > S.Dx / 2 || q.X < x0 || q.X > x1) continue;
                    cv.Set((int)((q.X - x0) * scale), (int)((yTop - q.Y) * scale), kc[s.DKind[n]]);
                }
            }
            return cv.ToImage(label);
        }

        static Vec3 Ramp(float v)
        {
            v = Math.Max(0, Math.Min(1, v));
            Vec3 c;
            if (v < 0.33f) { float a = v / 0.33f; c = new Vec3(0.1f, 0.3f + 0.5f * a, 0.8f + 0.2f * a); }
            else if (v < 0.66f) { float a = (v - 0.33f) / 0.33f; c = new Vec3(0.1f + 0.9f * a, 0.8f + 0.2f * a, 1); }
            else { float a = (v - 0.66f) / 0.34f; c = new Vec3(1, 1 - 0.8f * a, 1 - 0.9f * a); }
            return Linear(c);
        }

        /// <summary>A display colour to the linear values the canvas holds (ToImage applies the gamma).</summary>
        static Vec3 Linear(Vec3 c) =>
            new Vec3((float)Math.Pow(c.X, 2.2), (float)Math.Pow(c.Y, 2.2), (float)Math.Pow(c.Z, 2.2));

        /// <summary>Panels side by side, then rows stacked.</summary>
        public static Image Grid(List<List<Image>> rows)
        {
            var stacked = new List<Image>();
            foreach (var row in rows)
            {
                int w = 0, h = 0;
                foreach (var p in row) { w += p.W + 4; h = Math.Max(h, p.H); }
                var o = new Image(w, h);
                o.Fill(0xFF000000);
                int x0 = 0;
                var labels = new List<(int, int, string)>();
                foreach (var p in row)
                {
                    for (int y = 0; y < p.H; y++) Array.Copy(p.Px, y * p.W, o.Px, y * w + x0, p.W);
                    labels.Add((x0, 0, p.Label));
                    x0 += p.W + 4;
                }
                o.Labels = labels;
                stacked.Add(o);
            }
            return Image.Stack(stacked);
        }
    }
}
