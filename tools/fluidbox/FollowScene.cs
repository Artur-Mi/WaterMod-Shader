using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FluidBox
{
    /// <summary>
    /// P4: the box follows the hull and turns with it; its sides are open sea (and optionally its floor).
    ///   FluidBox.exe follow --boat boat|raft|jetski --speed M/S [--turn RAD/S] [--floor solid|open] [--depth M]
    ///                       [--seconds S] [--dx M] [--substeps N] [--bow 1|0] [--ahead M --behind M --side M]
    /// The hull sits still in the box (heading along +x); each step the box moves and turns with it, and the particles
    /// are re-expressed in the new box (K_TRANSFORM). Along the open sides a band damps velocities and is refilled
    /// with calm water; particles that leave die. Turning starts after 3 s. Four rows of pictures over the run.
    /// </summary>
    static class FollowScene
    {
        public static void Run(Gpu gpu, Dictionary<string, string> o, string outDir)
        {
            string boat = o.TryGetValue("boat", out var b) ? b : "boat";
            bool bow = Program.F(o, "bow", 1) > 0;
            float speed = Program.F(o, "speed", 10);
            float turn = Program.F(o, "turn", 0);
            bool openFloor = !(o.TryGetValue("floor", out var fl) && fl == "solid");   // P4: the open floor is the default
            // P6 (the user's choice, 2026-12-14): the cost cuts, the boat's 55 x 31.5 m box and 30 Hz steps are the
            // defaults; --p4 1 gives P4's (full-depth 80-byte particles sorted every step, 20 sweeps, 60 Hz, P4 boxes).
            bool p4 = Program.F(o, "p4", 0) > 0;

            Hull hull;
            float ahead, behind, side, dxDefault = 0.5f, seconds = 12, depthDefault = 6;
            int substepsDefault = 1;
            switch (boat)
            {
                case "raft":
                    hull = Hull.Blocky("raft", 10, 7.5f, 1.25f, bow);
                    ahead = 12; behind = 28; side = 15;
                    break;
                case "jetski":
                    hull = Hull.Blocky("jetski", 4, 2, 0.5f, bow, 1.0f, 1.2f);
                    ahead = 8; behind = 26; side = 10; dxDefault = 0.25f; seconds = 6; depthDefault = 4;
                    substepsDefault = 4;
                    break;
                case "frigate":
                    // P6: only the bow is in the box; the hull leaves through the box's back
                    hull = Hull.Blocky("frigate", 80, 20, 5, bow, 5, 12);
                    ahead = 14; behind = -56; side = 14; depthDefault = 10; dxDefault = 1;
                    break;
                case "skiff":       // a small boat: the one of the game's scene openboat
                    hull = Hull.Blocky("skiff", 12, 4.5f, 1.25f, false, 2.5f, 2.25f);
                    ahead = 10; behind = 25; side = 12;
                    break;
                case "hold":        // a big ship at rest, holed at --breach seconds: how the sea comes into it (M8 step 7b)
                    hull = Hull.Hollow();
                    ahead = 8; behind = 8; side = 9; depthDefault = 9;
                    speed = Program.F(o, "speed", 0);
                    break;
                case "launch":      // a slim small ship with a pointed bow
                    hull = Hull.Pointed("launch", 18, 4, 1, 5, 2.6f);
                    ahead = 10; behind = 25; side = 12;
                    break;
                default:
                    hull = Hull.Blocky("boat", 20, 7.5f, 1.5f, bow);
                    if (p4) { ahead = 15; behind = 35; side = 18; }
                    else { ahead = 10; behind = 25; side = 12; }
                    break;
            }
            // --prow M: a pointed bow M metres long instead of the blunt one
            float prow = Program.F(o, "prow", 0);
            if (prow > 0) hull = Hull.Pointed(hull.Name, hull.Length, hull.Beam, hull.Draft, prow, boat == "frigate" ? 12 : boat == "jetski" ? 1.2f : 5);
            ahead = Program.F(o, "ahead", ahead);
            behind = Program.F(o, "behind", behind);
            side = Program.F(o, "side", side);
            seconds = Program.F(o, "seconds", seconds);
            float depth = Program.F(o, "depth", depthDefault), air = Program.F(o, "air", boat == "frigate" ? 8 : 4);
            if (!o.ContainsKey("dx")) o = new Dictionary<string, string>(o) { ["dx"] = dxDefault.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            if (!p4)
            {
                // The jetski (0.25 m cells, four substeps at 30 m/s) keeps 60 Hz and sorts every 2 substeps; its band is
                // 2 m. Measured in P6 with the same heights as P4; 30 Hz is not tried for it.
                bool jet = boat == "jetski";
                float dxNow = Program.F(o, "dx", dxDefault);
                var d = new Dictionary<string, string>
                {
                    ["band"] = ((int)Math.Round((jet ? 2f : 3f) / dxNow)).ToString(),
                    ["pbytes"] = "48", ["opensort"] = jet ? "2" : "4", ["apron"] = "1", ["iters"] = "10",
                    ["surf"] = "1", ["roof"] = "1",   // the swell fixes (P6)
                    ["hz"] = jet ? "60" : "30",
                };
                o = new Dictionary<string, string>(o);
                foreach (var kv in d) if (!o.ContainsKey(kv.Key)) o[kv.Key] = kv.Value;
            }
            o = Program.WhiteDefaults(o);
            int substeps = (int)Program.F(o, "substeps", substepsDefault);
            float rate = Program.F(o, "hz", 60);   // P6: frames (steps of `substeps` substeps) per second

            float L = hull.Length, B = hull.Beam;
            float boxX = behind + L + ahead, boxZ = 2 * side + B;
            var s = Program.Settings(o, boxX, boxZ, depth, air);
            s.Dt = 1f / (rate * substeps);
            s.Boundary = 1 | (openFloor ? 2 : 0);
            s.RestLevel = depth;
            s.SpongeCells = (int)Program.F(o, "sponge", Math.Max(4, (int)Math.Round(2.5f / s.Dx)));
            s.SpongeRate = Program.F(o, "spongerate", 4);
            s.PoolScale = 1.3f;

            // The hull, still in the box: its centre `behind + L/2` from the back, in the middle across, at the calm
            // level. In the world it starts at the origin heading +x.
            float hx = behind + L / 2, hz = side + B / 2;
            // P6, --swell SCALE: the hull rides Look's waves; the box stays a flat sea (P-B)
            float swell = Program.F(o, "swell", 0);
            if (swell > 0) hull.Slice(2.5f);
            // --offset M: the hull off the cells' borders, as a real ship always is
            float offset = Program.F(o, "offset", 0);
            hull.X = hx + offset; hull.Y = depth + offset; hull.Z = hz + offset; hull.Yaw = 0;
            double wx = 0, wz = 0, heading = 0;
            double boxYaw = heading;
            double cornerX = wx - (Math.Cos(boxYaw) * hx - Math.Sin(boxYaw) * hz);
            double cornerZ = wz - (Math.Sin(boxYaw) * hx + Math.Cos(boxYaw) * hz);

            int bandBottom = s.BandCells > 0 ? Math.Max(0, (int)Math.Round(depth / s.Dx) - s.BandCells) : 0;
            var parts = Seed(s, depth, hull, bandBottom);
            // --field 4: the same boat as a volume of distances with 4 cells per block, as the game gives a real ship (M8 step 3)
            if (Program.F(o, "field", 0) != 0)
            {
                if (boat != "boat" || !bow || prow > 0 || swell > 0) throw new Exception("--field knows the plain boat only");
                hull.AsField(new ClientPlugin.Render.HullBox(), s, (int)Program.F(o, "field", 4), o.ContainsKey("pointed"));
                gpu.FieldMode = true;
                gpu.Field = new FieldOnGpu(gpu, hull.Field, s.Nx * s.Nz);
            }
            // --light 1: waves and foam without the simulation (LightWater.cs), to hold against it; --lightfoam: how much foam (1)
            bool lighter = Program.F(o, "light", 0) > 0;
            if (lighter) s.WhitePool = 1 << (int)Program.F(o, "lightpool", 17);
            var fluid = new Fluid(gpu, s, parts, hull);
            var light = lighter ? new LightWater(gpu, fluid, Program.F(o, "lightfoam", 1)) : null;
            string name = $"p4-{boat}{(bow ? "" : "-box")}{(prow > 0 ? $"-prow{prow:0.#}" : "")}-{speed:0.#}" + (turn != 0 ? $"-turn{turn:0.##}" : "") +
                          $"-{(openFloor ? "openfloor" : "floor")}{depth:0.#}-dx{s.Dx:0.##}" +
                          (o.TryGetValue("tag", out var tag) ? "-" + tag : "");
            Console.WriteLine($"{name}: {s.Nx} x {s.Ny} x {s.Nz} cells of {s.Dx} m ({boxX} x {depth + air} x {boxZ} m, " +
                              $"{depth} m of water, {(openFloor ? "open" : "solid")} floor), {parts.Length} particles " +
                              $"(pool {fluid.NumParticles}); hull {L} x {B} m, draft {hull.Draft} m; {substeps} substep(s)");

            // P7: --look VIEWS draws with the GPU renderer (Look.cs) instead of the plain panels: a picture of each view at
            // --shots times (s, commas), or every frame from --from s to the end as JPEG for a film (--film VIEW).
            bool film = o.TryGetValue("film", out var filmView);
            string draw = o.TryGetValue("draw", out var dr) ? dr : "march";      // march, game, both
            bool looking = o.TryGetValue("look", out var lookViews) || film;
            var look = looking ? new Look(gpu, fluid, o, (int)Program.F(o, "width", 960), (int)Program.F(o, "height", 540), draw == "game") : null;
            // --draw both: the same moments drawn both ways, the reference above
            var look2 = looking && draw == "both" ? new Look(gpu, fluid, o, (int)Program.F(o, "width", 960), (int)Program.F(o, "height", 540), true) : null;
            if (looking) look.Light = light;
            var shots = (o.TryGetValue("shots", out var sh) ? sh : (seconds - 0.01f).ToString(System.Globalization.CultureInfo.InvariantCulture)).Split(',')
                .Select(x => (int)Math.Round(float.Parse(x, System.Globalization.CultureInfo.InvariantCulture) * rate)).ToArray();
            string filmDir = Path.Combine(outDir, "film-" + name);
            if (film) { Directory.CreateDirectory(filmDir); foreach (var old in Directory.GetFiles(filmDir, "*.jpg")) File.Delete(old); }
            int filmed = 0, filmFrom = (int)(Program.F(o, "from", 3) * rate);

            float liftMax = 0, push = Program.F(o, "push", 1);
            float stopAt = Program.F(o, "stop", 1e9f), brake = Program.F(o, "brake", 20);
            bool runOn = stopAt < 1e8f && Program.F(o, "runon", 1) > 0;
            var run = new ClientPlugin.Render.HullBox.RunOn();
            float breach = Program.F(o, "breach", 1);
            bool breached = false;
            double handHeld = 0;
            const float ramp = 1.5f, turnStart = 3, turnRamp = 1;
            int frames = (int)Math.Round(seconds * rate);
            var timer = new StageTimer(gpu);
            var rows = new List<List<Image>>();
            int[] snapAt = { frames / 4, frames / 2, 3 * frames / 4, frames };
            Snapshot last = null;
            // P6: the heights are noisy from one instant to the next (and from one run to the next: a change of
            // rounding alone moves a crest), so they are also averaged over the last 4 s, 4 times a second.
            var avg = new float[5];
            int avgN = 0;
            int avgEvery = Math.Max(1, (int)rate / 4), avgFrom = frames - (int)(4 * rate);
            for (int frame = 1; frame <= frames; frame++)
            {
                for (int sub = 0; sub < substeps; sub++)
                {
                    float t = ((frame - 1) * substeps + sub + 1) * s.Dt;
                    if (hull.Holed && !breached && t >= breach) { breached = true; hull.Breach(); }
                    float a = Math.Min(t / ramp, 1);
                    float v = speed * a * a * (3 - 2 * a);
                    // --stop T: the ship brakes from then on, by --brake m/s2; its box runs on ahead as in the game, or stops with it (--runon 0)
                    if (t > stopAt) v = Math.Max(0, v - brake * (t - stopAt));
                    if (runOn)
                    {
                        run.Next(v, s.Dt, Math.Max(boxX - ahead - Math.Min(Math.Max(L / 2, 4), 10), 0));
                        hx = behind + L / 2 - run.Metres;
                        hull.X = hx + offset;
                    }
                    float tr = Math.Max(0, Math.Min((t - turnStart) / turnRamp, 1));
                    float yawRate = turn * tr;
                    heading += yawRate * s.Dt;
                    wx += Math.Cos(heading) * v * s.Dt;
                    wz += Math.Sin(heading) * v * s.Dt;

                    // The new box, and the move from the old one: x' = R(yaw0 - yaw1) x + R(-yaw1)(corner0 - corner1) / dx.
                    double yaw1 = heading;
                    double c1 = Math.Cos(yaw1), s1 = Math.Sin(yaw1);
                    double nCornerX = wx - (c1 * hx - s1 * hz), nCornerZ = wz - (s1 * hx + c1 * hz);
                    double dYaw = boxYaw - yaw1;
                    double ddx = cornerX - nCornerX, ddz = cornerZ - nCornerZ;
                    hull.MoveCos = (float)Math.Cos(dYaw);
                    hull.MoveSin = (float)Math.Sin(dYaw);
                    hull.MoveTx = (float)((c1 * ddx + s1 * ddz) / s.Dx);
                    hull.MoveTz = (float)((-s1 * ddx + c1 * ddz) / s.Dx);
                    // --jerk 1: the box moves by whole ticks of the game, as frames at 40 per second saw it before the fix in HullBox.Step
                    if (o.ContainsKey("jerk"))
                        hull.MoveTx *= new[] { 2, 3, 3, 1, 3, 2, 4, 2, 3, 2, 2, 2, 1, 3, 2, 1, 2 }[(frame * substeps + sub) % 17] * 17f / 38;
                    // --lag 1.3: each step the ship goes 1.3 times as far as its speed says: a game too slow to run every step
                    hull.MoveTx *= Program.F(o, "lag", 1);
                    hull.Moved = true;
                    boxYaw = yaw1; cornerX = nCornerX; cornerZ = nCornerZ;

                    if (swell > 0)
                    {
                        // Each slice by its height over the swell below it (the mean across the beam)
                        var ride = Look.Ride(wx, wz, yaw1, hull, t, swell);
                        double soft = a;   // from a flat sea to the swell over the first 1.5 s
                        for (int q = 0; q < hull.Prims.Count; q++)
                        {
                            var pr = hull.Prims[q];
                            double under = 0;
                            for (int e = -1; e <= 1; e++)
                                under += Look.Sea(wx + c1 * pr.Cx - s1 * e * B / 3, wz + s1 * pr.Cx + c1 * e * B / 3, t, swell) / 3;
                            float lift = (float)((ride.heave + ride.ahead * pr.Cx - under) * soft);
                            pr.LiftSpeed = push * (lift - pr.Lift) / s.Dt;
                            pr.Lift = lift;
                            hull.Prims[q] = pr;
                            liftMax = Math.Max(liftMax, Math.Abs(lift));
                        }
                    }
                    // In the box the hull keeps still; its velocity is its world velocity in the box's axes.
                    hull.Vx = v; hull.Vz = 0; hull.YawRate = yawRate;
                    fluid.WantPot = frame == frames && sub == substeps - 1;
                    if (light != null) light.Step(wx, wz, yaw1, cornerX, cornerZ, frame > rate ? timer : null);
                    else fluid.Step(frame > rate ? timer : null);
                }
                if (hull.Holed && breached && frame % (int)rate == 0) HoldReport(fluid, hull, frame / rate - breach, ref handHeld);
                if (frame % (int)rate == 0 && o.ContainsKey("trace"))
                {
                    // Counter: [0] living after the last sort, [1] refilled since it, [2] / [3] died so far when the
                    // box moved / leaving through a side, [4] died under the narrow band, [5] born from under it.
                    var cnt = fluid.Counter.Read<int>();
                    Console.WriteLine($"  t={frame / (int)rate,3} s  living {cnt[0]}  refilled since the sort {cnt[1]}  died: box move {cnt[2]}, " +
                                      $"leaving {cnt[3]}, under the band {cnt[4]}; born from under the band {cnt[5]}");
                }
                if (o.ContainsKey("levels") && frame % (int)(2 * rate) == 0)
                {
                    var sn = Snapshot.Take(fluid, hull, depth, frame / rate);
                    double near = 0; int nn = 0;
                    for (int q = 0; q < s.Nx * s.Nz; q++)
                        if (!sn.UnderHull[q] && q % s.Nx >= s.SpongeCells && q % s.Nx < s.Nx - s.SpongeCells && q / s.Nx >= s.SpongeCells && q / s.Nx < s.Nz - s.SpongeCells) { near += sn.Height[q] - depth; nn++; }
                    double fastest = 0;
                    foreach (var q in sn.Particles) if (q.PadP != 0) fastest = Math.Max(fastest, Math.Sqrt(q.Vx * q.Vx + q.Vy * q.Vy + q.Vz * q.Vz));
                    Console.WriteLine($"  t={frame / rate,4:0} s  mean level inside the sponge {1000 * near / nn:+0;-0} mm, fastest water {fastest:0.0} m/s, white made {fluid.WCounter.Read<int>()[0]}");
                }
                if (looking)
                {
                    look.Update(frame / rate, 1 / rate, cornerX, cornerZ, boxYaw, wx, wz);
                    look2?.Update(frame / rate, 1 / rate, cornerX, cornerZ, boxYaw, wx, wz);
                    if (o.ContainsKey("dump") && frame > frames - 4 * rate)
                    {
                        look.AddUp();
                        if (frame == frames) look.Dump(Path.Combine(outDir, name + ".dump"), hull, speed);
                    }
                    if (o.ContainsKey("series") && frame > frames - 6 * rate) look.Series(Path.Combine(outDir, name + ".series"));
                    if (film && frame > filmFrom)
                    {
                        if (filmView.Contains(","))
                        {
                            // Several views of one run, a folder each
                            foreach (var one in filmView.Split(','))
                            {
                                var u = Look.Views[one];
                                string into = Path.Combine(filmDir, one);
                                if (filmed == 0) { Directory.CreateDirectory(into); foreach (var old in Directory.GetFiles(into, "*.jpg")) File.Delete(old); }
                                Look.SaveJpeg(look.Frame(u.eye, u.target, u.fov, null, true), Path.Combine(into, $"{filmed:0000}.jpg"));
                            }
                            filmed++;
                            continue;
                        }
                        var v = Look.Views[filmView];
                        var img = look.Frame(v.eye, v.target, v.fov, null, true);
                        if (look2 != null) img = Views.Grid(new List<List<Image>> { new List<Image> { img, look2.Frame(v.eye, v.target, v.fov, null, true) } });
                        Look.SaveJpeg(img, Path.Combine(filmDir, $"{filmed++:0000}.jpg"));
                    }
                    else if (!film && Array.IndexOf(shots, frame) >= 0)
                        rows.Add(lookViews.Split(',').Select(q => { var v = Look.Views[q]; return look.Frame(v.eye, v.target, v.fov, $"{name} {q} t={frame / rate:0.0} s", true); }).ToList());
                    if (look2 != null && !film && Array.IndexOf(shots, frame) >= 0)
                        rows.Add(lookViews.Split(',').Select(q => { var v = Look.Views[q]; return look2.Frame(v.eye, v.target, v.fov, $"the game's way, {q}", true); }).ToList());
                    continue;
                }
                bool pic = Array.IndexOf(snapAt, frame) >= 0;
                bool sample = frame > avgFrom && (frames - frame) % avgEvery == 0;
                if (pic || sample)
                {
                    var snap = Snapshot.Take(fluid, hull, depth, frame / rate);
                    if (pic) rows.Add(HullScene.Panels(snap, name, speed));
                    if (sample)
                    {
                        var m = HullScene.Measure(snap, false);
                        for (int q = 0; q < 5; q++) avg[q] += m[q];
                        avgN++;
                    }
                    last = snap;
                }
            }
            if (looking)
            {
                Console.WriteLine($"GPU time per step:\n{timer.Report()}\nper simulated frame:\n{look.Prepare.Report()}\nper picture ({look.Draw.Frames}):\n{look.Draw.Report()}");
                var (all, half) = look.Foam();
                Console.WriteLine($"foam on the sea: {all:0} m2 in all, {half:0} m2 at least half white");
                var pool = fluid.Diffuse.Read<float>(); int alive = 0, flying = 0;
                for (int i = 0; i < pool.Length; i += 8) if (pool[i + 3] > 0) { alive++; if (pool[i + 7] == 0) flying++; }
                Console.WriteLine($"drops: {alive} alive of {fluid.S.WhitePool}, {flying} in the air, {fluid.WCounter.Read<int>()[0]} made");
                if (light != null) { var (low, high) = look.Heights(); Console.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "heights drawn: {0:0.00} to {1:0.00} m", low, high)); }
                if (look2 != null) { Console.WriteLine($"the game's way, per simulated frame:\n{look2.Prepare.Report()}\nper picture:\n{look2.Draw.Report()}"); look2.Dispose(); }
                if (rows.Count > 0) { Views.Grid(rows).Save(Path.Combine(outDir, name + "-look.png")); Console.WriteLine("Wrote out/" + name + "-look.png"); }
                if (film) Console.WriteLine($"Wrote {filmed} frames to out/film-{name}");
                look.Dispose();
                timer.Dispose();
                return;
            }
            if (swell > 0) Console.WriteLine($"  riding the swell x {swell}: the hull's slices move by up to {liftMax:0.00} m against the water under them");
            HullScene.Measure(last);
            if (avgN > 0)
                Console.WriteLine($"  mean of {avgN} over the last 4 s: bow wave {avg[0] / avgN:+0.00;-0.00} m, side wash {avg[1] / avgN:+0.00;-0.00} m, " +
                                  $"stern {avg[2] / avgN:+0.00;-0.00} / {avg[3] / avgN:+0.00;-0.00} m, spray {avg[4] / avgN:0} particles");
            Report(last, fluid);
            HullScene.WhiteReport(last, seconds);
            HullScene.PotentialReport(fluid);
            Console.WriteLine($"GPU time per step ({substeps} step(s) per frame, {rate} frames per second; {gpu.AdapterName}):");
            Console.WriteLine(timer.Report());
            timer.Dispose();
            Views.Grid(rows).Save(Path.Combine(outDir, name + ".png"));
            Console.WriteLine("Wrote out/" + name + ".png");
        }

        /// <summary>--boat hold, once a second: the water in the ship against the root law by hand (0.6 A sqrt(2 g h), D18), what is in its walls, and
        /// how thick the water lies before the hole.</summary>
        static void HoldReport(Fluid fluid, Hull hull, float since, ref double hand)
        {
            var s = fluid.S;
            int held = 0, walls = 0, near = 0;
            var lies = new int[8];
            foreach (var p in fluid.ReadParticles())
            {
                if (p.PadP == 0) continue;
                float x = p.X * s.Dx, y = p.Y * s.Dx, z = p.Z * s.Dx;
                if (hull.Sdf(x, y, z) < -0.05f) { walls++; continue; }
                if (!(x - hull.X > -22 && x - hull.X < 15 && Math.Abs(z - hull.Z) < 7 && y - hull.Y > -4.6f)) continue;
                held++;
                if (x - hull.X > 2 && x - hull.X < 11 && z - hull.Z > -2 && z - hull.Z < 3) { near++; lies[Math.Min(7, Math.Max(0, (int)((y - hull.Y + 4.5f) / 0.1f)))]++; }
            }
            double volume = held * s.Dx * s.Dx * s.Dx / 8, area = 37 * 14, dt = 0.01;
            for (int i = 0; i < 100; i++)
                for (int q = 0; q < 10; q++)
                    hand += 0.6 * 5 * 0.25 * Math.Sqrt(2 * 9.81 * Math.Max(0, -Math.Max(-3.5 + (q + 0.5) * 0.25, hand / area - 4.5))) * dt;
            Console.WriteLine($"  {since,4:0} s after the breach: {volume,5:0} m3 in the ship, by hand {hand,5:0}; {walls} particles in its walls; before the hole {near * s.Dx * s.Dx * s.Dx / 8 / 45:0.00} m on average, by tenths of a metre: {string.Join(" ", lies)}");
        }

        /// <summary>The living particles against the pool, and the calm level far from the hull (more than 8 m from it
        /// and outside the sponge band) against the rest level: the refill keeps the volume.</summary>
        static void Report(Snapshot s, Fluid fluid)
        {
            int alive = 0;
            foreach (var p in s.Particles) if (p.PadP != 0) alive++;
            var S = s.S;
            var hull = s.Hull;
            double sum = 0;
            int n = 0;
            int band = S.SpongeCells;
            for (int k = band; k < S.Nz - band; k++)
                for (int i = band; i < S.Nx - band; i++)
                {
                    float dx = (i + 0.5f) * S.Dx - hull.X, dz = (k + 0.5f) * S.Dx - hull.Z;
                    if (Math.Abs(dx) < hull.Length / 2 + 8 && Math.Abs(dz) < hull.Beam / 2 + 8) continue;
                    sum += s.Height[i + S.Nx * k] - s.Rest;
                    n++;
                }
            Console.WriteLine($"  living particles {alive} of a pool of {fluid.NumParticles}; mean level away from the hull " +
                              $"{(n > 0 ? 1000 * sum / n : 0):+0;-0} mm against the calm level");

            // Packing: particles per cell in cells at least two under the surface, by region (a cell should hold PPC):
            // the band along the open sides, and the inside split into thirds front to back. And the level per region.
            var count = new int[S.Nx * S.Ny * S.Nz];
            foreach (var p in s.Particles)
            {
                if (p.PadP == 0) continue;
                int i = Math.Min((int)p.X, S.Nx - 1), j = Math.Min((int)p.Y, S.Ny - 1), k = Math.Min((int)p.Z, S.Nz - 1);
                if (i >= 0 && j >= 0 && k >= 0) count[i + S.Nx * (j + S.Ny * k)]++;
            }
            string[] names = { "band", "front third", "middle third", "back third" };
            var cells = new double[4]; var parts = new double[4]; var lvl = new double[4]; var cols = new double[4];
            for (int k = 0; k < S.Nz; k++)
                for (int i = 0; i < S.Nx; i++)
                {
                    int r = (i < band || k < band || i >= S.Nx - band || k >= S.Nz - band) ? 0
                        : i >= S.Nx * 2 / 3 ? 1 : i >= S.Nx / 3 ? 2 : 3;
                    if (s.UnderHull[i + S.Nx * k]) continue;
                    lvl[r] += s.Height[i + S.Nx * k] - s.Rest;
                    cols[r]++;
                    int top = (int)(s.Height[i + S.Nx * k] / S.Dx) - 2;
                    for (int j = fluid.BandBottom; j < top && j < S.Ny; j++)
                    {
                        cells[r]++;
                        parts[r] += count[i + S.Nx * (j + S.Ny * k)];
                    }
                }
            for (int r = 0; r < 4; r++)
                Console.WriteLine($"    {names[r],-13} particles per cell {(cells[r] > 0 ? parts[r] / cells[r] : 0):0.00}, " +
                                  $"level {(cols[r] > 0 ? 1000 * lvl[r] / cols[r] : 0):+0;-0} mm");
        }

        static Particle[] Seed(FluidSettings s, float depth, Hull hull, int bandBottom)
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
                            if (hull.Sdf(x * s.Dx, y * s.Dx, z * s.Dx) < 0.1f * s.Dx || hull.InHold(x * s.Dx, y * s.Dx, z * s.Dx)) continue;
                            if (j < bandBottom) continue;   // P6: under the narrow band, the grid alone
                            list.Add(new Particle { X = x, Y = y, Z = z, PadP = 1 });
                        }
                }
            return list.ToArray();
        }
    }
}
