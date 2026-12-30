using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Buffer = SharpDX.Direct3D11.Buffer;
using Device = SharpDX.Direct3D11.Device;

namespace FluidBox
{
    /// <summary>A D3D11 device with no window, compute shaders compiled as the game compiles them (cs_5_0, entry
    /// __compute_shader, kernel picked by a define), structured buffers and timestamp timers.</summary>
    public sealed class Gpu : IDisposable
    {
        public readonly Device Device;
        public readonly DeviceContext Ctx;
        public readonly string AdapterName;
        readonly string shaderDir;
        readonly List<IDisposable> owned = new List<IDisposable>();

        public Gpu(string shaderDir)
        {
            this.shaderDir = shaderDir;
            Device = new Device(DriverType.Hardware, DeviceCreationFlags.None, FeatureLevel.Level_11_0);
            Ctx = Device.ImmediateContext;
            using (var dxgi = Device.QueryInterface<SharpDX.DXGI.Device>())
            using (var adapter = dxgi.Adapter)
                AdapterName = adapter.Description.Description.Trim();
        }

        // The simulation's kernels are the plugin's (M8): one source for both. There its constants are at b11 and b12.
        /// <summary>--kernels FOLDER (as Wine sees it, Z:...): older kernels, to compare with.</summary>
        public string Kernels;

        string Find(string file)
        {
            if (Kernels != null && File.Exists(Path.Combine(Kernels, file))) return Path.Combine(Kernels, file);
            string own = Path.Combine(shaderDir, file);
            return File.Exists(own) ? own : Path.Combine(shaderDir, "..", "..", "..", "ClientPlugin", "Shaders", file);
        }

        /// <summary>Compile the kernels for a hull given as a volume (HULL_FIELD), as the game does. Else a list of boxes.</summary>
        public bool FieldMode;
        /// <summary>The hull's volume and the swell map, bound for every kernel (t8, t9, s2).</summary>
        public FieldOnGpu Field;

        List<ShaderMacro> Macros(string kernel)
        {
            var m = new List<ShaderMacro> { new ShaderMacro(kernel, "1"), new ShaderMacro("SIM_REG", "b0"), new ShaderMacro("HULL_REG", "b1") };
            if (FieldMode) m.Add(new ShaderMacro("HULL_FIELD", "1"));
            else m.Add(new ShaderMacro("FELL", "false"));       // no ship here that falls into the sea (HullField.hlsli)
            return m;
        }

        /// <summary>The source with its own includes put in, each once (the plugin does the same: ShaderSet.Flatten).</summary>
        string Source(string file, HashSet<string> seen)
        {
            var text = new System.Text.StringBuilder();
            foreach (var line in File.ReadAllLines(Find(file)))
            {
                var m = System.Text.RegularExpressions.Regex.Match(line, "^\\s*#\\s*include\\s+\"([^\"]+)\"");
                if (line.StartsWith("#include <Frame.hlsli>")) text.Append(Source("FrameStub.hlsli", seen));
                else if (line.StartsWith("#include <Shadows/Csm.hlsli>")) continue;       // compiled with NO_SHADOWS
                else if (!m.Success) text.Append(line).Append('\n');
                else if (seen.Add(m.Groups[1].Value)) text.Append(Source(m.Groups[1].Value, seen));
            }
            return text.ToString();
        }

        public ComputeShader Compile(string file, string kernel, params (string, string)[] extra)
        {
            var cs = new ComputeShader(Device, Code(file, kernel, "__compute_shader", "cs_5_0", extra));
            owned.Add(cs);
            return cs;
        }

        public VertexShader CompileVertex(string file, string define, params (string, string)[] extra)
        {
            var vs = new VertexShader(Device, Code(file, define, "__vertex_shader", "vs_5_0", extra));
            owned.Add(vs);
            return vs;
        }

        public PixelShader CompilePixel(string file, string define)
        {
            var ps = new PixelShader(Device, Code(file, define, "__pixel_shader", "ps_5_0"));
            owned.Add(ps);
            return ps;
        }

        byte[] Code(string file, string kernel, string entry, string profile, params (string, string)[] extra)
        {
            var macros = Macros(kernel);
            foreach (var (n, v) in extra) macros.Add(new ShaderMacro(n, v));
            string path = Find(file);
            string source = Source(file, new HashSet<string>());
            // Compiling all kernels takes longer than most runs: the bytecode is kept under a hash of the source and macros.
            string key = source + "|" + string.Join(";", macros.ConvertAll(m => m.Name + "=" + m.Definition)) + (profile == "cs_5_0" ? "" : "|" + profile);
            string cached;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                cached = Path.Combine(shaderDir, "..", "obj", "cso", BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key))).Replace("-", "") + ".cso");
            return Kept(cached, source, entry, profile, ShaderFlags.OptimizationLevel3, macros, path, file + " " + kernel);
        }

        /// <summary>The bytecode of a whole source text, compiled as asked.</summary>
        public byte[] Bytecode(string source, string entry, string profile, ShaderFlags flags, params (string, string)[] defines)
        {
            var macros = new List<ShaderMacro>();
            foreach (var (n, v) in defines) macros.Add(new ShaderMacro(n, v));
            string cached, key = source + "|" + string.Join(";", macros.ConvertAll(m => m.Name + "=" + m.Definition)) + "|" + profile + flags;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                cached = Path.Combine(shaderDir, "..", "obj", "cso", BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key))).Replace("-", "") + ".cso");
            return Kept(cached, source, entry, profile, flags, macros, profile, profile + " " + string.Join(" ", macros.ConvertAll(m => m.Name)));
        }

        static byte[] Kept(string cached, string source, string entry, string profile, ShaderFlags flags, List<ShaderMacro> macros, string path, string name)
        {
            byte[] code;
            if (File.Exists(cached)) code = File.ReadAllBytes(cached);
            else
            {
                using (var result = ShaderBytecode.Compile(source, entry, profile, flags, EffectFlags.None, macros.ToArray(), null, path))
                {
                    if (result.HasErrors || result.Bytecode == null)
                        throw new Exception($"{name}: {result.Message}");
                    code = result.Bytecode.Data;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(cached));
                // Written aside and moved, so that a run beside this one never reads half a file
                string part = cached + "." + System.Diagnostics.Process.GetCurrentProcess().Id;
                File.WriteAllBytes(part, code);
                try { File.Move(part, cached); } catch (IOException) { File.Delete(part); }
            }
            return code;
        }

        public string Disassemble(string file, string kernel, params (string, string)[] extra)
        {
            var macros = Macros(kernel);
            foreach (var (n, v) in extra) macros.Add(new ShaderMacro(n, v));
            string path = Find(file);
            using (var result = ShaderBytecode.Compile(File.ReadAllText(path), "__compute_shader", "cs_5_0",
                       ShaderFlags.OptimizationLevel3, EffectFlags.None, macros.ToArray(), null, path))
                return result.Bytecode.Disassemble();
        }

        public GpuBuffer Structured<T>(int count, T[] init = null) where T : struct
        {
            var b = new GpuBuffer(this, Marshal.SizeOf<T>(), count, init);
            owned.Add(b);
            return b;
        }

        /// <summary>A structured buffer of `stride`-byte elements, from any array of the same total size.</summary>
        public GpuBuffer StructuredStride(int stride, int count, Array init)
        {
            var b = new GpuBuffer(this, stride, count, init);
            owned.Add(b);
            return b;
        }

        public Buffer Constants<T>() where T : struct
        {
            int size = (Marshal.SizeOf<T>() + 15) & ~15;
            var b = new Buffer(Device, size, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None,
                ResourceOptionFlags.None, 0);
            owned.Add(b);
            return b;
        }

        public void SetConstants<T>(Buffer cb, ref T data) where T : struct => Ctx.UpdateSubresource(ref data, cb);

        public Buffer ConstantsBytes(int size)
        {
            var b = new Buffer(Device, (size + 15) & ~15, ResourceUsage.Default, BindFlags.ConstantBuffer, CpuAccessFlags.None,
                ResourceOptionFlags.None, 0);
            owned.Add(b);
            return b;
        }

        /// <summary>Binds the shader, constants, SRVs (t0..) and UAVs (u0..), dispatches, then unbinds everything.</summary>
        public void Run(ComputeShader cs, Buffer cb, int groups, GpuBuffer[] srvs, GpuBuffer[] uavs, Buffer cb1 = null)
        {
            var c = Ctx.ComputeShader;
            c.Set(cs);
            c.SetConstantBuffer(0, cb);
            c.SetConstantBuffer(1, cb1);
            for (int i = 0; i < srvs.Length; i++) c.SetShaderResource(i, srvs[i].Srv);
            for (int i = 0; i < uavs.Length; i++) c.SetUnorderedAccessView(i, uavs[i].Uav);
            if (Field != null)
            {
                c.SetShaderResource(8, Field.Swell.Srv);
                c.SetShaderResource(9, Field.Srv);
                c.SetSampler(2, Field.Linear);
            }
            Ctx.Dispatch(Math.Max(1, groups), 1, 1);
            for (int i = 0; i < srvs.Length; i++) c.SetShaderResource(i, null);
            c.SetShaderResource(8, null);
            for (int i = 0; i < uavs.Length; i++) c.SetUnorderedAccessView(i, null);
        }

        public void Dispose()
        {
            for (int i = owned.Count - 1; i >= 0; i--) owned[i].Dispose();
            Device.Dispose();
        }
    }

    public sealed class GpuBuffer : IDisposable
    {
        public readonly Buffer Buffer;
        public readonly ShaderResourceView Srv;
        public readonly UnorderedAccessView Uav;
        public readonly int Stride, Count;
        readonly Gpu gpu;
        Buffer staging;

        public GpuBuffer(Gpu gpu, int stride, int count, Array init)
        {
            this.gpu = gpu;
            Stride = stride;
            Count = count;
            var desc = new BufferDescription(stride * count, ResourceUsage.Default,
                BindFlags.ShaderResource | BindFlags.UnorderedAccess, CpuAccessFlags.None,
                ResourceOptionFlags.BufferStructured, stride);
            if (init != null)
            {
                var h = GCHandle.Alloc(init, GCHandleType.Pinned);
                try { Buffer = new Buffer(gpu.Device, h.AddrOfPinnedObject(), desc); }
                finally { h.Free(); }
            }
            else Buffer = new Buffer(gpu.Device, desc);
            Srv = new ShaderResourceView(gpu.Device, Buffer, new ShaderResourceViewDescription
            {
                Format = Format.Unknown,
                Dimension = ShaderResourceViewDimension.Buffer,
                Buffer = new ShaderResourceViewDescription.BufferResource { FirstElement = 0, ElementCount = count },
            });
            Uav = new UnorderedAccessView(gpu.Device, Buffer, new UnorderedAccessViewDescription
            {
                Format = Format.Unknown,
                Dimension = UnorderedAccessViewDimension.Buffer,
                Buffer = new UnorderedAccessViewDescription.BufferResource { FirstElement = 0, ElementCount = count },
            });
        }

        public void Clear() => gpu.Ctx.ClearUnorderedAccessView(Uav, new SharpDX.Mathematics.Interop.RawInt4(0, 0, 0, 0));

        public void Upload<T>(T[] data) where T : struct => gpu.Ctx.UpdateSubresource(data, Buffer);

        public T[] Read<T>() where T : struct
        {
            if (staging == null)
                staging = new Buffer(gpu.Device, new BufferDescription(Stride * Count, ResourceUsage.Staging, BindFlags.None,
                    CpuAccessFlags.Read, ResourceOptionFlags.BufferStructured, Stride));
            gpu.Ctx.CopyResource(Buffer, staging);
            var box = gpu.Ctx.MapSubresource(staging, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
            try
            {
                var data = new T[Stride * Count / Marshal.SizeOf<T>()];
                Utilities.Read(box.DataPointer, data, 0, data.Length);
                return data;
            }
            finally { gpu.Ctx.UnmapSubresource(staging, 0); }
        }

        public void Dispose()
        {
            staging?.Dispose();
            Uav.Dispose();
            Srv.Dispose();
            Buffer.Dispose();
        }
    }

    /// <summary>GPU time per named stage, from D3D11 timestamp queries (as the plugin's GpuTimer). Stages are marked
    /// with Mark(name) between dispatches; Collect waits for the results and adds them up.</summary>
    public sealed class StageTimer : IDisposable
    {
        readonly Gpu gpu;
        readonly Query disjoint;
        readonly List<Query> stamps = new List<Query>();
        readonly List<string> names = new List<string>();
        int used;
        public readonly Dictionary<string, double> TotalMs = new Dictionary<string, double>();
        public readonly List<string> Order = new List<string>();
        public int Frames;

        public StageTimer(Gpu gpu)
        {
            this.gpu = gpu;
            disjoint = new Query(gpu.Device, new QueryDescription { Type = QueryType.TimestampDisjoint });
        }

        public void Begin()
        {
            used = 0;
            names.Clear();
            gpu.Ctx.Begin(disjoint);
            Stamp(null);
        }

        /// <summary>Ends the stage named here (the work since the previous mark).</summary>
        public void Mark(string name) => Stamp(name);

        void Stamp(string name)
        {
            if (used == stamps.Count) stamps.Add(new Query(gpu.Device, new QueryDescription { Type = QueryType.Timestamp }));
            gpu.Ctx.End(stamps[used++]);
            names.Add(name);
        }

        public void End()
        {
            gpu.Ctx.End(disjoint);
            QueryDataTimestampDisjoint dj;
            while (!gpu.Ctx.GetData(disjoint, AsynchronousFlags.None, out dj)) { }
            var t = new long[used];
            for (int i = 0; i < used; i++)
                while (!gpu.Ctx.GetData(stamps[i], AsynchronousFlags.None, out t[i])) { }
            if (dj.Disjoint) return;
            Frames++;
            for (int i = 1; i < used; i++)
            {
                string n = names[i];
                double ms = (t[i] - t[i - 1]) * 1000.0 / dj.Frequency;
                if (!TotalMs.ContainsKey(n)) { TotalMs[n] = 0; Order.Add(n); }
                TotalMs[n] += ms;
            }
        }

        public void Reset()
        {
            TotalMs.Clear();
            Order.Clear();
            Frames = 0;
        }

        public string Report()
        {
            if (Frames == 0) return "no timings";
            var sb = new System.Text.StringBuilder();
            double sum = 0;
            foreach (var n in Order)
            {
                double ms = TotalMs[n] / Frames;
                sum += ms;
                sb.AppendFormat("  {0,-14} {1,7:F3} ms\n", n, ms);
            }
            sb.AppendFormat("  {0,-14} {1,7:F3} ms per step (average of {2})", "total", sum, Frames);
            return sb.ToString();
        }

        public void Dispose()
        {
            foreach (var q in stamps) q.Dispose();
            disjoint.Dispose();
        }
    }
}
