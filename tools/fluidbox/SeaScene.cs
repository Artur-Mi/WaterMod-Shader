using System;
using System.Collections.Generic;
using System.IO;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;

namespace FluidBox
{
    /// <summary>The small waves of the open sea on the GPU (SeaWavesCS.hlsl), as the plugin runs them.</summary>
    sealed class SeaOnGpu : IDisposable
    {
        const int N = SeaSpectrum.N, Tiles = SeaSpectrum.Tiles;
        public readonly Vector4[] Waves = SeaSpectrum.Build();
        readonly Gpu gpu;
        readonly ComputeShader rows, columns;
        readonly GpuBuffer waves, half;
        readonly SharpDX.Direct3D11.Buffer clock;
        readonly Texture2D map;
        readonly UnorderedAccessView uav;
        public readonly ShaderResourceView Srv;

        public SeaOnGpu(Gpu gpu)
        {
            this.gpu = gpu;
            rows = gpu.Compile("SeaWavesCS.hlsl", "K_ROWS");
            columns = gpu.Compile("SeaWavesCS.hlsl", "K_COLUMNS");
            waves = gpu.Structured(Waves.Length, Waves);
            half = gpu.StructuredStride(8, Waves.Length, null);
            clock = gpu.ConstantsBytes(64);
            map = new Texture2D(gpu.Device, new Texture2DDescription
            {
                Width = N, Height = N, ArraySize = Tiles, MipLevels = 0, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0),
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess | BindFlags.RenderTarget, OptionFlags = ResourceOptionFlags.GenerateMipMaps,
            });
            Srv = new ShaderResourceView(gpu.Device, map);
            uav = new UnorderedAccessView(gpu.Device, map);
        }

        public void Update(double seconds, StageTimer timer = null)
        {
            var k = new Vector4[4];
            k[0].X = (float)(seconds / SeaSpectrum.Period % 1);
            for (int c = 0; c < Tiles; c++) k[1 + c].X = (float)(2 * Math.PI / SeaSpectrum.Size[c]);
            gpu.Ctx.UpdateSubresource(k, clock);
            var cs = gpu.Ctx.ComputeShader;
            timer?.Begin();
            cs.SetConstantBuffer(0, clock);
            cs.Set(rows); cs.SetShaderResource(0, waves.Srv); cs.SetUnorderedAccessView(0, half.Uav);
            gpu.Ctx.Dispatch(N, Tiles, 1);
            timer?.Mark("rows");
            cs.SetUnorderedAccessView(0, null);
            cs.Set(columns); cs.SetShaderResource(0, half.Srv); cs.SetUnorderedAccessView(0, uav);
            gpu.Ctx.Dispatch(N, Tiles, 1);
            cs.SetUnorderedAccessView(0, null); cs.SetShaderResource(0, null);
            timer?.Mark("columns");
            gpu.Ctx.GenerateMips(Srv);
            timer?.Mark("mips");
            timer?.End();
        }

        /// <summary>One level of a tile: rows of (slope x, slope z, squares).</summary>
        public Vector4[] Read(int tile, int level)
        {
            int n = N >> level, levels = 9;
            using (var copy = new Texture2D(gpu.Device, new Texture2DDescription
                   { Width = n, Height = n, ArraySize = 1, MipLevels = 1, Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }))
            {
                gpu.Ctx.CopySubresourceRegion(map, tile * levels + level, null, copy, 0);
                var box = gpu.Ctx.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                var all = new Vector4[n * n];
                for (int y = 0; y < n; y++)
                {
                    var line = new ushort[4 * n];
                    SharpDX.Utilities.Read(box.DataPointer + y * box.RowPitch, line, 0, line.Length);
                    for (int x = 0; x < n; x++) all[y * n + x] = new Vector4(Float(line[4 * x]), Float(line[4 * x + 1]), Float(line[4 * x + 2]), Float(line[4 * x + 3]));
                }
                gpu.Ctx.UnmapSubresource(copy, 0);
                return all;
            }
        }

        static float Float(ushort half)
        {
            int e = half >> 10 & 31, m = half & 1023;
            return (float)((half >> 15 == 1 ? -1 : 1) * (e == 0 ? m * Math.Pow(2, -24) : (1 + m / 1024.0) * Math.Pow(2, e - 15)));
        }

        public void Dispose() { uav.Dispose(); Srv.Dispose(); map.Dispose(); }
    }

    static class SeaScene
    {
        /// <summary>The transform against a plain sum over all waves, and the tiles' place in the world.</summary>
        public static void Check(Gpu gpu, Action<string, double, double, string> say)
        {
            using (var sea = new SeaOnGpu(gpu))
            {
                const int N = SeaSpectrum.N;
                const double t = 123.4;
                sea.Update(t);
                double worst = 0, spread = 0, top = 0;
                var random = new Random(3);
                for (int c = 0; c < SeaSpectrum.Tiles; c++)
                {
                    var fine = sea.Read(c, 0);
                    double step = 2 * Math.PI / SeaSpectrum.Size[c];
                    for (int probe = 0; probe < 6; probe++)
                    {
                        int px = random.Next(N), pz = random.Next(N);
                        double sx = 0, sz = 0;
                        for (int j = 0; j < N; j++)
                        for (int i = 0; i < N; i++)
                        {
                            var w = sea.Waves[(c * N + j) * N + i];
                            if (w.X == 0 && w.Y == 0) continue;
                            int mx = i < N / 2 ? i : i - N, mz = j < N / 2 ? j : j - N;
                            // The real wave of this one and its mirror image: twice the real part
                            double at = 2 * Math.PI * ((double)(mx * px + mz * pz) / N - w.Z * t / SeaSpectrum.Period);
                            double d = -2 * (w.X * Math.Sin(at) + w.Y * Math.Cos(at)) * step;
                            sx += d * mx; sz += d * mz;
                        }
                        var g = fine[pz * N + px];
                        worst = Math.Max(worst, Math.Max(Math.Abs(g.X - sx), Math.Abs(g.Y - sz)));
                    }
                    var one = sea.Read(c, 8)[0];
                    spread = Math.Max(spread, Math.Abs((one.Z + one.W) / SeaSpectrum.Variance[c] - 1));
                    top = Math.Max(top, Math.Max(Math.Abs(one.X), Math.Abs(one.Y)));
                }
                say("sea waves: the slopes against a plain sum over all waves", worst, 0.002, "");
                say("sea waves: how rough each tile is, against the spectrum (share)", spread, 0.25, "");
                say("sea waves: the mean slope of a tile", top, 0.002, "");
            }

            // A point of the world keeps its place on every tile while the camera moves on
            var place = new SeaPlacement();
            Vector3D camera = Vector3D.Normalize(new Vector3D(0.3, 0.8, -0.5)) * 59289, point = camera + Vector3D.CalculatePerpendicularVector(Vector3D.Normalize(camera)) * 40;
            place.Move(camera);
            var before = At(place, point - camera);
            Vector3D ahead = Vector3D.Normalize(point - camera);
            for (int i = 0; i < 80; i++) place.Move(camera += ahead);
            var after = At(place, point - camera);
            double off = 0;
            for (int i = 0; i < before.Length; i++)
            {
                double d = after[i] - before[i];
                off = Math.Max(off, Math.Abs(d - Math.Round(d)) * SeaSpectrum.Size[i / 2]);
            }
            say("sea waves: a place in the world stays on its wave as the camera passes (m)", off, 0.02, "");
        }

        static double[] At(SeaPlacement place, Vector3D p)
        {
            var o = new double[place.Rows.Length];
            for (int i = 0; i < o.Length; i++) o[i] = Vector3D.Dot((Vector3D)new Vector3(place.Rows[i].X, place.Rows[i].Y, place.Rows[i].Z), p) + place.Rows[i].W;
            return o;
        }

        static readonly (string name, double height, double pitch, double heading, double sun, float swell)[] Views =
        {
            ("2 m above it, noon", 2, -9, 20, 55, 1), ("a deck, 12 m", 12, -12, 20, 55, 1), ("12 m, into a low sun", 12, -9, 90, 9, 1),
            ("12 m, calm weather", 12, -12, 20, 55, 0.1f), ("60 m", 60, -22, 20, 55, 1), ("300 m, down", 300, -45, 20, 55, 1), ("night, a lamp 6 m up, 45 m off", 8, -9, 20, -20, 1),
        };

        /// <summary>The constants of SeaPictureCS.hlsl. Angles in degrees.</summary>
        public static Vector4[] Constants(int w, int h, double height, double pitch, double heading, double sun, float swell, float body, float exposure)
        {
            var place = new SeaPlacement();
            var k = new Vector4[17];
            double state = MathHelper.Clamp(0.3 + 0.7 * swell, 0.3, 2), up = pitch * Math.PI / 180, head = heading * Math.PI / 180, high = sun * Math.PI / 180;
            var ahead = new Vector3((float)(Math.Cos(up) * Math.Sin(head)), (float)Math.Sin(up), (float)(-Math.Cos(up) * Math.Cos(head)));
            var side = Vector3.Normalize(Vector3.Cross(ahead, Vector3.Up));
            place.Move(new Vector3D(0, 59289 + height, 0));
            k[0] = new Vector4(w, h, 0.45f, (float)state);
            k[1] = new Vector4((float)height, 59289, 100, swell);
            k[2] = new Vector4(ahead, 0); k[3] = new Vector4(side, 0); k[4] = new Vector4(Vector3.Cross(side, ahead), 0);
            k[5] = new Vector4((float)Math.Cos(high), (float)Math.Sin(high), 0, 0);
            Array.Copy(place.Rows, 0, k, 6, 6);
            k[12] = new Vector4((float)SeaSpectrum.Size[0], (float)SeaSpectrum.Size[1], (float)SeaSpectrum.Size[2], SeaSpectrum.Unresolved);
            k[13] = new Vector4(SeaSpectrum.Variance[0], SeaSpectrum.Variance[1], SeaSpectrum.Variance[2], 0);
            k[14] = new Vector4(0, body, sun < 0 ? 12 * exposure : exposure, 0);
            return k;
        }

        public static void Run(Gpu gpu, Dictionary<string, string> opt, string outDir)
        {
            int w = 960, h = 420;
            float body = opt.ContainsKey("body") ? float.Parse(opt["body"]) : 0.6f, exposure = opt.ContainsKey("exposure") ? float.Parse(opt["exposure"]) : 0.16f;
            var picture = gpu.Compile("SeaPictureCS.hlsl", "SEA_PICTURE");
            var constants = gpu.ConstantsBytes(16 * 17);
            var pixels = gpu.StructuredStride(4, w * h, null);
            using (var sea = new SeaOnGpu(gpu))
            using (var timer = new StageTimer(gpu))
            using (var repeat = new SamplerState(gpu.Device, new SamplerStateDescription
                   { Filter = Filter.Anisotropic, MaximumAnisotropy = 8, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Wrap, ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue }))
            {
                for (int i = 0; i < 200; i++) sea.Update(i / 60.0, timer);
                Console.WriteLine(timer.Report());
                var list = new List<Image>();
                foreach (var view in Views)
                {
                    var both = new Image(2 * w + 4, h);
                    for (int old = 1; old >= 0; old--)
                    {
                        var k = Constants(w, h, view.height, view.pitch, view.heading, view.sun, view.swell, body, exposure);
                        k[14].X = old;
                        var ahead = k[2];
                        if (view.sun < 0) k[15] = new Vector4(ahead.X * 45, 6 - (float)view.height, ahead.Z * 45, 60);
                        sea.Update(100);
                        gpu.Ctx.UpdateSubresource(k, constants);
                        var cs = gpu.Ctx.ComputeShader;
                        cs.Set(picture); cs.SetConstantBuffer(0, constants); cs.SetShaderResource(0, sea.Srv); cs.SetSampler(0, repeat); cs.SetUnorderedAccessView(0, pixels.Uav);
                        gpu.Ctx.Dispatch((w + 7) / 8, (h + 7) / 8, 1);
                        cs.SetUnorderedAccessView(0, null); cs.SetShaderResource(0, null);
                        var px = pixels.Read<uint>();
                        for (int y = 0; y < h; y++) Array.Copy(px, y * w, both.Px, y * both.W + (old == 1 ? 0 : w + 4), w);
                        both.Labels.Add((old == 1 ? 0 : w + 4, 0, (old == 1 ? "before: " : "FFT waves, new light: ") + view.name));
                    }
                    list.Add(both);
                }
                string file = Path.Combine(outDir, "sea.png");
                Image.Stack(list).Save(file);
                Console.WriteLine(file);
            }
        }
    }
}
