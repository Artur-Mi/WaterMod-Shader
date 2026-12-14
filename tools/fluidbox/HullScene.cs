using System;
using System.Collections.Generic;
using System.IO;

namespace FluidBox
{
    /// <summary>
    /// P3: a hull moving through a fixed, closed box of water.
    ///   FluidBox.exe hull --boat boat|raft --bow 1|0 --speed 10 [--depth 6 --air 4 --boxx 100 --boxz 36 --dx 0.5]
    /// The hull starts at rest near the back wall, speeds up over 1 s and runs until its bow is 10 m from the far wall.
    /// Pictures at 60 % of the run and at the end: a lit chase view, a lit view of the bow, a top-down height map and a
    /// side slice of the particles 1 m off the port side, coloured by speed. Prints the bow wave, side wash and stern
    /// heights at the end, and the cost per stage.
    /// </summary>
    static class HullScene
    {
        public static void Run(Gpu gpu, Dictionary<string, string> o, string outDir)
        {
            string boat = o.TryGetValue("boat", out var b) ? b : "boat";
            bool bow = Program.F(o, "bow", 1) > 0;
            float speed = Program.F(o, "speed", 10);
            float depth = Program.F(o, "depth", 6), air = Program.F(o, "air", 4);
            float boxX = Program.F(o, "boxx", 100), boxZ = Program.F(o, "boxz", 36);
            o = Program.WhiteDefaults(o);
            var s = Program.Settings(o, boxX, boxZ, depth, air);

            Hull hull;
            switch (boat)
            {
                case "raft": hull = Hull.Blocky("raft", 10, 7.5f, 1.25f, bow); break;
                default: hull = Hull.Blocky("boat", 20, 7.5f, 1.5f, bow); break;
            }
            float L = hull.Length, B = hull.Beam;
            hull.X = 8 + L / 2;
            hull.Y = depth;
            hull.Z = boxZ / 2;

            var parts = Seed(s, depth, hull);
            var fluid = new Fluid(gpu, s, parts, hull);
            string name = $"p3-{boat}{(bow ? "-bow" : "-box")}-{speed:0.#}-dx{s.Dx:0.##}" + (depth != 6 ? $"-depth{depth:0.#}" : "");
            Console.WriteLine($"{name}: {s.Nx} x {s.Ny} x {s.Nz} cells of {s.Dx} m ({boxX} x {depth + air} x {boxZ} m, " +
                              $"{depth} m of water), {fluid.NumParticles} particles; hull {L} x {B} m, draft {hull.Draft} m");

            const float ramp = 1;
            float dist = (boxX - 10 - L / 2) - hull.X;
            float tEnd = ramp + (dist - speed * ramp / 2) / speed;
            int steps = (int)Math.Ceiling(tEnd / s.Dt);
            int snapMid = (int)(steps * 0.6);
            var timer = new StageTimer(gpu);
            var rows = new List<List<Image>>();
            Snapshot last = null;
            for (int step = 1; step <= steps; step++)
            {
                float t = step * s.Dt;
                float a = Math.Min(t / ramp, 1);
                float v = speed * a * a * (3 - 2 * a);
                hull.X += v * s.Dt;
                hull.Vx = v;
                fluid.WantPot = step == steps;
                fluid.Step(step > 60 ? timer : null);
                if (step == snapMid || step == steps)
                {
                    var snap = Snapshot.Take(fluid, hull, depth, t);
                    rows.Add(Panels(snap, name, speed));
                    last = snap;
                }
            }
            Console.WriteLine($"run {tEnd:F1} s, {steps} steps");
            Measure(last);
            WholeBox(last);
            WhiteReport(last, tEnd);
            PotentialReport(fluid);
            Console.WriteLine("GPU time per step (" + gpu.AdapterName + "):");
            Console.WriteLine(timer.Report());
            timer.Dispose();
            string file = Path.Combine(outDir, name + ".png");
            Views.Grid(rows).Save(file);
            Console.WriteLine("Wrote out/" + name + ".png");
        }

        static Particle[] Seed(FluidSettings s, float depth, Hull hull)
        {
            var rng = new Random(1);
            var list = new List<Particle>();
            for (int k = 0; k < s.Nz; k++)
                for (int j = 0; j < s.Ny; j++)
                {
                    if (j * s.Dx >= depth) break;
                    for (int i = 0; i < s.Nx; i++)
                        for (int sub = 0; sub < 8; sub++)
                        {
                            float x = i + ((sub & 1) + (float)rng.NextDouble()) * 0.5f;
                            float y = j + (((sub >> 1) & 1) + (float)rng.NextDouble()) * 0.5f;
                            float z = k + ((sub >> 2) + (float)rng.NextDouble()) * 0.5f;
                            if (y * s.Dx >= depth) continue;
                            if (hull.Sdf(x * s.Dx, y * s.Dx, z * s.Dx) < 0.1f * s.Dx) continue;
                            list.Add(new Particle { X = x, Y = y, Z = z });
                        }
                }
            return list.ToArray();
        }

        internal static List<Image> Panels(Snapshot s, string name, float speed)
        {
            var hull = s.Hull;
            float L = hull.Length, B = hull.Beam;
            const int w = 640, h = 360;
            string head = $"{name} t={s.T:0.0}s";
            var chase = Views.Lit(s, new Vec3(-L / 2 - 22, 13, -B / 2 - 22), new Vec3(2, 0, 0), 50, head + " chase", w, h);
            var bowView = Views.Lit(s, new Vec3(L / 2 + 9, 2.2f, -B / 2 - 9), new Vec3(L / 2 - 3, 0, 0), 55, "bow", w, h);
            int mh = (int)(w * (float)s.S.Nz / s.S.Nx);
            var map = Views.HeightMap(s, 1.0f, "height, red up / blue down at 1 m", w, mh);
            float zSlice = hull.Z - (B / 2 + 1);
            var slice = Views.Slice(s, zSlice, hull.X - L / 2 - 25, hull.X + L / 2 + 10, speed,
                s.White ? "1 m off port side: water dim, bubbles white, foam yellow, spray orange"
                        : $"1 m off port side, speed 0..{speed:0.#} m/s", w, 200);
            if (!s.White) return new List<Image> { chase, bowView, map, slice };
            var white = Views.WhiteMap(s, $"white water: foam white, bubbles cyan, spray yellow", w, mh);
            return new List<Image> { chase, bowView, map, white, slice };
        }

        /// <summary>Wave heights against the rest level, in the hull's frame: the bow wave (up to 6 m ahead), the side
        /// wash (0.5 to 6 m out from the sides), the stern (12 m behind); and the spray.</summary>
        /// <summary>Closed box: the mean level over every column not under the hull (the water's volume; about
        /// -50 mm at rest from the surface measure), and the particles per cell at least two under the surface.</summary>
        internal static void WholeBox(Snapshot s)
        {
            var S = s.S;
            var count = new int[S.Nx * S.Ny * S.Nz];
            foreach (var p in s.Particles)
            {
                if (p.PadP == 0) continue;
                int i = Math.Min((int)p.X, S.Nx - 1), j = Math.Min((int)p.Y, S.Ny - 1), k = Math.Min((int)p.Z, S.Nz - 1);
                count[i + S.Nx * (j + S.Ny * k)]++;
            }
            double lvl = 0, cells = 0, parts = 0;
            int cols = 0;
            for (int k = 0; k < S.Nz; k++)
                for (int i = 0; i < S.Nx; i++)
                {
                    if (s.UnderHull[i + S.Nx * k]) continue;
                    lvl += s.Height[i + S.Nx * k] - s.Rest;
                    cols++;
                    int top = (int)(s.Height[i + S.Nx * k] / S.Dx) - 2;
                    for (int j = 0; j < top && j < S.Ny; j++) { cells++; parts += count[i + S.Nx * (j + S.Ny * k)]; }
                }
            Console.WriteLine($"  whole box: mean level {1000 * lvl / cols:+0;-0} mm, particles per cell under the surface " +
                              $"{parts / Math.Max(cells, 1):0.00}");
        }

        /// <summary>P5: the secondary particles by kind, how many were made, and the foam by region in the hull's frame:
        /// along the hull (bow to stern, out to 6 m from the sides), the trail behind (5 m bins, within the half-beam
        /// + 4 m widening at the Kelvin angle), and the calm water: over 6 m ahead of the bow, or 6 m outside the Kelvin
        /// wedge (19.5 degrees) from the bow (should stay clear; the wake's arms are inside the wedge). Cover = mean foam
        /// cover drawn into the surface (0..1).</summary>
        internal static void WhiteReport(Snapshot s, float seconds)
        {
            if (!s.White) return;
            var S = s.S;
            var hull = s.Hull;
            float L = hull.Length, B = hull.Beam;
            float cs = (float)Math.Cos(hull.Yaw), sn = (float)Math.Sin(hull.Yaw);
            var cov = new double[8]; var n = new int[8];
            int band = S.Boundary != 0 ? S.SpongeCells : 0;
            for (int k = band; k < S.Nz - band; k++)
                for (int i = band; i < S.Nx - band; i++)
                {
                    int c = i + S.Nx * k;
                    if (s.UnderHull[c]) continue;
                    float dx = (i + 0.5f) * S.Dx - hull.X, dz = (k + 0.5f) * S.Dx - hull.Z;
                    float lx = cs * dx + sn * dz, lz = Math.Abs(-sn * dx + cs * dz);
                    int r;
                    float behind = -L / 2 - lx;
                    if (lx >= -L / 2 && lx <= L / 2 + 6 && lz <= B / 2 + 6) r = 0;
                    else if (behind > 0 && lz <= B / 2 + 4 + 0.36f * behind) r = behind < 25 ? 1 + (int)(behind / 5) : 7;
                    else if (lx > L / 2 + 6 || lz > B / 2 + 6 + 0.36f * Math.Max(0, L / 2 - lx)) r = 6;   // outside the Kelvin wedge from the bow
                    else continue;
                    cov[r] += s.FoamCover[c];
                    n[r]++;
                }
            string M(int r) => n[r] > 0 ? (cov[r] / n[r]).ToString("0.00") : "-";
            Console.WriteLine($"  white water: {s.KindCount[0]} spray, {s.KindCount[1]} foam, {s.KindCount[2]} bubbles living " +
                              $"(pool {S.WhitePool}); {s.Emitted} made in {seconds:0.#} s");
            Console.WriteLine($"    foam cover: along the hull {M(0)}; behind the stern 0-5 m {M(1)}, 5-10 {M(2)}, 10-15 {M(3)}, " +
                              $"15-20 {M(4)}, 20-25 {M(5)}; calm water away from the hull and wake {M(6)}");
        }

        /// <summary>P5: Ihmsen's potentials over the water cells that passed the kinetic-energy or detached test on
        /// the last step: percentiles of trapped air, crest curvature and kinetic energy (J/kg), to set the clamps.</summary>
        internal static void PotentialReport(Fluid fluid)
        {
            if (!fluid.S.White) return;
            var p = fluid.Pot.Read<float>();
            var lists = new[] { new List<float>(), new List<float>(), new List<float>() };
            double made = 0;
            for (int c = 0; c < p.Length / 4; c++)
            {
                if (p[c * 4 + 2] <= 0 && p[c * 4] <= 0) continue;
                for (int q = 0; q < 3; q++) if (p[c * 4 + q] > 0) lists[q].Add(p[c * 4 + q]);
                made += p[c * 4 + 3];
            }
            string[] names = { "trapped air", "crest", "kinetic J/kg" };
            for (int q = 0; q < 3; q++)
            {
                var l = lists[q];
                l.Sort();
                string P(double f) => l.Count > 0 ? l[Math.Min(l.Count - 1, (int)(f * l.Count))].ToString("0.00") : "-";
                Console.WriteLine($"    {names[q],-13} {l.Count,6} cells: 50 % {P(0.5)}, 90 % {P(0.9)}, 99 % {P(0.99)}, 99.9 % {P(0.999)}");
            }
            Console.WriteLine($"    new secondary particles on the last step: {made:0}");
        }

        internal static float[] Measure(Snapshot s, bool print = true)
        {
            var S = s.S;
            var hull = s.Hull;
            float L = hull.Length, B = hull.Beam;
            float bow = float.MinValue, side = float.MinValue, sternMax = float.MinValue, sternMin = float.MaxValue;
            float cs = (float)Math.Cos(hull.Yaw), sn = (float)Math.Sin(hull.Yaw);
            for (int k = 0; k < S.Nz; k++)
                for (int i = 0; i < S.Nx; i++)
                {
                    if (s.UnderHull[i + S.Nx * k]) continue;
                    float dx = (i + 0.5f) * S.Dx - hull.X, dz = (k + 0.5f) * S.Dx - hull.Z;
                    float lx = cs * dx + sn * dz, lz = Math.Abs(-sn * dx + cs * dz);
                    float d = s.Height[i + S.Nx * k] - s.Rest;
                    if (lx >= L / 2 && lx <= L / 2 + 6 && lz <= B / 2 + 2) bow = Math.Max(bow, d);
                    if (lx >= -L / 2 && lx <= L / 2 && lz >= B / 2 + 0.5f && lz <= B / 2 + 6) side = Math.Max(side, d);
                    if (lx >= -L / 2 - 12 && lx < -L / 2 && lz <= B / 2 + 4)
                    {
                        sternMax = Math.Max(sternMax, d);
                        sternMin = Math.Min(sternMin, d);
                    }
                }
            float sprayTop = 0;
            foreach (var p in s.Spray) sprayTop = Math.Max(sprayTop, p.Y - s.Rest);
            var result = new[] { bow, side, sternMin, sternMax, s.Spray.Count };
            if (!print) return result;
            Console.WriteLine($"  bow wave {bow:+0.00;-0.00} m, side wash {side:+0.00;-0.00} m, stern {sternMin:+0.00;-0.00} / " +
                              $"{sternMax:+0.00;-0.00} m, spray {s.Spray.Count} particles up to {sprayTop:0.0} m; " +
                              $"thin cells under the surface {100 * s.ThinFraction:0.0} %");
            // What the white dots are: flying (rising or falling faster than 0.5 m/s), or lying still over the water
            // with a gap under them; and how high over the surface.
            int rising = 0, falling = 0, still = 0, onHull = 0, low = 0, mid = 0, high = 0, stillLow = 0;
            double speedSum = 0;
            for (int n = 0; n < s.Spray.Count; n++)
            {
                var v = s.SprayVel[n];
                float above = s.SprayAbove[n];
                if (s.SprayOnHull[n]) { onHull++; continue; }
                if (v.Y > 0.5f) rising++; else if (v.Y < -0.5f) falling++; else still++;
                if (above < 1) low++; else if (above < 2) mid++; else high++;
                if (v.Length < 0.5f && above < 1.5f) stillLow++;
                speedSum += v.Length;
            }
            int free = s.Spray.Count - onHull;
            Console.WriteLine($"  white dots: {onHull} on or next to the hull; of the other {free}: rising {rising}, " +
                              $"falling {falling}, neither {still}; over the surface <1 m {low}, 1-2 m {mid}, >2 m {high}; " +
                              $"nearly still and low (<0.5 m/s, <1.5 m) {stillLow}; mean speed {(free > 0 ? speedSum / free : 0):0.0} m/s");
            return result;
        }
    }
}
