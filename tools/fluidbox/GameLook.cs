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
        const int MaxQuads = 16384;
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

        /// <summary>The plugin's own pictures of drops and mist.</summary>
        Texture2D Drops()
        {
            var mips = ClientPlugin.Render.SpraySprite.Make();
            var t = new Texture2D(gpu.Device, new Texture2DDescription
            {
                Width = ClientPlugin.Render.SpraySprite.Size, Height = ClientPlugin.Render.SpraySprite.Size, MipLevels = mips.Length, ArraySize = 1, Format = Format.R8G8_UNorm,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            });
            for (int m = 0; m < mips.Length; m++) gpu.Ctx.UpdateSubresource(mips[m], t, m, 2 * (ClientPlugin.Render.SpraySprite.Size >> m));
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
                return $"patch heights: 5 % {h[h.Count / 20]:0.000}, median {h[h.Count / 2]:0.000}, 95 % {h[h.Count * 19 / 20]:0.000}, highest {h[h.Count - 9]:0.000} m";
            }
        }

        /// <summary>All four numbers of each texel of the patch as drawn, row by row.</summary>
        public float[] ReadPatch()
        {
            var d = tex[Now].Description; d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read;
            var all = new float[4 * d.Width * d.Height];
            using (var copy = new Texture2D(gpu.Device, d))
            {
                gpu.Ctx.CopyResource(tex[Now], copy);
                var box = gpu.Ctx.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                var row = new short[4 * d.Width];
                for (int y = 0; y < d.Height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(box.DataPointer + y * box.RowPitch, row, 0, row.Length);
                    for (int i = 0; i < row.Length; i++) all[y * row.Length + i] = Half(row[i] & 0xffff);
                }
                gpu.Ctx.UnmapSubresource(copy, 0);
            }
            return all;
        }

        /// <summary>The drops drawn: nine numbers each (place, strength, way, size, mist).</summary>
        public float[] ReadDrops()
        {
            var d = args.Description; d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read; d.OptionFlags = ResourceOptionFlags.None;
            int many;
            using (var copy = new Buffer(gpu.Device, d))
            {
                gpu.Ctx.CopyResource(args, copy);
                many = System.Runtime.InteropServices.Marshal.ReadInt32(gpu.Ctx.MapSubresource(copy, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None).DataPointer + 4);
                gpu.Ctx.UnmapSubresource(copy, 0);
            }
            var all = List.Read<float>(); Array.Resize(ref all, 9 * Math.Min(many, MaxQuads));
            return all;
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
