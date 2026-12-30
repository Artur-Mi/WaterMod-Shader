using System;
using System.Linq;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace FluidBox
{
    /// <summary>
    /// M8 step 7: known drops go through the game's two list kernels and its quad shaders into a picture. The right ones are
    /// listed, each is drawn where it is in the world this frame, with its distance, and hidden behind what is nearer.
    /// </summary>
    static class SprayCheck
    {
        /// <param name="solid">the ship in boxes, grid frame (m)</param>
        /// <param name="surface">the sea's real distance from the planet's centre, in a direction</param>
        public static void Run(Gpu gpu, HullBox box, FieldOnGpu field, Vector3D centre, Func<Vector3D, double> surface, int seed, BoundingBox[] solid, Action<string, double, double, string> say)
        {
            const int pool = 1024, width = 1280, height = 720, sum = 8;
            const float near = 0.05f, blend = 0.25f;
            var c = gpu.Ctx;
            var cs = c.ComputeShader;
            gpu.FieldMode = true;
            ComputeShader drops = gpu.Compile("HullFluidCS.hlsl", "K_SPRAYLIST", ("SOURCE", "0")), flying = gpu.Compile("HullFluidCS.hlsl", "K_SPRAYLIST", ("SOURCE", "1"), ("PFMT", "48")), bubbles = gpu.Compile("HullFluidCS.hlsl", "K_SPRAYLIST", ("SOURCE", "2"));
            gpu.FieldMode = false;
            var vs = gpu.CompileVertex("HullSprayVS.hlsl", "SPRAY_TEST", ("NO_SHADOWS", "1"));
            var ps = gpu.CompilePixel("HullSprayPS.hlsl", "SPRAY_TEST");
            var rnd = new Random(seed);

            var sim = new int[56];
            sim[0] = box.Nx; sim[1] = box.Ny; sim[2] = box.Nz; sim[3] = pool; sim[32] = pool;
            sim[8] = BitConverter.ToInt32(BitConverter.GetBytes(box.Dx), 0);
            Buffer simCb = gpu.ConstantsBytes(224), hull = gpu.ConstantsBytes(System.Runtime.InteropServices.Marshal.SizeOf(typeof(HullConstants)));
            c.UpdateSubresource(sim, simCb);
            box.H.PatchParams = new Vector4(blend, 1, 1 / 24f, 0);

            using (var args = new Buffer(gpu.Device, new BufferDescription(16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.DrawIndirectArguments, 0)))
            using (var argsUav = new UnorderedAccessView(gpu.Device, args, new UnorderedAccessViewDescription
                   { Format = Format.R32_UInt, Dimension = UnorderedAccessViewDimension.Buffer, Buffer = new UnorderedAccessViewDescription.BufferResource { ElementCount = 4 } }))
            using (var argsRead = new Buffer(gpu.Device, new BufferDescription(16, ResourceUsage.Staging, BindFlags.None, CpuAccessFlags.Read, ResourceOptionFlags.None, 0)))
            using (var target = new Texture2D(gpu.Device, Picture(width / 2, height / 2, Format.R16G16_Float, ResourceUsage.Default, BindFlags.RenderTarget)))
            using (var rtv = new RenderTargetView(gpu.Device, target))
            using (var read = new Texture2D(gpu.Device, Picture(width / 2, height / 2, Format.R16G16_Float, ResourceUsage.Staging, BindFlags.None)))
            using (var depth = new Texture2D(gpu.Device, Picture(width, height, Format.R32_Float, ResourceUsage.Default, BindFlags.ShaderResource)))
            using (var depthSrv = new ShaderResourceView(gpu.Device, depth))
            using (var sprite = new Texture2D(gpu.Device, new Texture2DDescription
                   { Width = SpraySprite.Size, Height = SpraySprite.Size, MipLevels = SpraySprite.Levels, ArraySize = 1, Format = Format.R8G8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource }))
            using (var spriteSrv = new ShaderResourceView(gpu.Device, sprite))
            using (var linear = new SamplerState(gpu.Device, new SamplerStateDescription
                   { Filter = Filter.MinMagMipLinear, AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp, ComparisonFunction = Comparison.Never, MaximumLod = float.MaxValue }))
            using (var noCull = new RasterizerState(gpu.Device, new RasterizerStateDescription { FillMode = FillMode.Solid, CullMode = CullMode.None, IsDepthClipEnabled = true }))
            {
                // Plain white: the drops' own pictures are heavier on one side, by up to 0.15 m, which would hide a wrong place
                for (int m = 0; m < SpraySprite.Levels; m++)
                    c.UpdateSubresource(Enumerable.Repeat((byte)255, 2 * (SpraySprite.Size >> m) * (SpraySprite.Size >> m)).ToArray(), sprite, m, 2 * (SpraySprite.Size >> m));

                Vector3 AnyPlace(double side) => new Vector3((float)(side + rnd.NextDouble() * (box.Nx * box.Dx - 2 * side)) / box.Dx, (float)(box.Rest + 0.3 + 3 * rnd.NextDouble()) / box.Dx, (float)(side + rnd.NextDouble() * (box.Nz * box.Dx - 2 * side)) / box.Dx);
                Vector3 AnyWay() => new Vector3((float)rnd.NextDouble() * 12 - 6, (float)rnd.NextDouble() * 6, (float)rnd.NextDouble() * 12 - 6);

                // Beside the ship or over its deck, from the blocks themselves, not from the distances the shader uses. Not sure near
                // the edge, where drops fade
                BoundingBox Grown(BoundingBox b, Vector3 by) => new BoundingBox(b.Min - by, b.Max + by);
                bool Beside(Vector3 cells, out bool sure)
                {
                    Vector3 m = cells * box.Dx;
                    Vector3D at = box.Corner + box.X * m.X + box.Z * m.Z + box.Y * box.Rest;
                    float rise = (float)(surface(Vector3D.Normalize(at - centre)) - (at - centre).Length());
                    bool over = false, close = false;
                    for (float d = 0; d < 6.9f; d += 0.02f)
                    {
                        var p = new Vector4(m.X, m.Y + rise - d, m.Z, 1);
                        var q = field.Field.Origin + new Vector3(Vector4.Dot(box.H.FieldX, p), Vector4.Dot(box.H.FieldY, p), Vector4.Dot(box.H.FieldZ, p)) * field.Field.Cell;
                        foreach (var b in solid)
                        {
                            over |= Grown(b, new Vector3(-0.3f, 0, -0.3f)).Contains(q) != ContainmentType.Disjoint;
                            close |= Grown(b, new Vector3(0.9f * field.Field.Cell + 0.05f)).Contains(q) != ContainmentType.Disjoint;
                        }
                    }
                    sure = over || !close;
                    return !over;
                }
                Vector3 SurePlace(double side, bool beside)
                {
                    for (;;)
                    {
                        var at = AnyPlace(side);
                        if ((Beside(at, out bool sure) || !beside) && sure) return at;
                    }
                }

                int List(ComputeShader kernel, Vector4[] parts, int stride, int[] top, out GpuBuffer list)
                {
                    c.UpdateSubresource(ref box.H, hull);
                    var from = gpu.StructuredStride(stride, pool, parts);
                    list = gpu.StructuredStride(36, 16384, null);
                    c.ClearUnorderedAccessView(argsUav, default(RawInt4));
                    cs.Set(kernel);
                    cs.SetConstantBuffer(0, simCb); cs.SetConstantBuffer(1, hull);
                    cs.SetShaderResource(0, from.Srv); cs.SetShaderResource(1, top == null ? null : gpu.Structured(top.Length, top).Srv); cs.SetShaderResource(8, field.Swell.Srv); cs.SetShaderResource(9, field.Srv); cs.SetSampler(2, field.Linear);
                    cs.SetUnorderedAccessView(0, list.Uav); cs.SetUnorderedAccessView(1, argsUav);
                    c.Dispatch((pool + 255) / 256, 1, 1);
                    cs.SetUnorderedAccessView(0, null); cs.SetUnorderedAccessView(1, null);
                    cs.SetShaderResource(0, null); cs.SetShaderResource(1, null); cs.SetShaderResource(8, null); cs.SetShaderResource(9, null);
                    c.CopyResource(args, argsRead);
                    var box0 = c.MapSubresource(argsRead, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    var a = new int[4];
                    System.Runtime.InteropServices.Marshal.Copy(box0.DataPointer, a, 0, 4);
                    c.UnmapSubresource(argsRead, 0);
                    return a[0] == (kernel == bubbles ? 4 : 6) && a[2] == 0 && a[3] == 0 || a[1] == 0 ? a[1] : -1;
                }

                // What is listed: living spray only; water only where it flies over a gap; nothing over the deck
                var parts0 = new Vector4[2 * pool];
                int want0 = 0, deck = 0;
                for (int i = 0; i < pool; i++)
                {
                    int kind = rnd.Next(3);
                    bool alive = rnd.Next(4) > 0;
                    var at = SurePlace(3, false);
                    parts0[2 * i] = new Vector4(at, alive ? 1 : 0);
                    parts0[2 * i + 1] = new Vector4(AnyWay(), kind);
                    if (alive && kind == 0) { if (Beside(at, out _)) want0++; else deck++; }
                }
                double wrong = Math.Abs(List(drops, parts0, 32, null, out _) - want0);
                var top0 = new int[box.Nx * box.Nz];
                int sea = (int)(box.Rest / box.Dx);
                for (int i = 0; i < top0.Length; i++) top0[i] = rnd.Next(4) == 0 ? -1 - sea : sea + rnd.Next(3);
                var parts1 = new Vector4[3 * pool];
                int want1 = 0;
                for (int i = 0; i < pool; i++)
                {
                    var at = AnyPlace(3);
                    bool sure, beside;
                    do { at = AnyPlace(3); at.Y = sea - 2 + 8 * (float)rnd.NextDouble(); beside = Beside(at, out sure); } while (!sure);
                    bool alive = rnd.Next(4) > 0;
                    parts1[3 * i] = new Vector4(at, alive ? 1 : 0);
                    parts1[3 * i + 1] = new Vector4(AnyWay(), 0);
                    int t = top0[(int)at.X + box.Nx * (int)at.Z];
                    if (alive && beside && at.Y >= (t < 0 ? box.Rest / box.Dx + 1 : t + 0.6f)) want1++;
                }
                wrong += Math.Abs(List(flying, parts1, 48, top0, out _) - want1);
                say($"boat {seed}: {want0} drops and {want1} bits of flying water listed, {deck} drops over the deck left out, wrong", wrong, 0, "");

                // The bubbles (step 6): three in four of those that live, wherever they are, and no drop; those of a stream off the ship are thinner
                var parts2 = new Vector4[2 * pool];
                for (int i = 0; i < pool; i++)
                {
                    bool stream = i % 2 == 1;
                    parts2[2 * i] = new Vector4(AnyPlace(3), i % 8 == 0 ? 0 : (stream ? 10 : 0) + 1.5f);
                    parts2[2 * i].Y = (stream ? 1 : 2) + (float)rnd.NextDouble();
                    parts2[2 * i + 1] = new Vector4(AnyWay(), i % 8 == 2 ? 0 : 2);
                }
                int listed = List(bubbles, parts2, 32, null, out var those);
                var got = those.Read<float>().Take(9 * Math.Max(listed, 0)).ToArray();
                double strange = 0, thin = 0, wide = 0;
                for (int i = 0; i < listed; i++)
                {
                    float x = got[9 * i] / box.Dx, z = got[9 * i + 2] / box.Dx, size = got[9 * i + 7];
                    int from = Enumerable.Range(0, pool).First(k => k == pool - 1 || Math.Abs(parts2[2 * k].X - x) + Math.Abs(parts2[2 * k].Z - z) < 1e-3);
                    if (Math.Abs(parts2[2 * from].X - x) > 1e-3 || from % 8 == 0 || from % 8 == 2 || !(got[9 * i + 3] > 0)) strange++;
                    if (from % 2 == 1) thin += size; else wide += size;
                }
                say($"boat {seed}: {listed} bubbles listed of {pool * 3 / 4} that live, off three in four by", Math.Abs(listed / (pool * 9 / 16.0) - 1), 0.12, "");
                say($"boat {seed}: drops, dead ones or ones without strength among them", strange, 0, "");
                say($"boat {seed}: those of a stream are thinner", thin / 2 < wide ? 0 : 1, 0, "");

                double off = 0, far = 0, hidden = 0, none = 0;
                for (int k = 0; k < sum; k++)
                {
                    Vector3 place = SurePlace(6, true), way = AnyWay();
                    var one = new Vector4[2 * pool];
                    int slot = rnd.Next(pool);
                    one[2 * slot] = new Vector4(place, 1);
                    one[2 * slot + 1] = new Vector4(way, 0);

                    // Where it is in the world: over the swell, and earlier than the last step by what the picture lags
                    Vector3D q = box.Corner + box.X * place.X * box.Dx + box.Z * place.Z * box.Dx + box.Y * box.Rest;
                    double swell = surface(Vector3D.Normalize(q - centre)) - (q - centre).Length();
                    Vector3 b = place * box.Dx, ship = new Vector3(box.H.HullAt0.X, box.H.HullAt0.Y, box.H.HullAt0.Z) + Vector3.Cross(new Vector3(box.H.HullSpin.X, box.H.HullSpin.Y, box.H.HullSpin.Z), b);
                    Vector3 rel = way - new Vector3(ship.X, 0, ship.Z);
                    Vector3D p = q + box.Y * (b.Y - box.Rest + swell) + (box.X * rel.X + box.Y * rel.Y + box.Z * rel.Z) * ((blend - 1) / 24);

                    Vector3D eye = p + box.X * (rnd.NextDouble() * 20 - 10) + box.Z * (12 + 6 * rnd.NextDouble()) + box.Y * (2 + 4 * rnd.NextDouble());
                    box.SetView(eye);
                    if (List(drops, one, 32, null, out var list) != 1) { none++; continue; }

                    // Looks a little past it; depth: near plane / distance
                    Matrix view = Matrix.CreateLookAt(Vector3.Zero, (Vector3)(p - eye + box.X * 2 - box.Y), (Vector3)box.Y);
                    float fy = 1 / (float)Math.Tan(0.5), fx = fy * height / width;
                    var proj = new Matrix(fx, 0, 0, 0, 0, fy, 0, 0, 0, 0, 0, -1, 0, 0, near, 0);
                    Matrix vp = view * proj;
                    var globals = new float[512];
                    float[] rows = { vp.M11, vp.M21, vp.M31, vp.M41, vp.M12, vp.M22, vp.M32, vp.M42, vp.M13, vp.M23, vp.M33, vp.M43, vp.M14, vp.M24, vp.M34, vp.M44 };
                    rows.CopyTo(globals, 0);
                    Buffer globalsCb = gpu.ConstantsBytes(2048), frame = gpu.ConstantsBytes(16);
                    c.UpdateSubresource(globals, globalsCb);
                    c.UpdateSubresource(new[] { width, (float)height, near, 0 }, frame);
                    Vector4 clip = Vector4.Transform(new Vector4((Vector3)(p - eye), 1), vp);
                    double px = (clip.X / clip.W * 0.5 + 0.5) * width, py = (0.5 - clip.Y / clip.W * 0.5) * height, metre = fx * width / 2 / clip.W;

                    // amount, its middle, amount x distance
                    double[] Shoot(float wall)
                    {
                        c.UpdateSubresource(Enumerable.Repeat(wall, width * height).ToArray(), depth, 0, 4 * width);
                        c.ClearRenderTargetView(rtv, default(RawColor4));
                        c.OutputMerger.SetRenderTargets(rtv);
                        c.Rasterizer.SetViewport(0, 0, width / 2, height / 2);
                        c.Rasterizer.State = noCull;
                        c.InputAssembler.InputLayout = null;
                        c.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
                        c.VertexShader.Set(vs); c.PixelShader.Set(ps);
                        c.VertexShader.SetConstantBuffer(1, hull); c.VertexShader.SetConstantBuffer(8, globalsCb); c.VertexShader.SetShaderResource(0, list.Srv);
                        c.PixelShader.SetConstantBuffer(0, frame); c.PixelShader.SetConstantBuffer(1, hull); c.PixelShader.SetSampler(1, linear);
                        c.PixelShader.SetShaderResource(8, spriteSrv); c.PixelShader.SetShaderResource(22, depthSrv);
                        c.DrawInstancedIndirect(args, 0);
                        c.VertexShader.SetShaderResource(0, null); c.PixelShader.SetShaderResource(8, null); c.PixelShader.SetShaderResource(22, null);
                        c.OutputMerger.SetRenderTargets((RenderTargetView)null);
                        c.CopyResource(target, read);
                        var map = c.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                        var r = new double[4];
                        var row = new short[width];
                        for (int y = 0; y < height / 2; y++)
                        {
                            System.Runtime.InteropServices.Marshal.Copy(map.DataPointer + y * map.RowPitch, row, 0, width);
                            for (int x = 0; x < width / 2; x++)
                            {
                                double a = Half(row[2 * x]);
                                r[0] += a; r[1] += a * (2 * x + 1); r[2] += a * (2 * y + 1); r[3] += Half(row[2 * x + 1]);
                            }
                        }
                        c.UnmapSubresource(read, 0);
                        return r;
                    }
                    var open = Shoot(0);
                    if (open[0] <= 0) { none++; continue; }
                    off = Math.Max(off, Math.Sqrt(Math.Pow(open[1] / open[0] - px, 2) + Math.Pow(open[2] / open[0] - py, 2)) / metre);
                    far = Math.Max(far, Math.Abs(open[3] / open[0] - clip.W));
                    hidden = Math.Max(hidden, Shoot(near / (clip.W - 2))[0]);
                }
                say($"boat {seed}: drops not drawn, of {sum}", none, 0, "");
                say($"boat {seed}: a drop drawn off its place in the world", off, 0.03, "m");
                say($"boat {seed}: its distance in the picture", far, 0.1, "m");
                say($"boat {seed}: drops seen through a wall", hidden, 0, "");
            }
        }

        static double Half(short bits)
        {
            int e = bits >> 10 & 31, m = bits & 1023;
            return (bits < 0 ? -1 : 1) * (e == 0 ? m / 16777216.0 : (1024 + m) * Math.Pow(2, e - 25));
        }

        static Texture2DDescription Picture(int w, int h, Format format, ResourceUsage usage, BindFlags bind) => new Texture2DDescription
        {
            Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = format, SampleDescription = new SampleDescription(1, 0), Usage = usage, BindFlags = bind,
            CpuAccessFlags = usage == ResourceUsage.Staging ? CpuAccessFlags.Read : CpuAccessFlags.None,
        };
    }
}
