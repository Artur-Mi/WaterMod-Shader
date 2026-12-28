using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using VRageMath;

namespace FluidBox
{
    /// <summary>
    /// What the sea mirrors of a boat: the plugin's march over the screen (SeaMirror.hlsli) beside the exact mirror image of the same waves,
    /// with one ray per pixel, and with many as it should look.
    ///   FluidBox.exe mirror [--steps N] [--reach M] [--view N] [--tag NAME]
    /// </summary>
    static class MirrorScene
    {
        const int W = 960, H = 540, Boxes = 7;

        static readonly (string name, float height, float pitch, float away, float heading, float swell)[] Views =
        {
            ("off the bow, 7 m up", 7, -16, 20, 55, 1), ("beside it, 4 m up", 4, -8, 24, 8, 1), ("close, 2 m up", 2, -14, 8, 20, 1),
            ("calm weather, 4 m up", 4, -8, 24, 8, 0.1f), ("from a mast, 15 m up, 90 m off", 15, -9, 90, 30, 1), ("past a post near the eye", 4, -8, 24, 8, 1),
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

        /// <summary>For the command "field": is a boat's mirror image there, is it no grainier than it may be, and is nothing else mirrored?</summary>
        public static void Check(Gpu gpu, Action<string, double, double, string> say)
        {
            foreach (var view in new[] { "1", "5" }) Run(gpu, new Dictionary<string, string> { ["view"] = view }, null, say);
        }

        public static void Run(Gpu gpu, Dictionary<string, string> opt, string outDir, Action<string, double, double, string> say = null)
        {
            float steps = Program.F(opt, "steps", 6), reach = Program.F(opt, "reach", 250);
            int only = (int)Program.F(opt, "view", -1);
            var copyScene = gpu.Compile("SeaPictureCS.hlsl", "SEA_COPY");
            var picture = gpu.Compile("SeaPictureCS.hlsl", "SEA_BOAT");
            var constants = gpu.ConstantsBytes(16 * 17);
            var boat = gpu.ConstantsBytes(16 * (2 + 3 * Boxes));
            var copy = gpu.StructuredStride(16, W * H, null);
            var pixels = gpu.StructuredStride(4, W * H, null);
            var list = new List<Image>();
            using (var sea = new SeaOnGpu(gpu))
            using (var timer = new StageTimer(gpu))
            using (var repeat = new SamplerState(gpu.Device, new SamplerStateDescription
                   { Filter = Filter.Anisotropic, MaximumAnisotropy = 8, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Wrap, ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue }))
            {
                sea.Update(100);
                for (int n = 0; n < Views.Length; n++)
                {
                    if (only >= 0 && n != only) continue;
                    var v = Views[n];
                    var k = SeaScene.Constants(W, H, v.height, v.pitch, 20, 50, v.swell, 0.6f, 0.16f);
                    var b = new Vector4[2 + 3 * Boxes];
                    var ahead = Vector3.Normalize(new Vector3(k[2].X, 0, k[2].Z));
                    b[0] = new Vector4(ahead.X * v.away, -v.height, ahead.Z * v.away, (float)((20 + v.heading) * Math.PI / 180));
                    for (int i = 0; i < Boat.Length; i++)
                    {
                        b[2 + i] = new Vector4((Boat[i].lo + Boat[i].hi) / 2, 0);
                        b[2 + Boxes + i] = new Vector4((Boat[i].hi - Boat[i].lo) / 2, 0);
                        b[2 + 2 * Boxes + i] = new Vector4(Boat[i].paint, 0);
                    }
                    if (n == Views.Length - 1)
                    {
                        // A post 2.5 m ahead of the eye, in the boat's own axes
                        double c = Math.Cos(b[0].W), s = Math.Sin(b[0].W), x = ahead.X * (2.5 - v.away), z = ahead.Z * (2.5 - v.away);
                        b[2 + Boat.Length] = new Vector4((float)(c * x + s * z), v.height - 1, (float)(-s * x + c * z), 0);
                        b[2 + Boxes + Boat.Length] = new Vector4(0.06f, 1.2f, 0.06f, 0);
                        b[2 + 2 * Boxes + Boat.Length] = new Vector4(0.7f, 0.1f, 0.05f, 0);
                    }
                    uint[] Draw(int way, int samples, float reachNow)
                    {
                        b[1] = new Vector4(way, steps, reachNow, samples);
                        gpu.Ctx.UpdateSubresource(k, constants);
                        gpu.Ctx.UpdateSubresource(b, boat);
                        var cs = gpu.Ctx.ComputeShader;
                        cs.SetConstantBuffer(0, constants); cs.SetConstantBuffer(1, boat); cs.SetSampler(0, repeat);
                        cs.Set(copyScene); cs.SetUnorderedAccessView(0, copy.Uav);
                        gpu.Ctx.Dispatch((W + 7) / 8, (H + 7) / 8, 1);
                        cs.SetUnorderedAccessView(0, null);
                        if (samples == 0) timer.Begin();
                        cs.Set(picture); cs.SetShaderResource(0, sea.Srv); cs.SetShaderResource(1, copy.Srv); cs.SetUnorderedAccessView(0, pixels.Uav);
                        gpu.Ctx.Dispatch((W + 7) / 8, (H + 7) / 8, 1);
                        if (samples == 0) { timer.Mark(steps > 0 ? "sea with the mirror" : "sea without"); timer.End(); }
                        cs.SetUnorderedAccessView(0, null); cs.SetShaderResource(0, null); cs.SetShaderResource(1, null);
                        return pixels.Read<uint>();
                    }
                    uint[] mine = Draw(0, 1, reach);
                    var hull = copy.Read<Vector4>();     // before the boat is taken away
                    uint[] one = Draw(1, 1, reach), want = Draw(1, 16, reach);
                    b[0].Y = -1e5f;                      // the same sea with no boat
                    uint[] none = Draw(1, 8, reach), bare = Draw(0, 1, reach);
                    b[0].Y = -v.height;
                    float ask = steps;
                    for (int i = 0; i < 20 && say == null; i++) { steps = ask; Draw(0, 0, reach); steps = 0; Draw(0, 0, reach); }
                    steps = ask;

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
                        say($"mirror, {v.name}: how much of the boat's image is missing or too much", Math.Abs(1 - strength / against), 0.25, "");
                        say($"mirror, {v.name}: its grain, times that of the exact image", grain / grainWant, 2, "");
                        say($"mirror, {v.name}: water that mirrors a boat and should not", wrong, 20, "px");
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
                foreach (var name in timer.Order) Console.WriteLine($"  {name,-24} {timer.TotalMs[name] * 2 / timer.Frames:0.000} ms");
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
