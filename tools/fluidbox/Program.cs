using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace FluidBox
{
    /// <summary>
    /// Interaction-volume prototype (docs/milestones/interaction-volumes-prototype.md).
    ///   dotnet run --project tools/fluidbox -c Release -- info
    ///   dotnet run --project tools/fluidbox -c Release -- still [options]
    ///   dotnet run --project tools/fluidbox -c Release -- hump [options]
    ///   dotnet run --project tools/fluidbox -c Release -- sweep
    /// The plugin's own sea, timed: python3 tools/fluid.py surface (README.md)
    /// Options: --solver sor|jacobi  --iters N  --omega W  --dx M  --seconds S  --densityfix K  --p2g tile|atomic
    ///          --sortevery N  --shuffle 1
    /// </summary>
    static class Program
    {
        static string projectDir, outDir;

        static int Main(string[] args)
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            projectDir = FindProjectDir();
            outDir = Path.Combine(projectDir, "out");
            Directory.CreateDirectory(outDir);
            string cmd = args.Length > 0 ? args[0] : "info";
            var opt = Options(args);
            if (cmd == "compile") return CompileJobs(args[1], args.Length > 4 ? args[2] : null, args.Length > 4 ? args[3] : null, args.Length > 4 ? args[4] : null);
            try
            {
                using (var gpu = new Gpu(Path.Combine(projectDir, "Shaders")))
                {
                    Console.WriteLine($"GPU: {gpu.AdapterName}");
                    switch (cmd)
                    {
                        case "info": Info(gpu); break;
                        case "still": RunScene(gpu, "still", opt, true); break;
                        case "hump": RunScene(gpu, "hump", opt, true); break;
                        case "sweep": Sweep(gpu, opt); break;
                        case "hull": HullScene.Run(gpu, opt, outDir); break;
                        case "follow": FollowScene.Run(gpu, opt, outDir); break;
                        case "disasm": Disasm(gpu, args[1], args.Length > 2 ? args[2] : null); break;
                        case "field": return FieldCheck.Run(gpu);
                        case "sea": SeaScene.Run(gpu, opt, outDir); break;
                        case "mirror": MirrorScene.Run(gpu, opt, outDir); break;
                        case "surface": SurfaceScene.Run(gpu, opt, outDir, Path.Combine(projectDir, "..", "..", "ClientPlugin", "Shaders"), opt["game"]); break;
                        case "ptest": PressureTest(gpu, opt); break;
                        default: Console.WriteLine("unknown command " + cmd); return 1;
                    }
                }
                return 0;
            }
            catch (Exception e)
            {
                Console.WriteLine(e);
                return 1;
            }
        }

        /// <summary>tools/compile_shaders.py on Linux: compiles the plugin's flattened shaders with the game's
        /// d3dcompiler_47, as the game does. One job per line: file, profile, entry, macros (NAME or NAME=VALUE), by tabs.
        /// With the folder of the sources, the game's shaders and a folder to ship from: also writes the compiled form there, under the
        /// name the plugin looks for (ShaderText.Key), without debug and reflection data.</summary>
        static int CompileJobs(string list, string sources, string gameShaders, string ship)
        {
            var jobs = File.ReadAllLines(list);
            string folder = Path.GetDirectoryName(Path.GetFullPath(list));
            var lines = new string[jobs.Length];
            int failed = 0;
            System.Threading.Tasks.Parallel.For(0, jobs.Length, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 10 }, n =>
            {
                var j = jobs[n].Split('\t');
                var macros = new List<SharpDX.Direct3D.ShaderMacro>();
                for (int i = 3; i < j.Length; i++)
                {
                    int eq = j[i].IndexOf('=');
                    macros.Add(eq < 0 ? new SharpDX.Direct3D.ShaderMacro(j[i], "") : new SharpDX.Direct3D.ShaderMacro(j[i].Substring(0, eq), j[i].Substring(eq + 1)));
                }
                string error = null, hash = "", key = null;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    string text = sources == null ? File.ReadAllText(Path.Combine(folder, j[0])) : ClientPlugin.Render.ShaderText.Flatten(Path.Combine(sources, j[0]), gameShaders);
                    using (var r = SharpDX.D3DCompiler.ShaderBytecode.Compile(text, j[2], j[1],
                               SharpDX.D3DCompiler.ShaderFlags.None, SharpDX.D3DCompiler.EffectFlags.None, macros.ToArray(), null, j[0]))
                        if (r.HasErrors || r.Bytecode == null) error = r.Message;
                        else
                        {
                            using (var sha = System.Security.Cryptography.SHA256.Create()) hash = " " + BitConverter.ToString(sha.ComputeHash(r.Bytecode.Data), 0, 6).Replace("-", "") + $" {r.Bytecode.Data.Length / 1024} KB {watch.ElapsedMilliseconds} ms";
                            if (ship != null)
                            {
                                key = ClientPlugin.Render.ShaderText.Key(text, j[1], new ArraySegment<string>(j, 3, j.Length - 3));
                                using (var bare = r.Bytecode.Strip(SharpDX.D3DCompiler.StripFlags.CompilerStripReflectionData | SharpDX.D3DCompiler.StripFlags.CompilerStripDebugInformation | SharpDX.D3DCompiler.StripFlags.CompilerStripTestBlobs | SharpDX.D3DCompiler.StripFlags.CompilerStripPrivateData))
                                using (var file = new System.IO.Compression.GZipStream(File.Create(Path.Combine(ship, key + ".bin")), System.IO.Compression.CompressionLevel.Optimal))
                                    file.Write(bare.Data, 0, bare.Data.Length);
                                hash += " ships as " + key;
                            }
                        }
                }
                catch (Exception e) { error = e.Message; }
                if (error != null) Interlocked.Increment(ref failed);
                lines[n] = $"{(error == null ? "OK  " : "FAIL")} {j[0]} {j[1]} [{(j.Length > 3 ? string.Join(" ", j, 3, j.Length - 3) : "-")}]{hash}" +
                           (error == null ? "" : "\n  error: " + error.Trim().Replace("\n", "\n  "));
            });
            foreach (var l in lines) Console.WriteLine(l);
            return failed == 0 ? 0 : 1;
        }

        static string FindProjectDir()
        {
            var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "FluidBox.csproj"))) d = d.Parent;
            if (d == null) throw new Exception("FluidBox.csproj not found above " + AppDomain.CurrentDomain.BaseDirectory);
            return d.FullName;
        }

        static Dictionary<string, string> Options(string[] args)
        {
            var o = new Dictionary<string, string>();
            for (int i = 1; i + 1 < args.Length; i += 2) o[args[i].TrimStart('-')] = args[i + 1];
            return o;
        }

        public static float F(Dictionary<string, string> o, string k, float d) =>
            o.TryGetValue(k, out var v) ? float.Parse(v, CultureInfo.InvariantCulture) : d;

        //------------------------------------------------------------------------------------------------------------
        // P1: the harness itself.

        static void Info(Gpu gpu)
        {
            var sw = Stopwatch.StartNew();
            string[] kernels = { "K_TEST", "K_P2G", "K_NORMALIZE", "K_DIVERGENCE", "K_JACOBI", "K_GRADIENT", "K_EXTRAP", "K_G2P" };
            foreach (var kname in kernels) gpu.Compile("HullFluidCS.hlsl", kname);
            gpu.Compile("HullFluidCS.hlsl", "K_SOR", ("PARITY", "0"));
            gpu.Compile("HullFluidCS.hlsl", "K_DIVERGENCE", ("RESIDUAL", "1"));
            Console.WriteLine($"Compiled {kernels.Length + 2} kernels as cs_5_0 in {sw.ElapsedMilliseconds} ms");

            const int n = 1 << 20;
            var test = gpu.Compile("HullFluidCS.hlsl", "K_TEST");
            var buf = gpu.Structured<int>(n);
            var k = new TestConstants { NumParticles = n };
            var cb = gpu.Constants<TestConstants>();
            gpu.SetConstants(cb, ref k);
            var timer = new StageTimer(gpu);
            for (int i = 0; i < 20; i++)
            {
                timer.Begin();
                gpu.Run(test, cb, (n + 255) / 256, new GpuBuffer[0], new[] { buf });
                timer.Mark("test 1M");
                timer.End();
            }
            var data = buf.Read<int>();
            int bad = 0;
            for (int i = 0; i < n; i++) if (data[i] != i * 2 + 1) bad++;
            Console.WriteLine($"Test dispatch over {n} ints: {bad} wrong values");
            Console.WriteLine(timer.Report());
            timer.Dispose();

            var img = new Image(256, 64);
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 256; x++) img.Set(x, y, Ramp(x / 255f));
            img.Save(Path.Combine(outDir, "p1-test.png"));
            Console.WriteLine("Wrote out/p1-test.png");
        }

        static void Disasm(Gpu gpu, string kernel, string define)
        {
            var extra = define == null ? new (string, string)[0] : new[] { (define.Split('=')[0], define.Split('=')[1]) };
            string text = gpu.Disassemble("HullFluidCS.hlsl", kernel, extra);
            string file = Path.Combine(outDir, kernel + ".asm");
            File.WriteAllText(file, text);
            Console.WriteLine($"Wrote out/{kernel}.asm");
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TestConstants { public int Nx, Ny, Nz, NumParticles; public int P0, P1, P2, P3; public float F0, F1, F2, F3, F4, F5, F6, F7; public int Q0, Q1, Q2, Q3; public int R0, R1, R2, R3; public int S0, S1, S2, S3; public float T0, T1, T2, T3; }

        //------------------------------------------------------------------------------------------------------------
        // P2: still water and a released hump.

        const float BoxX = 60, BoxZ = 28, Depth = 4, Air = 3;

        static FluidSettings Settings(Dictionary<string, string> o) => Settings(o, BoxX, BoxZ, Depth, Air);

        public static FluidSettings Settings(Dictionary<string, string> o, float boxX, float boxZ, float depth, float air)
        {
            var s = new FluidSettings();
            s.Dx = F(o, "dx", 0.5f);
            s.Nx = (int)Math.Round(boxX / s.Dx);
            s.Nz = (int)Math.Round(boxZ / s.Dx);
            s.Ny = (int)Math.Round((depth + air) / s.Dx);
            s.Solver = o.TryGetValue("solver", out var sv) && sv == "jacobi" ? Solver.Jacobi : Solver.Sor;
            s.Iterations = (int)F(o, "iters", 20);
            s.Omega = F(o, "omega", 1.7f);
            s.DensityFix = F(o, "densityfix", 0);
            s.P2G = o.TryGetValue("p2g", out var pm) && pm == "atomic" ? P2GMode.Atomic : P2GMode.Tile;
            s.SortEvery = (int)F(o, "sortevery", 8);
            // P6 cost cuts.
            s.ParticleBytes = (int)F(o, "pbytes", 80);
            s.BandCells = (int)F(o, "band", 0);
            s.OpenSortEvery = (int)F(o, "opensort", 1);
            s.Apron = (int)F(o, "apron", 0);
            s.CullAbove = (int)F(o, "cull", 0);
            s.HullRoof = F(o, "roof", 0) > 0;
            s.SurfaceLevel = F(o, "surf", 0) > 0;
            s.FuseMove = F(o, "fusemove", 1) > 0;
            s.PackedPressure = F(o, "packedp", s.Solver == Solver.Sor ? 1 : 0) > 0;
            // P5: white water (the scenes with a hull switch it on by default).
            s.White = F(o, "white", 0) > 0;
            s.WhitePool = (int)F(o, "whitepool", s.WhitePool);
            s.KTa = F(o, "kta", s.KTa); s.KWc = F(o, "kwc", s.KWc); s.KDet = F(o, "kdet", s.KDet);
            s.Spread = F(o, "spread", s.Spread);
            s.TaMin = F(o, "tamin", s.TaMin); s.TaMax = F(o, "tamax", s.TaMax);
            s.WcMin = F(o, "wcmin", s.WcMin); s.WcMax = F(o, "wcmax", s.WcMax);
            s.KMin = F(o, "kmin", s.KMin); s.KMax = F(o, "kmax", s.KMax);
            s.LifeMin = F(o, "lifemin", s.LifeMin); s.LifeMax = F(o, "lifemax", s.LifeMax);
            s.SprayVt = F(o, "sprayvt", s.SprayVt); s.BubbleRise = F(o, "rise", s.BubbleRise);
            s.BubbleDrag = F(o, "bubbledrag", s.BubbleDrag); s.Ageing = F(o, "ageing", s.Ageing);
            s.PhiSpray = F(o, "phispray", s.PhiSpray); s.PhiBubble = F(o, "phibubble", s.PhiBubble);
            return s;
        }

        /// <summary>P5: the scenes with a hull draw white water unless --white 0; the drawing options.</summary>
        public static Dictionary<string, string> WhiteDefaults(Dictionary<string, string> o)
        {
            o = new Dictionary<string, string>(o);
            if (!o.ContainsKey("white")) o["white"] = "1";
            Snapshot.FoamArea = F(o, "foamarea", Snapshot.FoamArea);
            Snapshot.FoamFade = F(o, "foamfade", Snapshot.FoamFade);
            Views.SprayRadius = F(o, "sprayradius", Views.SprayRadius);
            Views.SprayAlpha = F(o, "sprayalpha", Views.SprayAlpha);
            return o;
        }

        static Particle[] Seed(FluidSettings s, Func<float, float, float> top)
        {
            var rng = new Random(1);
            var list = new List<Particle>();
            for (int k = 0; k < s.Nz; k++)
                for (int j = 0; j < s.Ny; j++)
                    for (int i = 0; i < s.Nx; i++)
                        for (int sub = 0; sub < 8; sub++)
                        {
                            float x = i + ((sub & 1) + (float)rng.NextDouble()) * 0.5f;
                            float y = j + (((sub >> 1) & 1) + (float)rng.NextDouble()) * 0.5f;
                            float z = k + ((sub >> 2) + (float)rng.NextDouble()) * 0.5f;
                            if (y * s.Dx < top(x * s.Dx, z * s.Dx)) list.Add(new Particle { X = x, Y = y, Z = z });
                        }
            return list.ToArray();
        }

        sealed class Result
        {
            public string Name;
            public double MsPerStep;
            public string Stages;
            public double WorstSurfaceMm, FinalVolumePct, WorstVolumePct, MaxSpeed, ResidualPct;
        }

        static Result RunScene(Gpu gpu, string scene, Dictionary<string, string> o, bool verbose)
        {
            var s = Settings(o);
            float seconds = F(o, "seconds", scene == "still" ? 60 : 8);
            Func<float, float, float> top = scene == "still"
                ? (x, z) => Depth
                : (Func<float, float, float>)((x, z) =>
                {
                    float dx = x - 15, dz = z - BoxZ / 2;
                    return Depth + 1.5f * (float)Math.Exp(-(dx * dx + dz * dz) / (2 * 2.0 * 2.0));
                });
            var parts = Seed(s, top);
            if (F(o, "shuffle", 0) > 0)
            {
                // Particle order in memory: seeded cell by cell, so a GPU warp holds whole cells whose particles all hit
                // the same faces (atomic contention). Shuffled: neighbours in memory are far apart in space.
                var rng = new Random(2);
                for (int i = parts.Length - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    (parts[i], parts[j]) = (parts[j], parts[i]);
                }
            }
            var fluid = new Fluid(gpu, s, parts);
            string name = $"{scene}-{(s.Solver == Solver.Sor ? "sor" : "jacobi")}{s.Iterations}-dx{s.Dx:0.##}" +
                          (s.DensityFix > 0 ? $"-fix{s.DensityFix:0.##}" : "");
            if (verbose)
                Console.WriteLine($"{name}: {s.Nx} x {s.Ny} x {s.Nz} cells of {s.Dx} m, {fluid.NumParticles} particles, " +
                                  $"{fluid.NumFaces} faces, {seconds} s");

            var timer = new StageTimer(gpu);
            var r = new Result { Name = name };
            double[] h0 = null;
            double v0 = 0, packed0 = 0;
            int wet0 = 0;
            var frames = new List<Image>();
            float[] snapTimes = { 0, 0.5f, 1, 2, 4, 8 };
            int snap = 0;
            int steps = (int)Math.Round(seconds / s.Dt);
            for (int step = 0; step <= steps; step++)
            {
                float t = step * s.Dt;
                bool measure = step % 60 == 0 || step == steps;
                bool picture = snap < snapTimes.Length && t >= snapTimes[snap] - 1e-4f;
                if (measure || picture)
                {
                    var count = fluid.Count.Read<int>();
                    var p = fluid.ReadParticles();
                    if (step == 0)
                    {
                        // Count is filled by the first step's P2G; before it, count on the CPU.
                        count = CountOnCpu(s, p);
                    }
                    Columns(s, count, out double packed);
                    var h = TopHeights(s, p);
                    double level = 0;
                    foreach (var y in h) level += y;
                    level /= h.Length;
                    int wet = 0;
                    foreach (var n in count) if (n > 0) wet++;
                    if (h0 == null) { h0 = h; v0 = level; packed0 = packed; wet0 = wet; }
                    double worst = 0;
                    for (int c = 0; c < h.Length; c++) worst = Math.Max(worst, Math.Abs(h[c] - h0[c]));
                    double maxSpeed = 0;
                    foreach (var q in p) maxSpeed = Math.Max(maxSpeed, Math.Sqrt(q.Vx * q.Vx + q.Vy * q.Vy + q.Vz * q.Vz));
                    // Volume: the mean water level (highest particle per column) against the start, in % of the depth.
                    double volPct = 100 * (level - v0) / Depth;
                    double packedPct = 100 * (packed / packed0 - 1);
                    double wetPct = 100 * (wet / (double)wet0 - 1);
                    double resPct = 0;
                    if (step > 0)
                    {
                        var res = fluid.Residual();
                        double sum = 0; int n = 0;
                        for (int c = 0; c < res.Length; c++)
                            if (count[c] > 0) { sum += res[c] * res[c]; n++; }
                        resPct = 100 * Math.Sqrt(sum / Math.Max(n, 1)) * s.Dt;
                    }
                    if (step > 0)
                    {
                        if (scene == "still") r.WorstSurfaceMm = Math.Max(r.WorstSurfaceMm, worst * 1000);
                        r.WorstVolumePct = Math.Abs(volPct) > Math.Abs(r.WorstVolumePct) ? volPct : r.WorstVolumePct;
                        r.MaxSpeed = Math.Max(r.MaxSpeed, maxSpeed);
                        r.ResidualPct = Math.Max(r.ResidualPct, resPct);
                    }
                    r.FinalVolumePct = volPct;
                    if (verbose && measure)
                        Console.WriteLine($"  t={t,5:F1} s  surface {worst * 1000,7:F1} mm  volume {volPct,6:F2} %  " +
                                          $"wet cells {wetPct,6:F2} %  even packing {packedPct,6:F2} %  " +
                                          $"max speed {maxSpeed,6:F3} m/s  residual {resPct,6:F3} %/step");
                    if (picture)
                    {
                        frames.Add(SideSlice(s, p, t, scene == "still" ? 0.05f : 2f));
                        snap++;
                    }
                }
                if (step < steps) fluid.Step(step >= 60 ? timer : null);
            }
            r.MsPerStep = 0;
            foreach (var n in timer.Order) r.MsPerStep += timer.TotalMs[n] / timer.Frames;
            r.Stages = timer.Report();
            if (verbose)
            {
                Console.WriteLine("GPU time per step (" + gpu.AdapterName + "):");
                Console.WriteLine(r.Stages);
                string file = Path.Combine(outDir, name + ".png");
                Image.Stack(frames).Save(file);
                Console.WriteLine("Wrote out/" + name + ".png");
            }
            timer.Dispose();
            return r;
        }

        /// <summary>P6: the packed pressure solve against the plain one, from the same state: the hump, both run
        /// side by side; after each of the first steps the largest pressure difference, and after N steps the largest
        /// particle position difference.</summary>
        static void PressureTest(Gpu gpu, Dictionary<string, string> o)
        {
            var s1 = Settings(o); s1.PackedPressure = false;
            var s2 = Settings(o); s2.PackedPressure = true;
            Func<float, float, float> top = (x, z) =>
            {
                float dx = x - 15, dz = z - BoxZ / 2;
                return Depth + 1.5f * (float)Math.Exp(-(dx * dx + dz * dz) / (2 * 2.0 * 2.0));
            };
            var a = new Fluid(gpu, s1, Seed(s1, top));
            var b = new Fluid(gpu, s2, Seed(s2, top));
            int steps = (int)F(o, "steps", 60);
            for (int i = 1; i <= steps; i++)
            {
                a.Step(); b.Step();
                if (i <= 3 || i == steps)
                {
                    var pa = a.P.Read<float>(); var pb = b.P.Read<float>();
                    double d = 0, m = 0;
                    for (int c = 0; c < pa.Length; c++) { d = Math.Max(d, Math.Abs(pa[c] - pb[c])); m = Math.Max(m, Math.Abs(pa[c])); }
                    var xa = a.ReadParticles(); var xb = b.ReadParticles();
                    double dp = 0;
                    for (int c = 0; c < xa.Length; c++)
                        dp = Math.Max(dp, Math.Abs(xa[c].X - xb[c].X) + Math.Abs(xa[c].Y - xb[c].Y) + Math.Abs(xa[c].Z - xb[c].Z));
                    Console.WriteLine($"step {i}: pressure max {m:E3}, largest difference {d:E3}; particles' largest position difference {dp:E3} cells");
                }
            }
        }

        static int[] CountOnCpu(FluidSettings s, Particle[] p)
        {
            var c = new int[s.Nx * s.Ny * s.Nz];
            foreach (var q in p)
            {
                int i = Math.Min((int)q.X, s.Nx - 1), j = Math.Min((int)q.Y, s.Ny - 1), k = Math.Min((int)q.Z, s.Nz - 1);
                c[i + s.Nx * (j + s.Ny * k)]++;
            }
            return c;
        }

        /// <summary>Water column height per (x, z) column in metres, as the sum of min(particles / PPC, 1) cells; and
        /// the water volume in cells.</summary>
        static double[] Columns(FluidSettings s, int[] count, out double volume)
        {
            var h = new double[s.Nx * s.Nz];
            volume = 0;
            for (int k = 0; k < s.Nz; k++)
                for (int i = 0; i < s.Nx; i++)
                {
                    double sum = 0;
                    for (int j = 0; j < s.Ny; j++)
                        sum += Math.Min(count[i + s.Nx * (j + s.Ny * k)] / (double)s.PPC, 1.0);
                    h[i + s.Nx * k] = sum * s.Dx;
                    volume += sum;
                }
            return h;
        }

        /// <summary>The highest particle of each (x, z) column, in metres: the surface as the particles show it.</summary>
        static double[] TopHeights(FluidSettings s, Particle[] p)
        {
            var h = new double[s.Nx * s.Nz];
            foreach (var q in p)
            {
                int i = Math.Min((int)q.X, s.Nx - 1), k = Math.Min((int)q.Z, s.Nz - 1);
                h[i + s.Nx * k] = Math.Max(h[i + s.Nx * k], q.Y * s.Dx);
            }
            return h;
        }

        static void Sweep(Gpu gpu, Dictionary<string, string> baseOpt)
        {
            var runs = new List<(string scene, string solver, int iters, float fix)>
            {
                ("still", "jacobi", 40, 0), ("still", "jacobi", 100, 0), ("still", "sor", 20, 0), ("still", "sor", 40, 0),
                ("hump", "jacobi", 40, 0), ("hump", "jacobi", 100, 0), ("hump", "sor", 10, 0), ("hump", "sor", 20, 0),
                ("hump", "sor", 40, 0), ("hump", "sor", 20, 0.5f), ("hump", "sor", 40, 0.5f),
            };
            var results = new List<Result>();
            foreach (var (scene, solver, iters, fix) in runs)
            {
                var o = new Dictionary<string, string>(baseOpt)
                {
                    ["solver"] = solver, ["iters"] = iters.ToString(), ["densityfix"] = fix.ToString(CultureInfo.InvariantCulture),
                };
                if (!o.ContainsKey("seconds")) o["seconds"] = scene == "still" ? "10" : "8";
                var r = RunScene(gpu, scene, o, false);
                results.Add(r);
                Console.WriteLine($"{r.Name,-28} {r.MsPerStep,6:F3} ms/step  surface {r.WorstSurfaceMm,6:F1} mm  " +
                                  $"volume worst {r.WorstVolumePct,6:F2} % end {r.FinalVolumePct,6:F2} %  " +
                                  $"residual {r.ResidualPct,6:F3} %/step  max speed {r.MaxSpeed,6:F3} m/s");
            }
        }

        //------------------------------------------------------------------------------------------------------------
        // Pictures.

        /// <summary>Side view of the particles in the middle slab (one cell thick), coloured by speed (0..vmax), with
        /// the starting water line in grey and the time written in the corner.</summary>
        static Image SideSlice(FluidSettings s, Particle[] p, float t, float vmax)
        {
            const int px = 8;
            var img = new Image(s.Nx * px, s.Ny * px);
            img.Fill(0xFF101418);
            int line = s.Ny * px - 1 - (int)(Depth / s.Dx * px);
            for (int x = 0; x < img.W; x += 2) img.Set(x, line, 0xFF505050);
            float zc = s.Nz * 0.5f;
            foreach (var q in p)
            {
                if (Math.Abs(q.Z - zc) > 0.5f) continue;
                float speed = (float)Math.Sqrt(q.Vx * q.Vx + q.Vy * q.Vy + q.Vz * q.Vz);
                uint c = Ramp(Math.Min(speed / vmax, 1));
                int x = (int)(q.X * px), y = s.Ny * px - 1 - (int)(q.Y * px);
                img.Set(x, y, c);
                img.Set(x + 1, y, c);
                img.Set(x, y + 1, c);
                img.Set(x + 1, y + 1, c);
            }
            img.Text($"t={t:0.0}s  0..{vmax:0.##} m/s");
            return img;
        }

        /// <summary>Dark blue (0) through cyan and white to red (1).</summary>
        static uint Ramp(float v)
        {
            v = Math.Max(0, Math.Min(1, v));
            float r, g, b;
            if (v < 0.33f) { float a = v / 0.33f; r = 0.1f; g = 0.3f + 0.5f * a; b = 0.8f + 0.2f * a; }
            else if (v < 0.66f) { float a = (v - 0.33f) / 0.33f; r = 0.1f + 0.9f * a; g = 0.8f + 0.2f * a; b = 1; }
            else { float a = (v - 0.66f) / 0.34f; r = 1; g = 1 - 0.8f * a; b = 1 - 0.9f * a; }
            return 0xFF000000u | ((uint)(r * 255) << 16) | ((uint)(g * 255) << 8) | (uint)(b * 255);
        }
    }
}
