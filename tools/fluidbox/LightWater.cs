using System;
using ClientPlugin.Render;
using SharpDX.Direct3D11;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace FluidBox
{
    /// <summary>follow --light 1: a ship's waves and foam without the simulation (HullLightCS.hlsl). It writes the drops into the simulation's own pool
    /// and the raw heights where the look takes them from, so everything after that is the same.</summary>
    public sealed class LightWater : IDisposable
    {
        const int N = LightLay.N;

        readonly Gpu gpu;
        readonly Fluid fluid;
        readonly Buffer cb;
        readonly GpuBuffer draft, push, lines, heights, waves;
        readonly GpuBuffer bow;
        GpuBuffer churn, churnBefore;
        readonly ComputeShader csDraft, csPush, csSource, csRows, csColumns, csBack, csPatch, csThrow, csDrops;
        readonly float white;
        readonly LightLay lay = new LightLay();
        bool started;

        public LightWater(Gpu gpu, Fluid fluid, float white)
        {
            this.gpu = gpu; this.fluid = fluid; this.white = white;
            const string f = "HullLightCS.hlsl";
            csDraft = gpu.Compile(f, "K_LDRAFT"); csPush = gpu.Compile(f, "K_LPUSH"); csSource = gpu.Compile(f, "K_LSOURCE"); csRows = gpu.Compile(f, "K_LROWS");
            csColumns = gpu.Compile(f, "K_LCOLUMNS"); csBack = gpu.Compile(f, "K_LROWS", ("BACK", "1")); csPatch = gpu.Compile(f, "K_LPATCH");
            csThrow = gpu.Compile(f, "K_LTHROW"); csDrops = gpu.Compile(f, "K_LDROPS");
            draft = gpu.Structured<float>(N * N); push = gpu.StructuredStride(16, N * N, null); lines = gpu.StructuredStride(8, N * N, null);
            heights = gpu.Structured<float>(N * N); waves = gpu.StructuredStride(16, N * N, null);
            churn = gpu.Structured<int>(N * N); churnBefore = gpu.Structured<int>(N * N); bow = gpu.Structured<int>(6);
            foreach (var b in new[] { heights, waves, churn, churnBefore, fluid.Diffuse, fluid.WCounter }) b.Clear();
            cb = gpu.Constants<LightConstants>();
        }

        void Run(ComputeShader cs, int x, int y, ShaderResourceView[] t, params UnorderedAccessView[] u)
        {
            var c = gpu.Ctx.ComputeShader;
            c.Set(cs); c.SetConstantBuffer(0, fluid.SimCb); c.SetConstantBuffer(1, fluid.HullCb); c.SetConstantBuffer(2, cb);
            for (int i = 0; i < t.Length; i++) c.SetShaderResource(i, t[i]);
            for (int i = 0; i < u.Length; i++) c.SetUnorderedAccessView(i, u[i]);
            if (gpu.Field != null)
            {
                c.SetShaderResource(8, gpu.Field.Swell.Srv);
                c.SetShaderResource(9, gpu.Field.Srv);
                c.SetSampler(2, gpu.Field.Linear);
            }
            gpu.Ctx.Dispatch(x, y, 1);
            for (int i = 0; i < t.Length; i++) c.SetShaderResource(i, null);
            for (int i = 0; i < u.Length; i++) c.SetUnorderedAccessView(i, null);
        }

        /// <summary>One step: the hull's constants are set, the box has moved to where it is given.</summary>
        public void Step(double yaw, double cornerX, double cornerZ, StageTimer timer)
        {
            var s = fluid.S; var hull = fluid.Hull;
            if (!started) lay.Start(cornerX, cornerZ, yaw);
            lay.Step(started ? new Vector4(hull.MoveCos, hull.MoveSin, hull.MoveTx, hull.MoveTz) : new Vector4(1, 0, 0, 0), s.Dx, new Afloat
            {
                Middle = new Vector2(hull.X, hull.Z), Velocity = new Vector2(hull.Vx, hull.Vz), Length = hull.Length, Beam = hull.Beam, Draft = hull.Draft, Shows = 1,
            }, white, s.Dt);
            started = true;
            timer?.Begin();
            fluid.CountStep();
            gpu.SetConstants(cb, ref lay.K);
            int g = N / 8;
            Run(csDraft, g, g, new ShaderResourceView[0], draft.Uav);
            timer?.Mark("hull: draft");
            bow.Clear();
            Run(csPush, g, g, new[] { draft.Srv }, push.Uav, bow.Uav);
            timer?.Mark("hull: push");
            Run(csSource, g, g, new[] { push.Srv, heights.Srv, churn.Srv, bow.Srv }, lines.Uav);
            timer?.Mark("hull: source");
            Run(csRows, N, 1, new ShaderResourceView[0], lines.Uav);
            timer?.Mark("waves: rows");
            Run(csColumns, N / 2, 1, new ShaderResourceView[0], lines.Uav, waves.Uav);
            timer?.Mark("waves: columns");
            Run(csBack, N, 1, new[] { lines.Srv }, heights.Uav);
            timer?.Mark("waves: back");
            (churn, churnBefore) = (churnBefore, churn); churn.Clear();
            Run(csDrops, s.WhitePool / 256, 1, new[] { heights.Srv, churnBefore.Srv, bow.Srv }, fluid.Diffuse.Uav, churn.Uav);
            timer?.Mark("drops: move");
            Run(csThrow, g, g, new[] { heights.Srv, push.Srv }, fluid.Diffuse.Uav, fluid.WCounter.Uav);
            timer?.Mark("drops: throw");
            timer?.End();
        }

        /// <summary>The raw heights in the ship's box, in place of those of the water's particles.</summary>
        public void Patch(UnorderedAccessView into) => Run(csPatch, (2 * fluid.S.Nx + 7) / 8, (2 * fluid.S.Nz + 7) / 8, new[] { heights.Srv }, into);

        public void Dispose() { }
    }
}
