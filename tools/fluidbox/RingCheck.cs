using System;
using System.Linq;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;

namespace FluidBox
{
    /// <summary>
    /// M8 step 7e (D29): the wave of a ship that fell, beyond the simulation's box. A wave of a known shape stands in the patch and swells and falls; the game's
    /// kernel writes it down step by step (K_RING), and the sea's own lookup is asked at points all round: there it must be as high as it was at the nearest point of
    /// the line as long ago as it takes to run from there, lower by the way it spread, and its slope must be that of its heights.
    /// </summary>
    static class RingCheck
    {
        public static void Run(Gpu gpu, HullField field, bool large, Action<string, double, double, string> say)
        {
            string who = large ? "200 m" : "27 m";
            const float dt = 1 / 25f;
            const int steps = 200, n = 6000;
            var water = SinkScene.Calm(60000);
            var world = MatrixD.CreateRotationX(0.2) * MatrixD.CreateRotationY(0.7);
            world.Translation = new Vector3D(0, 60010, 0);
            var ship = new HullState(1, 1, field, 0, world, new Vector3(0, -14, 0), Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0), 1, 1, true);
            var box = new HullBox();
            if (!box.LayOutSinking(ship, water, world, false, null, true)) throw new Exception("no box");
            box.PlaceSinking(ship, water, world, 0);

            gpu.FieldMode = true;
            var ring = gpu.Compile("HullFluidCS.hlsl", "K_RING");
            gpu.FieldMode = false;
            var ask = gpu.Compile("PatchTest.hlsl", "PATCH_TEST");
            var ctx = gpu.Ctx.ComputeShader;
            int w = 2 * box.Nx, h = 2 * box.Nz, wide = Math.Max(w, HullBox.RingColumns);
            float cell = box.Dx / 2, sizeX = box.Nx * box.Dx, sizeZ = box.Nz * box.Dx;
            // Gently different all along the line, and in time a slow swell that begins with nothing
            double Shape(double x, double z) => 0.7 + 0.2 * Math.Sin(0.05 * x) + 0.2 * Math.Cos(0.07 * z);
            double When(double t) => t <= 0 ? 0 : Math.Sin(1.6 * t) * Math.Min(t, 1);
            var texture = Enumerable.Range(0, 3).Select(i => new Texture2D(gpu.Device, new Texture2DDescription
            {
                Width = i < 2 ? w : wide, Height = i < 2 ? h : h + HullBox.RingRows, MipLevels = 1, ArraySize = 1, Format = Format.R32G32B32A32_Float,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            })).ToArray();
            var srv = texture.Select(t => new ShaderResourceView(gpu.Device, t)).ToArray();
            var uav = new UnorderedAccessView(gpu.Device, texture[2]);
            gpu.Ctx.ClearUnorderedAccessView(uav, new SharpDX.Mathematics.Interop.RawVector4());
            var sampler = new SamplerState(gpu.Device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp,
                ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue,
            });
            var sim = new int[56];
            sim[0] = box.Nx; sim[1] = box.Ny; sim[2] = box.Nz;
            sim[8] = BitConverter.ToInt32(BitConverter.GetBytes(box.Dx), 0); sim[9] = BitConverter.ToInt32(BitConverter.GetBytes(dt), 0);
            var simCb = gpu.ConstantsBytes(224);
            gpu.Ctx.UpdateSubresource(sim, simCb);
            var hull = gpu.ConstantsBytes(System.Runtime.InteropServices.Marshal.SizeOf(typeof(HullConstants)));

            var shape = new float[w * h];
            for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) shape[i + w * j] = (float)Shape((i + 0.5) * cell, (j + 0.5) * cell);
            void Fill(int to, double t)
            {
                var data = new float[4 * w * h]; float now = (float)When(t);
                for (int i = 0; i < w * h; i++) data[4 * i] = shape[i] * now;
                gpu.Ctx.UpdateSubresource(data, texture[to], 0, 16 * w);
            }
            Fill(0, 0);
            for (int step = 1; step <= steps; step++)
            {
                Fill(step & 1, step * dt);
                box.Step(ship, water, world, 0, dt);
                gpu.Ctx.UpdateSubresource(ref box.H, hull);
                ctx.Set(ring);
                ctx.SetConstantBuffer(0, simCb); ctx.SetConstantBuffer(1, hull); ctx.SetSampler(2, sampler);
                ctx.SetShaderResource(0, srv[step & 1]); ctx.SetShaderResource(1, srv[1 - (step & 1)]); ctx.SetUnorderedAccessView(0, uav);
                gpu.Ctx.Dispatch(HullBox.RingColumns / 8, 1, 1);
                ctx.SetUnorderedAccessView(0, null); ctx.SetShaderResource(0, null); ctx.SetShaderResource(1, null);
            }

            var eye = box.Corner + box.X * 7.3 + box.Y * 9.1 - box.Z * 3.7;
            box.SetView(eye);
            box.H.PatchParams = new Vector4(1, 1, dt, 0);
            var seen = box.ForSea(false);
            float round = seen.RoomHigh.Z, low = 6 + round, speed = 20 / seen.RoomHigh.Y, sideX = sizeX - 2 * low, sideZ = sizeZ - 2 * low;
            double reach = Math.Min(70, 248 / seen.RoomHigh.Y), broad = round + 0.5 * Math.Min(sideX, sideZ);
            // Each point, and 0.1 m from it along the box's two axes
            var rnd = new Random(5);
            var at = new Vector2[n]; var points = new Vector4[5 * n];
            for (int i = 0; i < n; i++)
            {
                do at[i] = new Vector2((float)(rnd.NextDouble() * (sizeX + 160) - 80), (float)(rnd.NextDouble() * (sizeZ + 160) - 80));
                while (at[i].X > -0.3 && at[i].X < sizeX + 0.3 && at[i].Y > -0.3 && at[i].Y < sizeZ + 0.3);
                for (int k = 0; k < 5; k++)
                {
                    var p = box.Corner + box.X * (at[i].X + (k == 1 ? 0.1 : k == 2 ? -0.1 : 0)) + box.Z * (at[i].Y + (k == 3 ? 0.1 : k == 4 ? -0.1 : 0)) + box.Y * box.Rest - eye;
                    points[5 * i + k] = new Vector4((float)p.X, (float)p.Y, (float)p.Z, 0);
                }
            }
            Vector4[] Ask(HullConstants constants)
            {
                gpu.Ctx.UpdateSubresource(ref constants, hull);
                var from = gpu.StructuredStride(16, 5 * n, points);
                var to = gpu.StructuredStride(16, 10 * n, null);
                ctx.Set(ask);
                ctx.SetConstantBuffer(1, hull);
                ctx.SetShaderResource(0, from.Srv); ctx.SetShaderResource(5, srv[2]); ctx.SetUnorderedAccessView(0, to.Uav);
                gpu.Ctx.Dispatch((5 * n + 63) / 64, 1, 1);
                ctx.SetUnorderedAccessView(0, null); ctx.SetShaderResource(0, null); ctx.SetShaderResource(5, null);
                return to.Read<Vector4>();
            }
            var have = Ask(seen);
            double off = 0, tilt = 0, beyond = 0, early = 0, highest = 0;
            for (int i = 0; i < n; i++)
            {
                double x = at[i].X, z = at[i].Y, qx = MathHelper.Clamp(x, low, low + sideX), qz = MathHelper.Clamp(z, low, low + sideZ), d = Math.Sqrt((x - qx) * (x - qx) + (z - qz) * (z - qz)), away = d - round;
                double left = steps * dt - away / speed;
                var a = have[10 * i];
                highest = Math.Max(highest, Math.Abs(a.X));
                if (away > reach + 0.1) { beyond = Math.Max(beyond, Math.Abs(a.X)); continue; }
                if (left < -0.1) { early = Math.Max(early, Math.Abs(a.X)); continue; }
                double fade = MathHelper.Clamp((reach - away) / (0.4 * reach), 0, 1); fade *= fade * (3 - 2 * fade);
                double want = Shape(qx + (x - qx) / d * round, qz + (z - qz) / d * round) * When(left) * Math.Sqrt(broad / (broad + away)) * Math.Exp(-away / 80) * fade;
                off = Math.Max(off, Math.Abs(a.X - want));
                if (away > reach - 1 || left < 0.2) continue;
                tilt = Math.Max(tilt, Math.Max(Math.Abs(a.Y - (have[10 * i + 2].X - have[10 * i + 4].X) / 0.2), Math.Abs(a.Z - (have[10 * i + 6].X - have[10 * i + 8].X) / 0.2)));
            }
            say($"rings, a ship of {who}: her wave runs on at {speed:0.0} m/s, where and as high as it should be ({highest:0.00} m at the most)", off, 0.04, "m");
            say($"rings, a ship of {who}: its slope", tilt, 0.03, "");
            say($"rings, a ship of {who}: beyond {reach:0} m", beyond, 0, "m");
            say($"rings, a ship of {who}: before it has come there", early, 0.001, "m");
            box.Falls = false;
            say($"rings, a ship of {who}: none for one that sinks", Ask(box.ForSea(false)).Max(v => Math.Abs(v.X)), 0, "m");
            foreach (var t in srv) t.Dispose();
            uav.Dispose();
            foreach (var t in texture) t.Dispose();
        }
    }
}
