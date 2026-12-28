using System;
using System.Linq;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;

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
            var hull = gpu.ConstantsBytes(System.Runtime.InteropServices.Marshal.SizeOf(typeof(HullConstants)));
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
            // A quarter of the way from the half hill to the full one, each kept low (HullPatchKernels.hlsli, Low)
            double Seen(double hill) => Strength * box.Highest * (0.75 * (1 - Math.Exp(-0.5 * hill / box.Highest)) + 0.25 * (1 - Math.Exp(-hill / box.Highest)));
            double Rise(double hill) => Strength * (0.75 * 0.5 * Math.Exp(-0.5 * hill / box.Highest) + 0.25 * Math.Exp(-hill / box.Highest));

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
                height = Math.Max(height, Math.Abs(have[2 * i].X - Seen(hill)));
                Vector3D want = (box.X * (-(x - hillX) / (Wide * Wide)) + box.Z * (-2 * (z - hillZ) / (Wide * Wide))) * (Rise(hill) * hill);
                var g = have[2 * i + 1];
                tilt = Math.Max(tilt, (new Vector3D(g.X, g.Y, g.Z) - want).Length());
            }
            say($"boat {seed}: a hill of water {High:0.0} m high, kept to {Seen(High):0.00} m, where the sea has it", height, 0.03, "m");
            say($"boat {seed}: its slope", tilt, 0.03, "");
            say($"boat {seed}: water outside the box", outside, 0, "m");
            say($"boat {seed}: water with nothing bound", Ask(false).Max(v => Math.Abs(v.X) + Math.Abs(v.Y) + Math.Abs(v.Z)), 0, "m");
            foreach (var t in srv) t.Dispose();
            foreach (var t in uav) t.Dispose();
            foreach (var t in made) t.Dispose();
            full.Dispose(); half.Dispose();
        }

        /// <summary>
        /// Step 6: a patch of foam floats at one place in the world while the ship sails on in a bend. Through the game's two
        /// kernels and the sea's own lookup: it stays in that place, before and after the box has left it, fades as fast as it
        /// should, its pattern does not slide, and it is gone where the map has gone on.
        /// </summary>
        public static void Foam(Gpu gpu, HullState ship, WaterSnapshot water, MatrixD world, int seed, Action<string, double, double, string> say)
        {
            const int n = HullBox.FoamN, pool = 1024, grid = 41;
            const float dt = 0.1f, spread = 0.2f;
            var box = new HullBox();
            box.LayOut(ship, water, world, false, out _, out _, out _);
            var ctx = gpu.Ctx.ComputeShader;
            gpu.FieldMode = true;
            ComputeShader splat = gpu.Compile("HullFluidCS.hlsl", "K_FOAMSPLAT"), foam = gpu.Compile("HullFluidCS.hlsl", "K_FOAM");
            gpu.FieldMode = false;
            var ask = gpu.Compile("PatchTest.hlsl", "FOAM_TEST");
            var d = Description(n, n);
            d.Format = Format.R16G16_Float;
            var map = new[] { new Texture2D(gpu.Device, d), new Texture2D(gpu.Device, d) };
            var srv = map.Select(t => new ShaderResourceView(gpu.Device, t)).ToArray();
            var uav = map.Select(t => new UnorderedAccessView(gpu.Device, t)).ToArray();
            var sampler = new SamplerState(gpu.Device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue,
            });
            var sum = gpu.Structured<int>(2 * n * n);
            var sim = new int[56];
            sim[0] = box.Nx; sim[1] = box.Ny; sim[2] = box.Nz; sim[8] = BitConverter.ToInt32(BitConverter.GetBytes(box.Dx), 0); sim[32] = pool;
            Buffer simCb = gpu.ConstantsBytes(224), hull = gpu.ConstantsBytes(System.Runtime.InteropServices.Marshal.SizeOf(typeof(HullConstants)));
            gpu.Ctx.UpdateSubresource(sim, simCb);
            var rnd = new Random(seed);
            var flecks = Enumerable.Range(0, pool).Select(i => new Vector2((float)(rnd.NextDouble() + rnd.NextDouble() - 1), (float)(rnd.NextDouble() + rnd.NextDouble() - 1))).ToArray();

            Vector3D place = Vector3D.Zero, east = Vector3D.Zero, north = Vector3D.Zero;
            int now = 0;
            double off = 0, slid = 0, at20 = 0, at40 = 0, most = 0, last = 0;
            Vector2 pattern = Vector2.Zero;
            for (int step = 0; step <= 130; step++)
            {
                // A metre on and 0.6 degrees round
                if (step > 0)
                {
                    Vector3D from = world.Translation - water.Center, up = Vector3D.Normalize(from), ahead = Vector3D.TransformNormal(new Vector3(ship.Ahead), world);
                    var turn = MatrixD.CreateFromAxisAngle(up, 0.01) * MatrixD.CreateFromAxisAngle(Vector3D.Normalize(Vector3D.Cross(up, ahead)), 1 / from.Length());
                    world.Translation = Vector3D.Zero;
                    world *= turn;
                    world.Translation = water.Center + Vector3D.TransformNormal(from, turn);
                }
                box.Place(ship, water, world);
                box.Step(ship, water, world, water.WaveTimer);
                box.PlaceFoam(dt);
                if (step == 0)
                {
                    place = box.Corner + box.X * 9 + box.Z * (box.Nz * box.Dx * 0.4) + box.Y * box.Rest;     // near the box's end
                    east = box.X; north = box.Z;
                }
                var parts = new Vector4[2 * pool];
                for (int i = 0; i < pool; i++)
                {
                    Vector3D p = place + east * flecks[i].X + north * flecks[i].Y - box.Corner;
                    var c = new Vector3((float)Vector3D.Dot(p, box.X), box.Rest, (float)Vector3D.Dot(p, box.Z)) / box.Dx;
                    bool inside = c.X > 0 && c.Z > 0 && c.X < box.Nx && c.Z < box.Nz;
                    parts[2 * i] = new Vector4(c, inside ? 1 : 0);
                    parts[2 * i + 1] = new Vector4(0, 0, 0, 1);
                }
                var diffuse = gpu.StructuredStride(32, pool, parts);
                gpu.Ctx.UpdateSubresource(ref box.H, hull);
                sum.Clear();
                ctx.SetConstantBuffer(0, simCb); ctx.SetConstantBuffer(1, hull); ctx.SetSampler(2, sampler);
                ctx.Set(splat); ctx.SetShaderResource(0, diffuse.Srv); ctx.SetUnorderedAccessView(0, sum.Uav);
                gpu.Ctx.Dispatch((pool + 255) / 256, 1, 1);
                ctx.SetUnorderedAccessView(0, null);
                ctx.Set(foam); ctx.SetShaderResource(0, sum.Srv); ctx.SetShaderResource(1, srv[now]); ctx.SetUnorderedAccessView(0, uav[1 - now]);
                gpu.Ctx.Dispatch(n / 8, n / 8, 1);
                ctx.SetUnorderedAccessView(0, null); ctx.SetShaderResource(0, null); ctx.SetShaderResource(1, null);
                now = 1 - now;
                if (step % 5 != 0 || step == 0) continue;

                // Look at 8 x 8 m around the place, as the sea does
                Vector3D eye = place + box.Y * 5 - box.X * 12;
                box.SetView(eye);
                gpu.Ctx.UpdateSubresource(ref box.H, hull);
                var points = new Vector4[grid * grid];
                for (int i = 0; i < points.Length; i++)
                {
                    Vector3D p = place + (east * (i % grid - grid / 2) + north * (i / grid - grid / 2)) * spread - eye;
                    points[i] = new Vector4((Vector3)p, 0);
                }
                GpuBuffer at = gpu.StructuredStride(16, points.Length, points), to = gpu.StructuredStride(16, 2 * points.Length, null);
                ctx.Set(ask);
                ctx.SetShaderResource(0, at.Srv); ctx.SetShaderResource(6, srv[now]); ctx.SetUnorderedAccessView(0, to.Uav);
                gpu.Ctx.Dispatch((points.Length + 63) / 64, 1, 1);
                ctx.SetUnorderedAccessView(0, null); ctx.SetShaderResource(0, null); ctx.SetShaderResource(6, null);
                var have = to.Read<Vector4>();
                double all = 0, x = 0, z = 0;
                for (int i = 0; i < points.Length; i++)
                {
                    double a = have[2 * i].X;
                    all += a; x += a * (i % grid - grid / 2) * spread; z += a * (i / grid - grid / 2) * spread;
                }
                var here = new Vector2(have[2 * (points.Length / 2)].Z, have[2 * (points.Length / 2)].W);
                if (step == 5) pattern = here;
                if (step == 20) at20 = all;
                if (step == 40) at40 = all;
                if (step <= 40)
                {
                    most = Math.Max(most, all);
                    off = Math.Max(off, Math.Sqrt(x * x + z * z) / Math.Max(all, 1e-6));
                    slid = Math.Max(slid, (here - pattern).Length());
                }
                last = all;
            }
            say($"boat {seed}: foam left behind drifts from its place in 40 m", off, 0.1, "m");
            say($"boat {seed}: its pattern slides", slid, 0.02, "m");
            say($"boat {seed}: what is left after 2 s, against {Math.Exp(-2 / 7.0):0.00}", Math.Abs(at40 / Math.Max(at20, 1e-6) - Math.Exp(-2 / 7.0)), 0.01, "");
            say($"boat {seed}: there was foam at all (missing)", Math.Max(0, 20 - most), 0, "");
            say($"boat {seed}: foam where the map has gone on", last, 0, "");
            foreach (var t in srv) t.Dispose();
            foreach (var t in uav) t.Dispose();
            foreach (var t in map) t.Dispose();
            sampler.Dispose();
        }

        static Texture2DDescription Description(int w, int h) => new Texture2DDescription
        {
            Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = Format.R32G32B32A32_Float, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
        };
    }
}
