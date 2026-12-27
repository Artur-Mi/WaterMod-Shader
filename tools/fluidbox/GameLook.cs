using System;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace FluidBox
{
    /// <summary>M8 step 2: what the plugin would draw with instead of the ray-marched field (Look.hlsl, "the game's way"):
    /// the buffers and kernels of the height patch and the spray list, and the spray's quads, drawn by the rasteriser.</summary>
    sealed class GameLook : IDisposable
    {
        const int MaxQuads = 16384, Cell = 128, Pictures = 4;
        readonly Gpu gpu;
        public readonly ComputeShader CsTop, CsSplat, CsPatch, CsSmooth, CsFill, CsSlope, CsList, CsListWater;
        public readonly GpuBuffer Top, High, List;
        public readonly ShaderResourceView[] Srvs = new ShaderResourceView[4];      // two to smooth between; height and slopes, this step's (Now) and the last
        public readonly UnorderedAccessView[] Uavs = new UnorderedAccessView[4];
        public int Now = 2;
        public readonly UnorderedAccessView ArgsUav;
        public ShaderResourceView AccumSrv;
        readonly Texture2D[] tex = new Texture2D[4];
        readonly Buffer args;
        readonly VertexShader vs;
        readonly PixelShader ps;
        readonly BlendState add;
        readonly RasterizerState both;
        readonly Texture2D sprite;
        readonly ShaderResourceView spriteSrv;
        Texture2D accum;
        RenderTargetView accumRtv;

        public GameLook(Gpu gpu, FluidSettings s)
        {
            this.gpu = gpu;
            const string f = "Look.hlsl";
            CsTop = gpu.Compile(f, "K_TOP"); CsSplat = gpu.Compile(f, "K_PSPLAT"); CsPatch = gpu.Compile(f, "K_PATCH");
            CsSmooth = gpu.Compile(f, "K_PSMOOTH"); CsFill = gpu.Compile(f, "K_PSMOOTH", ("FILL", "1")); CsSlope = gpu.Compile(f, "K_PSLOPE");
            CsList = gpu.Compile(f, "K_SPRAYLIST", ("SOURCE", "0")); CsListWater = gpu.Compile(f, "K_SPRAYLIST", ("SOURCE", "1"));
            vs = gpu.CompileVertex(f, "SPRAYQUADS"); ps = gpu.CompilePixel(f, "SPRAYQUADS");
            Top = gpu.Structured<int>(s.Nx * s.Nz);
            High = gpu.Structured<int>(8 * s.Nx * s.Nz);
            List = gpu.StructuredStride(36, MaxQuads, null);
            for (int i = 0; i < 4; i++)
            {
                tex[i] = new Texture2D(gpu.Device, new Texture2DDescription
                {
                    Width = 2 * s.Nx, Height = 2 * s.Nz, MipLevels = 1, ArraySize = 1, Format = Format.R16G16B16A16_Float,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
                });
                Srvs[i] = new ShaderResourceView(gpu.Device, tex[i]);
                Uavs[i] = new UnorderedAccessView(gpu.Device, tex[i]);
            }
            args = new Buffer(gpu.Device, new BufferDescription(16, ResourceUsage.Default, BindFlags.UnorderedAccess, CpuAccessFlags.None, ResourceOptionFlags.DrawIndirectArguments, 0));
            ArgsUav = new UnorderedAccessView(gpu.Device, args, new UnorderedAccessViewDescription
            {
                Format = Format.R32_UInt, Dimension = UnorderedAccessViewDimension.Buffer,
                Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = 4 },
            });
            var blend = new BlendStateDescription();
            blend.RenderTarget[0] = new RenderTargetBlendDescription(true, BlendOption.One, BlendOption.One, BlendOperation.Add, BlendOption.One, BlendOption.One, BlendOperation.Add, ColorWriteMaskFlags.All);
            add = new BlendState(gpu.Device, blend);
            both = new RasterizerState(gpu.Device, new RasterizerStateDescription { FillMode = FillMode.Solid, CullMode = CullMode.None, IsDepthClipEnabled = true });
            sprite = Drops();
            spriteSrv = new ShaderResourceView(gpu.Device, sprite);
        }

        /// <summary>Sixteen pictures of a handful of drops (most of them small) and of a soft patch of mist, with their mip levels.</summary>
        Texture2D Drops()
        {
            const int n = Cell * Pictures;
            var level = new float[n * n, 2];
            var rnd = new Random(7);
            for (int p = 0; p < Pictures * Pictures; p++)
            {
                int ox = p % Pictures * Cell, oy = p / Pictures * Cell;
                // Drops lie in strands, most of them along the way they fly (x)
                var strands = new double[6][];
                for (int i = 0; i < 6; i++) strands[i] = new[] { 0.2 + 0.6 * rnd.NextDouble(), 0.2 + 0.6 * rnd.NextDouble(), (rnd.NextDouble() - 0.5) * 1.6, 0.1 + 0.3 * rnd.NextDouble(), (rnd.NextDouble() - 0.5) * 0.5 };
                for (int d = 0; d < 80; d++)
                {
                    var st = strands[(int)(6 * Math.Pow(rnd.NextDouble(), 1.6))];
                    double along = 2 * rnd.NextDouble() - 1, off = 0.10 * Math.Pow(rnd.NextDouble(), 2) * (rnd.Next(2) * 2 - 1);
                    double cx = (st[0] + along * st[3] * Math.Cos(st[2])) * Cell, cy = (st[1] + along * st[3] * Math.Sin(st[2]) + along * along * st[4] * 0.3 + off) * Cell, r = 0.35 + 2.4 * Math.Pow(rnd.NextDouble(), 6);
                    for (int y = (int)(cy - r - 1); y <= cy + r + 1; y++)
                        for (int x = (int)(cx - r - 1); x <= cx + r + 1; x++)
                        {
                            if (x < 1 || y < 1 || x >= Cell - 1 || y >= Cell - 1) continue;
                            double q = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                            int i = ox + x + n * (oy + y);
                            level[i, 0] = Math.Max(level[i, 0], (float)Math.Max(0, Math.Min(1, r + 0.5 - q)));
                        }
                }
                var lattice = new double[17, 17]; for (int i = 0; i < 17 * 17; i++) lattice[i % 17, i / 17] = rnd.NextDouble();
                double Noise(double x, double y, int f)
                {
                    x = x * f; y = y * f; int i = Math.Min((int)x, 15), j = Math.Min((int)y, 15); x -= i; y -= j; x = x * x * (3 - 2 * x); y = y * y * (3 - 2 * y);
                    return (lattice[i, j] * (1 - x) + lattice[i + 1, j] * x) * (1 - y) + (lattice[i, j + 1] * (1 - x) + lattice[i + 1, j + 1] * x) * y;
                }
                for (int y = 0; y < Cell; y++)
                    for (int x = 0; x < Cell; x++)
                    {
                        double u = (x + 0.5) / Cell * 2 - 1, v = (y + 0.5) / Cell * 2 - 1, q = Math.Max(0, 1 - u * u - v * v);
                        // Torn at the edge: noise takes away more the further out
                        double a = (u + 1) / 2, b = (v + 1) / 2, torn = 0.5 * Noise(a, b, 4) + 0.3 * Noise(b, a, 8) + 0.2 * Noise(a, b, 16);
                        level[ox + x + n * (oy + y), 1] = (float)Math.Max(0, Math.Min(1, q * 1.6 * (torn * 1.9 - 0.55) * Math.Min(1, q * 3)));
                    }
            }
            int levels = 6;                       // down to 4 texels a picture: smaller ones would mix
            var t = new Texture2D(gpu.Device, new Texture2DDescription
            {
                Width = n, Height = n, MipLevels = levels, ArraySize = 1, Format = Format.R8G8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            });
            for (int m = 0, size = n; m < levels; m++, size /= 2)
            {
                var bytes = new byte[2 * size * size];
                for (int i = 0; i < size * size; i++) { bytes[2 * i] = (byte)(level[i, 0] * 255 + 0.5f); bytes[2 * i + 1] = (byte)(level[i, 1] * 255 + 0.5f); }
                gpu.Ctx.UpdateSubresource(bytes, t, m, 2 * size);
                int half = size / 2;
                var next = new float[half * half, 2];
                for (int y = 0; y < half; y++)
                    for (int x = 0; x < half; x++)
                        for (int c = 0; c < 2; c++)
                            next[x + half * y, c] = (level[2 * x + size * 2 * y, c] + level[2 * x + 1 + size * 2 * y, c] + level[2 * x + size * (2 * y + 1), c] + level[2 * x + 1 + size * (2 * y + 1), c]) / 4;
                level = next;
            }
            return t;
        }

        /// <summary>The heights before the calm sea is taken out (m): 5 %, median, 95 % of the known texels. To set --patchbias by.</summary>
        public string Levels(int from)
        {
            var d = tex[from].Description; d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read;
            using (var copy = new Texture2D(gpu.Device, d))
            {
                gpu.Ctx.CopyResource(tex[from], copy);
                var box = gpu.Ctx.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                var h = new System.Collections.Generic.List<float>();
                for (int y = 12; y < d.Height - 12; y++)
                    for (int x = 12; x < d.Width - 12; x++)
                        h.Add(Half(System.Runtime.InteropServices.Marshal.ReadInt16(box.DataPointer + y * box.RowPitch + 8 * x) & 0xffff));
                gpu.Ctx.UnmapSubresource(copy, 0);
                h.Sort();
                return $"patch heights: 5 % {h[h.Count / 20]:0.000}, median {h[h.Count / 2]:0.000}, 95 % {h[h.Count * 19 / 20]:0.000} m";
            }
        }

        static float Half(int u)
        {
            int e = u >> 10 & 31, m = u & 1023;
            double v = e == 0 ? m * Math.Pow(2, -24) : (1024 + m) * Math.Pow(2, e - 25);
            return (float)(u > 0x7fff ? -v : v);
        }

        public void ResetArgs() => gpu.Ctx.UpdateSubresource(new uint[] { 6, 0, 0, 0 }, args);

        public void Draw(Buffer cb, SamplerState linear, ShaderResourceView picture, int w, int h)
        {
            if (accum == null)
            {
                accum = new Texture2D(gpu.Device, new Texture2DDescription
                {
                    Width = w, Height = h, MipLevels = 1, ArraySize = 1, Format = Format.R16_Float,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                });
                accumRtv = new RenderTargetView(gpu.Device, accum);
                AccumSrv = new ShaderResourceView(gpu.Device, accum);
            }
            var c = gpu.Ctx;
            c.ClearRenderTargetView(accumRtv, new RawColor4(0, 0, 0, 0));
            c.OutputMerger.SetRenderTargets(accumRtv);
            c.OutputMerger.SetBlendState(add);
            c.Rasterizer.State = both;
            c.Rasterizer.SetViewport(new RawViewportF { X = 0, Y = 0, Width = w, Height = h, MinDepth = 0, MaxDepth = 1 });
            c.InputAssembler.InputLayout = null;
            c.InputAssembler.PrimitiveTopology = SharpDX.Direct3D.PrimitiveTopology.TriangleList;
            c.VertexShader.Set(vs); c.PixelShader.Set(ps);
            c.VertexShader.SetConstantBuffer(0, cb); c.PixelShader.SetConstantBuffer(0, cb);
            c.VertexShader.SetShaderResource(0, List.Srv);
            c.PixelShader.SetShaderResource(1, picture); c.PixelShader.SetShaderResource(2, spriteSrv); c.PixelShader.SetSampler(0, linear);
            c.DrawInstancedIndirect(args, 0);
            c.VertexShader.SetShaderResource(0, null); c.PixelShader.SetShaderResource(1, null); c.PixelShader.SetShaderResource(2, null);
            c.VertexShader.Set(null); c.PixelShader.Set(null);
            c.OutputMerger.SetRenderTargets((RenderTargetView)null);
        }

        public void Dispose()
        {
            for (int i = 0; i < 4; i++) { Srvs[i].Dispose(); Uavs[i].Dispose(); tex[i].Dispose(); }
            ArgsUav.Dispose(); args.Dispose(); add.Dispose(); both.Dispose(); spriteSrv.Dispose(); sprite.Dispose();
            AccumSrv?.Dispose(); accumRtv?.Dispose(); accum?.Dispose();
        }
    }
}
