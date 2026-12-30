using System;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace FluidBox
{
    /// <summary>follow --light 1: a ship's waves and foam without the simulation (HullLightCS.hlsl). It writes the drops into the simulation's own pool
    /// and the raw heights where the look takes them from, so everything after that is the same.</summary>
    public sealed class LightWater : IDisposable
    {
        const int N = 256;
        const double SurgeTime = 2.7;

        [StructLayout(LayoutKind.Sequential)]
        struct Constants
        {
            public float AtX, AtZ, Cos, Sin;
            public float MoveX, MoveZ, WayX, WayZ;
            public float Speed, Draft, Strength, Cell;
            public float GroundX, GroundZ, HalfBeam, Time;
            public float ShipX, ShipZ, White, Foam;
            public float Surge, Bow, Unused2, Unused3;
        }

        readonly Gpu gpu;
        readonly Fluid fluid;
        readonly Buffer cb;
        readonly GpuBuffer draft, push, lines, heights, waves;
        readonly GpuBuffer bow;
        GpuBuffer churn, churnBefore;
        readonly ComputeShader csDraft, csPush, csSource, csRows, csColumns, csBack, csPatch, csThrow, csDrops;
        readonly float white;
        Constants k;
        double originX, originZ, time, surge;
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
            churn = gpu.Structured<int>(N * N); churnBefore = gpu.Structured<int>(N * N); bow = gpu.Structured<int>(2);
            foreach (var b in new[] { heights, waves, churn, churnBefore, fluid.Diffuse, fluid.WCounter }) b.Clear();
            cb = gpu.Constants<Constants>();
        }

        void Run(ComputeShader cs, int x, int y, ShaderResourceView[] t, params UnorderedAccessView[] u)
        {
            var c = gpu.Ctx.ComputeShader;
            c.Set(cs); c.SetConstantBuffer(0, fluid.SimCb); c.SetConstantBuffer(1, fluid.HullCb); c.SetConstantBuffer(2, cb);
            for (int i = 0; i < t.Length; i++) c.SetShaderResource(i, t[i]);
            for (int i = 0; i < u.Length; i++) c.SetUnorderedAccessView(i, u[i]);
            gpu.Ctx.Dispatch(x, y, 1);
            for (int i = 0; i < t.Length; i++) c.SetShaderResource(i, null);
            for (int i = 0; i < u.Length; i++) c.SetUnorderedAccessView(i, null);
        }

        static float Smooth(float x, float a, float b) { x = Math.Min(Math.Max((x - a) / (b - a), 0), 1); return x * x * (3 - 2 * x); }

        /// <summary>One step: the hull's constants are set, the box has moved to where it is given.</summary>
        public void Step(double shipX, double shipZ, double yaw, double cornerX, double cornerZ, StageTimer timer)
        {
            var s = fluid.S; var hull = fluid.Hull;
            double cos = Math.Cos(yaw), sin = Math.Sin(yaw);
            float speed = (float)Math.Sqrt(hull.Vx * hull.Vx + hull.Vz * hull.Vz);
            double wayX = speed > 0.05f ? (cos * hull.Vx - sin * hull.Vz) / speed : cos, wayZ = speed > 0.05f ? (sin * hull.Vx + cos * hull.Vz) / speed : sin;
            k.Cell = s.Dx; k.Cos = (float)cos; k.Sin = (float)sin; k.WayX = (float)wayX; k.WayZ = (float)wayZ;
            // Most of the grid lies behind her
            double x = shipX - wayX * 40 * s.Dx - N / 2 * s.Dx, z = shipZ - wayZ * 40 * s.Dx - N / 2 * s.Dx;
            k.MoveX = started ? (float)(x - originX) : 0; k.MoveZ = started ? (float)(z - originZ) : 0;
            originX = x; originZ = z; started = true; time += s.Dt;
            k.AtX = (float)((cornerX - x) / s.Dx); k.AtZ = (float)((cornerZ - z) / s.Dx);
            k.ShipX = (float)((shipX - x) / s.Dx); k.ShipZ = (float)((shipZ - z) / s.Dx);
            k.Speed = speed; k.Draft = hull.Draft; k.HalfBeam = hull.Beam / 2; k.Bow = hull.Length / 2; k.White = white;
            // By how high the water could run up at this speed, against her draft
            k.Strength = Smooth(speed * speed / (2 * 9.81f * hull.Draft), 0.23f, 2.7f);
            k.Foam = Smooth(speed * speed / (2 * 9.81f * hull.Draft), 0, 1.7f);
            k.GroundX = (float)(cornerX - 256 * Math.Floor(cornerX / 256)); k.GroundZ = (float)(cornerZ - 256 * Math.Floor(cornerZ / 256)); k.Time = (float)time;
            // How long the water a wall throws up takes to come down again, and the next to gather; no two alike
            surge += s.Dt / Math.Max(SurgeTime * speed / 9.81, 0.7) * (1 + 0.2 * Math.Sin(0.7 * time) + 0.15 * Math.Sin(1.9 * time)); k.Surge = (float)(surge % 1024);
            timer?.Begin();
            fluid.CountStep();
            gpu.SetConstants(cb, ref k);
            int g = N / 8;
            Run(csDraft, g, g, new ShaderResourceView[0], draft.Uav);
            bow.Clear();
            Run(csPush, g, g, new[] { draft.Srv }, push.Uav, bow.Uav);
            Run(csSource, g, g, new[] { push.Srv, heights.Srv, churn.Srv, bow.Srv }, lines.Uav);
            timer?.Mark("hull");
            Run(csRows, N, 1, new ShaderResourceView[0], lines.Uav);
            Run(csColumns, N, 1, new ShaderResourceView[0], lines.Uav, waves.Uav);
            Run(csBack, N, 1, new[] { lines.Srv }, heights.Uav);
            timer?.Mark("waves");
            (churn, churnBefore) = (churnBefore, churn); churn.Clear();
            Run(csDrops, s.WhitePool / 256, 1, new[] { heights.Srv, churnBefore.Srv, bow.Srv }, fluid.Diffuse.Uav, churn.Uav);
            Run(csThrow, g, g, new[] { heights.Srv, push.Srv }, fluid.Diffuse.Uav, fluid.WCounter.Uav);
            timer?.Mark("drops");
            timer?.End();
        }

        /// <summary>The raw heights in the ship's box, in place of those of the water's particles.</summary>
        public void Patch(UnorderedAccessView into) => Run(csPatch, (2 * fluid.S.Nx + 7) / 8, (2 * fluid.S.Nz + 7) / 8, new[] { heights.Srv }, into);

        public void Dispose() { }
    }
}
