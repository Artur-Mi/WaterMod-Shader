using System;
using System.Collections.Generic;
using System.IO;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;

namespace FluidBox
{
    /// <summary>
    /// What the sea mirrors of a boat and of trees: the plugin's way (SeaMirrorCS.hlsl, SeaMirror.hlsli) beside the exact mirror image of the
    /// same waves, with one ray per pixel, and with many as it should look.
    ///   FluidBox.exe mirror [--level low|medium|high] [--looks N] [--taps N] [--block 2|4] [--reach M] [--view N] [--tag NAME]
    /// </summary>
    static class MirrorScene
    {
        const int W = 960, H = 540, Boxes = 7;

        static readonly (string name, float height, float pitch, float away, float heading, float swell)[] Views =
        {
            ("off the bow, 7 m up", 7, -16, 20, 55, 1), ("beside it, 4 m up", 4, -8, 24, 8, 1), ("close, 2 m up", 2, -14, 8, 20, 1),
            ("calm weather, 4 m up", 4, -8, 24, 8, 0.1f), ("from a mast, 15 m up, 90 m off", 15, -9, 90, 30, 1), ("past a post near the eye", 4, -8, 24, 8, 1), ("trees, 45 m off", 3, -5, 45, 0, 1),
        };

        // A slim boat, 18 x 4.5 m: hull, foredeck, cabin, its roof, mast, funnel. x ahead, y over the sea
        static readonly (Vector3 lo, Vector3 hi, Vector3 paint)[] Boat =
        {
            (new Vector3(-9, -1, -2.25f), new Vector3(9, 1.5f, 2.25f), new Vector3(0.04f, 0.12f, 0.32f)),
            (new Vector3(4, 1.5f, -2.25f), new Vector3(9, 2.2f, 2.25f), new Vector3(0.04f, 0.12f, 0.32f)),
            (new Vector3(-6, 1.5f, -1.6f), new Vector3(-1.5f, 4, 1.6f), new Vector3(0.7f, 0.7f, 0.68f)),
            (new Vector3(-8, 4, -2), new Vector3(-1, 4.2f, 2), new Vector3(0.8f, 0.8f, 0.8f)),
            (new Vector3(-1.2f, 1.5f, -0.15f), new Vector3(-0.9f, 7, 0.15f), new Vector3(0.5f, 0.5f, 0.5f)),
            (new Vector3(1, 1.5f, -0.6f), new Vector3(2.2f, 2.6f, 0.6f), new Vector3(0.8f, 0.6f, 0.05f)),
        };
        // Leaves (every second one) with their trunks, on a low shore
        static readonly (Vector3 lo, Vector3 hi, Vector3 paint)[] Trees =
        {
            (new Vector3(-60, -1, -80), new Vector3(60, 0.6f, 0), new Vector3(0.1f, 0.2f, 0.04f)),
            (new Vector3(-17, 2.2f, -2.4f), new Vector3(-7, 11, -2), new Vector3(0.03f, 0.07f, 0.015f)), (new Vector3(-12.3f, 0.5f, -2.8f), new Vector3(-11.7f, 4, -2.5f), new Vector3(0.12f, 0.09f, 0.06f)),
            (new Vector3(-4, 1.8f, -4.4f), new Vector3(6, 9.5f, -4), new Vector3(0.03f, 0.07f, 0.015f)), (new Vector3(0.7f, 0.5f, -4.8f), new Vector3(1.3f, 4, -4.5f), new Vector3(0.12f, 0.09f, 0.06f)),
            (new Vector3(11, 1.5f, -1.4f), new Vector3(18, 7, -1), new Vector3(0.03f, 0.07f, 0.015f)), (new Vector3(14, 0.5f, -1.8f), new Vector3(14.5f, 3, -1.5f), new Vector3(0.12f, 0.09f, 0.06f)),
        };
        const int Post = 5, Wood = 6, Times = 40;

        /// <summary>As SeaMirror.cs has them: looks, taps, pixels per texel, reach.</summary>
        static (int, int, int, float) Level(string name) => name == "low" ? (4, 3, 4, 250) : name == "high" ? (8, 6, 2, 400) : (5, 4, 2, 250);

        static Texture2D Texture(Gpu gpu, int w, int h, Format format, int levels) => new Texture2D(gpu.Device, new Texture2DDescription
        {
            Width = w, Height = h, ArraySize = 1, MipLevels = levels, Format = format, SampleDescription = new SampleDescription(1, 0),
            BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess | (levels == 1 ? 0 : BindFlags.RenderTarget),
            OptionFlags = levels == 1 ? ResourceOptionFlags.None : ResourceOptionFlags.GenerateMipMaps,
        });

        /// <summary>For the command "field": is a boat's mirror image there, is it no grainier than it may be, and is nothing else mirrored?</summary>
        public static void Check(Gpu gpu, Action<string, double, double, string> say)
        {
            foreach (var level in new[] { "low", "medium", "high" })
            foreach (var view in new[] { "1", "5", "6" }) Run(gpu, new Dictionary<string, string> { ["view"] = view, ["level"] = level }, null, say);
        }

        public static void Run(Gpu gpu, Dictionary<string, string> opt, string outDir, Action<string, double, double, string> say = null)
        {
            string levelName = opt.TryGetValue("level", out var asked) ? asked : "medium";
            var (looks, taps, block, reach) = Level(levelName);
            looks = (int)Program.F(opt, "looks", looks); taps = (int)Program.F(opt, "taps", taps); block = (int)Program.F(opt, "block", block); reach = Program.F(opt, "reach", reach);
            int only = (int)Program.F(opt, "view", -1);
            var copyScene = gpu.Compile("SeaPictureCS.hlsl", "SEA_COPY");
            var picture = gpu.Compile("SeaPictureCS.hlsl", "SEA_BOAT");
            var constants = gpu.ConstantsBytes(16 * 17);
            var timed = gpu.Compile("SeaPictureCS.hlsl", "SEA_BOAT", ("SEA_TIMED", "1"));
            var small = gpu.Compile("SeaMirrorCS.hlsl", "SEA_MIRROR");
            var boat = gpu.ConstantsBytes(16 * (4 + 3 * Boxes));
            var stub = gpu.ConstantsBytes(32);           // FrameStub.hlsli: the resolution, the near plane
            var screenRays = gpu.ConstantsBytes(16 * 5);
            int smallW = (W + block - 1) / block, smallH = (H + block - 1) / block;
            var copy = gpu.StructuredStride(16, W * H, null);
            var pixels = gpu.StructuredStride(4, W * H, null);
            var list = new List<Image>();
            using (var color = Texture(gpu, W, H, Format.R16G16B16A16_Float, 1)) using (var depth = Texture(gpu, W, H, Format.R32_Float, 1))
            using (var things = Texture(gpu, smallW, smallH, Format.R16G16_Float, 0)) using (var light = Texture(gpu, smallW, smallH, Format.R16G16B16A16_Float, 0))
            using (var colorIn = new ShaderResourceView(gpu.Device, color)) using (var depthIn = new ShaderResourceView(gpu.Device, depth))
            using (var thingsIn = new ShaderResourceView(gpu.Device, things)) using (var lightIn = new ShaderResourceView(gpu.Device, light))
            using (var colorOut = new UnorderedAccessView(gpu.Device, color)) using (var depthOut = new UnorderedAccessView(gpu.Device, depth))
            using (var thingsOut = new UnorderedAccessView(gpu.Device, things)) using (var lightOut = new UnorderedAccessView(gpu.Device, light))
            using (var clamped = new SamplerState(gpu.Device, new SamplerStateDescription
                   { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue }))
            using (var sea = new SeaOnGpu(gpu))
            using (var timer = new StageTimer(gpu))
            using (var repeat = new SamplerState(gpu.Device, new SamplerStateDescription
                   { Filter = Filter.Anisotropic, MaximumAnisotropy = 8, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Wrap, ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue }))
            {
                sea.Update(100);
                var costs = new List<string>();
                for (int n = 0; n < Views.Length; n++)
                {
                    if (only >= 0 && n != only) continue;
                    var v = Views[n];
                    var k = SeaScene.Constants(W, H, v.height, v.pitch, 20, 50, v.swell, 0.6f, 0.16f);
                    var b = new Vector4[4 + 3 * Boxes];
                    var model = n == Wood ? Trees : Boat;
                    var ahead = Vector3.Normalize(new Vector3(k[2].X, 0, k[2].Z));
                    b[0] = new Vector4(ahead.X * v.away, -v.height, ahead.Z * v.away, (float)((20 + v.heading) * Math.PI / 180));
                    for (int i = 0; i < model.Length; i++)
                    {
                        b[2 + i] = new Vector4((model[i].lo + model[i].hi) / 2, 0);
                        b[2 + Boxes + i] = new Vector4((model[i].hi - model[i].lo) / 2, 0);
                        b[2 + 2 * Boxes + i] = new Vector4(model[i].paint, n == Wood && i % 2 == 1 ? 1 : 0);
                    }
                    if (n == Post)
                    {
                        // A post 2.5 m ahead of the eye, in the boat's own axes
                        double c = Math.Cos(b[0].W), s = Math.Sin(b[0].W), x = ahead.X * (2.5 - v.away), z = ahead.Z * (2.5 - v.away);
                        b[2 + Boat.Length] = new Vector4((float)(c * x + s * z), v.height - 1, (float)(-s * x + c * z), 0);
                        b[2 + Boxes + Boat.Length] = new Vector4(0.06f, 1.2f, 0.06f, 0);
                        b[2 + 2 * Boxes + Boat.Length] = new Vector4(0.7f, 0.1f, 0.05f, 0);
                    }
                    int looksNow = looks;
                    string name = "";
                    uint[] Draw(int way, int samples, float reachNow)
                    {
                        b[1] = new Vector4(way, 0, reachNow, samples);
                        b[2 + 3 * Boxes] = new Vector4(looksNow, taps, block, 0);
                        b[3 + 3 * Boxes] = new Vector4(W / (float)block, H / (float)block, W / (float)(smallW * block), H / (float)(smallH * block));
                        var ray = new Vector4[5];
                        Vector3 rayAhead = new Vector3(k[2].X, k[2].Y, k[2].Z), raySide = new Vector3(k[3].X, k[3].Y, k[3].Z) * k[0].Z * W / H, rayUp = new Vector3(k[4].X, k[4].Y, k[4].Z) * k[0].Z;
                        ray[0] = new Vector4(rayAhead - raySide + rayUp, W); ray[1] = new Vector4(2 * raySide, H); ray[2] = new Vector4(-2 * rayUp, block);
                        ray[3] = new Vector4(0, 1, 0, v.height); ray[4] = new Vector4(-v.swell, 0.5f / k[1].Y, 0.6f * v.height, 0);
                        gpu.Ctx.UpdateSubresource(ray, screenRays);
                        gpu.Ctx.UpdateSubresource(new[] { new Vector4(W, H, 0.05f, 0), Vector4.Zero }, stub);
                        gpu.Ctx.UpdateSubresource(k, constants);
                        gpu.Ctx.UpdateSubresource(b, boat);
                        var cs = gpu.Ctx.ComputeShader;
                        cs.SetConstantBuffer(0, constants); cs.SetConstantBuffer(1, boat); cs.SetSampler(0, repeat);
                        cs.Set(copyScene); cs.SetUnorderedAccessView(0, copy.Uav); cs.SetUnorderedAccessView(1, colorOut); cs.SetUnorderedAccessView(2, depthOut);
                        if (samples > 0) gpu.Ctx.Dispatch((W + 7) / 8, (H + 7) / 8, 1);
                        cs.SetUnorderedAccessView(1, null); cs.SetUnorderedAccessView(2, null);
                        if (samples == 0) timer.Begin();
                        if (looksNow > 0)
                        {
                            cs.Set(small); cs.SetConstantBuffer(0, stub); cs.SetConstantBuffer(1, screenRays);
                            cs.SetUnorderedAccessView(0, thingsOut); cs.SetUnorderedAccessView(1, lightOut); cs.SetShaderResource(0, colorIn); cs.SetShaderResource(1, depthIn);
                            gpu.Ctx.Dispatch((smallW + 7) / 8, (smallH + 7) / 8, 1);
                            cs.SetUnorderedAccessView(0, null); cs.SetUnorderedAccessView(1, null); cs.SetShaderResource(0, null); cs.SetShaderResource(1, null);
                            gpu.Ctx.GenerateMips(thingsIn); gpu.Ctx.GenerateMips(lightIn);
                            cs.SetConstantBuffer(0, constants); cs.SetConstantBuffer(1, boat);
                            if (samples == 0) timer.Mark(name.EndsWith("cold") ? "cold" : "copy");
                        }
                        cs.SetUnorderedAccessView(0, null);
                        cs.Set(samples == 0 ? timed : picture); cs.SetShaderResource(0, sea.Srv); cs.SetShaderResource(1, thingsIn); cs.SetShaderResource(2, lightIn); cs.SetSampler(1, clamped); cs.SetUnorderedAccessView(0, pixels.Uav);
                        gpu.Ctx.Dispatch((W + 7) / 8, (H + 7) / 8, 1);
                        if (samples == 0) { timer.Mark(name); timer.End(); }
                        cs.SetUnorderedAccessView(0, null); cs.SetShaderResource(0, null); cs.SetShaderResource(1, null); cs.SetShaderResource(2, null);
                        return samples == 0 ? null : pixels.Read<uint>();     // reading back lets the GPU slow down between two timings
                    }
                    var boxes = (Vector4[])b.Clone();
                    uint[] mine = Draw(0, 1, reach);
                    var hull = copy.Read<Vector4>();     // before the boat is taken away
                    uint[] one = Draw(1, 1, reach), want = Draw(1, 16, reach);
                    b[0].Y = -1e5f;                      // the same sea with no boat
                    uint[] none = Draw(1, 8, reach), bare = Draw(0, 1, reach);
                    foreach (var what in say == null ? new[] { "", " nothing" } : new string[0])
                    {
                        b[0].Y = -v.height;
                        if (what != "")
                        {
                            // Nothing to mirror, but an island 4 km off: a game's horizon is never empty
                            double c = Math.Cos(b[0].W), s = Math.Sin(b[0].W), x = ahead.X * (4000 - v.away), z = ahead.Z * (4000 - v.away);
                            Array.Clear(b, 2, 2 * Boxes);
                            b[2] = new Vector4((float)(c * x + s * z), 0, (float)(-s * x + c * z), 0);
                            b[2 + Boxes] = new Vector4(500, 200, 500, 0);
                        }
                        Draw(0, 1, reach);               // the scene's copy, not timed
                        for (int i = -30; i < Times; i++)       // the first ones untimed, until the GPU runs at its full speed
                        {
                            looksNow = 0; name = v.name + what + " without" + (i < 0 ? " cold" : ""); Draw(0, 0, reach);
                            looksNow = looks; name = v.name + what + " with" + (i < 0 ? " cold" : ""); Draw(0, 0, reach);
                        }
                    }
                    boxes.CopyTo(b, 0);
                    b[0].Y = -v.height;
                    costs.Add(v.name);
                    looksNow = looks;

                    // Only the sea that should show the boat: where the picture with many rays differs from the sea without it, below the hull itself
                    int wrong = 0;
                    double off = 0, plain = 0, grain = 0, grainWant = 0, grainSea = 0, strength = 0, against = 0; int count = 0;
                    for (int y = 1; y < H - 1; y++)
                    for (int x = 1; x < W - 1; x++)
                    {
                        int i = y * W + x;
                        if (hull[i].W < 1e6f) continue;
                        if (Far(want[i], none[i]) < 1 && Far(mine[i], bare[i]) > 8) wrong++;
                        if (Far(want[i], none[i]) < 6) continue;
                        count++;
                        off += Far(mine[i], want[i]); plain += Far(none[i], want[i]);
                        grain += Rough(mine, i); grainWant += Rough(want, i); grainSea += Rough(bare, i);
                        // How much of the change the boat should make is there
                        for (int s = 0; s < 24; s += 8)
                        {
                            double d = Part(want[i], s) - Part(none[i], s);
                            strength += d * (Part(mine[i], s) - Part(none[i], s)); against += d * d;
                        }
                    }
                    if (say != null)
                    {
                        say($"mirror {levelName}, {v.name}: how much of the image is missing or too much", Math.Abs(1 - strength / against), 0.25, "");
                        say($"mirror {levelName}, {v.name}: its grain, times that of the exact image", grain / grainWant, 1.7, "");
                        // Not under the trees: there it counts the faint edge of the low shore, which the exact image loses with the rays that dive
                        if (n != Wood) say($"mirror {levelName}, {v.name}: water that mirrors a boat and should not", wrong, 200, "px");
                        continue;
                    }
                    Console.WriteLine($"  {v.name,-32} {count,6} px: off by {off / count:0.0} (nothing mirrored {plain / count:0.0}), strength {strength / against:0.00} of 1, grain {grain / count:0.0} (should be {grainWant / count:0.0}, the sea alone {grainSea / count:0.0}), a boat where none is mirrored: {wrong} px");
                    var row = new Image(3 * W + 8, H);
                    foreach (var (px, at, what) in new[] { (mine, 0, "the plugin's way: "), (one, W + 4, "exact, one ray: "), (want, 2 * W + 8, "as it should look: ") })
                    {
                        for (int y = 0; y < H; y++) Array.Copy(px, y * W, row.Px, y * row.W + at, W);
                        row.Labels.Add((at, 0, what + v.name));
                    }
                    list.Add(row);
                }
                if (say != null) return;
                // The game's picture is 2.5 times as large
                Console.WriteLine("  cost of the mirror (in the game about 2.5 times that): with it there, with only an island on the horizon");
                Console.WriteLine($"  the small copy, part of it       {timer.TotalMs["copy"] / Times / 2 / costs.Count:0.000} ms");
                foreach (var view in costs)
                {
                    double With(string what) => timer.TotalMs["copy"] / Times / 2 / costs.Count + (timer.TotalMs[view + what] - timer.TotalMs[view + (what.Contains("nothing") ? " nothing without" : " without")]) / Times;
                    Console.WriteLine($"  {view,-32} {With(" with"):0.000} ms, {With(" nothing with"):0.000} ms    (without {timer.TotalMs[view + " without"] / Times:0.000} ms, {timer.TotalMs[view + " nothing without"] / Times:0.000} ms)");
                }
            }
            string file = Path.Combine(outDir, "mirror" + (opt.TryGetValue("tag", out var tag) ? "-" + tag : "") + ".png");
            Image.Stack(list).Save(file);
            Console.WriteLine(file);
        }

        static double Part(uint c, int shift) => c >> shift & 255;
        static double Far(uint a, uint b) => (Math.Abs(Part(a, 0) - Part(b, 0)) + Math.Abs(Part(a, 8) - Part(b, 8)) + Math.Abs(Part(a, 16) - Part(b, 16))) / 3;
        /// <summary>How much a pixel stands out from its four neighbours.</summary>
        static double Rough(uint[] p, int i)
        {
            double sum = 0;
            for (int s = 0; s < 24; s += 8) sum += Math.Abs(Part(p[i], s) - (Part(p[i - 1], s) + Part(p[i + 1], s) + Part(p[i - W], s) + Part(p[i + W], s)) / 4);
            return sum / 3;
        }
    }
}
