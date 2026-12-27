using System;
using System.Linq;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;

namespace FluidBox
{
    /// <summary>
    /// M8 step 5: a hill of water of a known shape in the patch goes through the game's last two kernels (slopes, and the
    /// blend of two steps) and is read back as the sea's shaders do, at points in the world: right height, right place,
    /// slope along the right way, nothing outside the box and nothing without a patch.
    /// </summary>
    static class PatchCheck
    {
        const float Wide = 3, High = 1.5f, Strength = 0.8f;

        public static void Run(Gpu gpu, HullBox box, int seed, Action<string, double, double, string> say)
        {
            var ctx = gpu.Ctx.ComputeShader;
            gpu.FieldMode = true;
            ComputeShader slope = gpu.Compile("HullFluidCS.hlsl", "K_PSLOPE"), blend = gpu.Compile("HullFluidCS.hlsl", "K_PBLEND");
            gpu.FieldMode = false;
            var ask = gpu.Compile("PatchTest.hlsl", "PATCH_TEST");
            int w = 2 * box.Nx, h = 2 * box.Nz;
            float cell = box.Dx / 2, hillX = box.Nx * box.Dx * 0.6f, hillZ = box.Nz * box.Dx * 0.45f;
            double Hill(double x, double z) => High * Math.Exp(-((x - hillX) * (x - hillX) + 2 * (z - hillZ) * (z - hillZ)) / (2 * Wide * Wide));

            // The heights as they come smoothed; the step before had the same hill, half as high
            Texture2D Map(float part)
            {
                var data = new float[4 * w * h];
                for (int j = 0; j < h; j++)
                    for (int i = 0; i < w; i++)
                        data[4 * (i + w * j)] = data[4 * (i + w * j) + 3] = part * (float)Hill((i + 0.5) * cell, (j + 0.5) * cell);
                using (var s = SharpDX.DataStream.Create(data, true, true))
                    return new Texture2D(gpu.Device, Description(w, h), new[] { new SharpDX.DataRectangle(s.DataPointer, 16 * w) });
            }
            Texture2D full = Map(1), half = Map(0.5f);
            var made = new[] { new Texture2D(gpu.Device, Description(w, h)), new Texture2D(gpu.Device, Description(w, h)), new Texture2D(gpu.Device, Description(w, h)) };
            var srv = made.Select(t => new ShaderResourceView(gpu.Device, t)).ToArray();
            var uav = made.Select(t => new UnorderedAccessView(gpu.Device, t)).ToArray();

            var sim = new int[56];
            sim[0] = box.Nx; sim[1] = box.Ny; sim[2] = box.Nz;
            sim[8] = BitConverter.ToInt32(BitConverter.GetBytes(box.Dx), 0); sim[9] = BitConverter.ToInt32(BitConverter.GetBytes(1f / 30), 0);
            var simCb = gpu.ConstantsBytes(224);
            gpu.Ctx.UpdateSubresource(sim, simCb);
            var eye = box.Corner + box.X * 7.3 + box.Y * 9.1 - box.Z * 3.7;
            box.SetView(eye);
            box.H.PatchParams = new Vector4(0.25f, Strength, 0, 0);
            var hull = gpu.ConstantsBytes(256);
            gpu.Ctx.UpdateSubresource(ref box.H, hull);

            void Go(ComputeShader cs, ShaderResourceView a, ShaderResourceView b, UnorderedAccessView to)
            {
                ctx.Set(cs);
                ctx.SetConstantBuffer(0, simCb); ctx.SetConstantBuffer(1, hull);
                ctx.SetShaderResource(0, a); ctx.SetShaderResource(1, b); ctx.SetUnorderedAccessView(0, to);
                gpu.Ctx.Dispatch((w + 7) / 8, (h + 7) / 8, 1);
                ctx.SetUnorderedAccessView(0, null); ctx.SetShaderResource(0, null); ctx.SetShaderResource(1, null);
            }
            using (var f = new ShaderResourceView(gpu.Device, full))
            using (var q = new ShaderResourceView(gpu.Device, half))
            {
                Go(slope, q, q, uav[0]);
                Go(slope, f, f, uav[1]);
            }
            Go(blend, srv[0], srv[1], uav[2]);
            const double share = (0.5 + 0.25 * 0.5) * Strength;     // a quarter of the way from the half hill to the full one

            const int n = 8000;
            var rnd = new Random(seed);
            var points = new Vector4[n];
            var at = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                // Over the box and 5 m around it, at any height near the sea
                at[i] = new Vector2((float)(rnd.NextDouble() * (box.Nx * box.Dx + 10) - 5), (float)(rnd.NextDouble() * (box.Nz * box.Dx + 10) - 5));
                var p = box.Corner + box.X * at[i].X + box.Z * at[i].Y + box.Y * (box.Rest + 3 * rnd.NextDouble()) - eye;
                points[i] = new Vector4((float)p.X, (float)p.Y, (float)p.Z, 0);
            }
            Vector4[] Ask(bool bound)
            {
                var from = gpu.StructuredStride(16, n, points);
                var to = gpu.StructuredStride(16, 2 * n, null);
                ctx.Set(ask);
                ctx.SetConstantBuffer(1, bound ? hull : null);
                ctx.SetShaderResource(0, from.Srv); ctx.SetShaderResource(5, bound ? srv[2] : null); ctx.SetUnorderedAccessView(0, to.Uav);
                gpu.Ctx.Dispatch((n + 63) / 64, 1, 1);
                ctx.SetUnorderedAccessView(0, null); ctx.SetShaderResource(0, null); ctx.SetShaderResource(5, null);
                return to.Read<Vector4>();
            }
            var have = Ask(true);
            double height = 0, tilt = 0, outside = 0;
            for (int i = 0; i < n; i++)
            {
                double x = at[i].X, z = at[i].Y, edge = Math.Min(Math.Min(x, box.Nx * box.Dx - x), Math.Min(z, box.Nz * box.Dx - z)), hill = Hill(x, z);
                if (edge < 0) outside = Math.Max(outside, Math.Abs(have[2 * i].X));
                if (edge < 5.5 || hill < 0.35) continue;
                height = Math.Max(height, Math.Abs(have[2 * i].X - share * hill));
                Vector3D want = (box.X * (-(x - hillX) / (Wide * Wide)) + box.Z * (-2 * (z - hillZ) / (Wide * Wide))) * (share * hill);
                var g = have[2 * i + 1];
                tilt = Math.Max(tilt, (new Vector3D(g.X, g.Y, g.Z) - want).Length());
            }
            say($"boat {seed}: a hill of water {share * High:0.00} m high, where the sea has it", height, 0.03, "m");
            say($"boat {seed}: its slope, up to {share * High * Math.Exp(-0.5) * Math.Sqrt(2) / Wide:0.00}", tilt, 0.03, "");
            say($"boat {seed}: water outside the box", outside, 0, "m");
            say($"boat {seed}: water with nothing bound", Ask(false).Max(v => Math.Abs(v.X) + Math.Abs(v.Y) + Math.Abs(v.Z)), 0, "m");
            foreach (var t in srv) t.Dispose();
            foreach (var t in uav) t.Dispose();
            foreach (var t in made) t.Dispose();
            full.Dispose(); half.Dispose();
        }

        static Texture2DDescription Description(int w, int h) => new Texture2DDescription
        {
            Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
        };
    }
}
