using System;
using ClientPlugin.Bridge;

static class P
{
    const int C = 32;
    static int fails = 0;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) fails++; }
    static float Tex(NascenteSurface s, int kx, int ky, int ch) => s.Texels[((ky + 1) * NascenteSurface.Side + (kx + 1)) * 4 + ch];
    static NascenteCells[] Alone(NascenteCells c) { var a = new NascenteCells[9]; a[4] = c; return a; }

    static void Main()
    {
        // 1. Flat pond: ground -1 under 10x10 cells (11..20), depth 1, surface 0; ground 0 around.
        var pond = new NascenteCells();
        for (int k = 0; k < NascenteCells.T; k++) { pond.Ground[k] = 0; pond.Flags[k] = NascenteCells.FlagRead; }
        for (int y = 11; y <= 20; y++) for (int x = 11; x <= 20; x++)
        { int k = x + y * C; pond.Ground[k] = -1; pond.Depth[k] = 1; pond.Flags[k] |= NascenteCells.FlagVisible; }
        var s = NascenteSurfaceBuilder.Build(Alone(pond), 2f);
        Check(s.DrawnCells == 144, $"pond: 100 water + 44 bank cells drawn (got {s.DrawnCells})");
        Check(Math.Abs(Tex(s, 15, 15, 0)) < 1e-6 && Math.Abs(Tex(s, 11, 11, 0)) < 1e-6 && Math.Abs(Tex(s, 10, 10, 0)) < 1e-6, "pond: corners at the surface, banks too");
        Check(Tex(s, 15, 15, 3) == 1 && Tex(s, 10, 15, 3) == 2 && Tex(s, 9, 15, 3) == 0, "pond: cell codes water / bank / none");
        Check(Math.Abs(Tex(s, 15, 15, 1)) < 1e-6 && Math.Abs(Tex(s, 15, 15, 2)) < 1e-6, "pond: no flow on still water");
        Check(Math.Abs(s.MinHeight) < 1e-6 && Math.Abs(s.MaxHeight) < 1e-6, $"pond: extent {s.MinHeight}..{s.MaxHeight}");

        // 1b. Deep lake with a few mm of level noise between cells: still, no flow (it used to hit the 6 m/s cap).
        var lake = new NascenteCells();
        for (int y = 0; y < C; y++) for (int x = 0; x < C; x++)
        {
            int k = x + y * C;
            lake.Flags[k] = NascenteCells.FlagRead | NascenteCells.FlagVisible;
            lake.Ground[k] = -8f;
            lake.Depth[k] = 8f + (((x * 7 + y * 13) % 5) - 2) * 0.004f;
        }
        var lk = NascenteSurfaceBuilder.Build(Alone(lake), 2f);
        float lakeMax = 0;
        for (int y = 0; y <= C; y++) for (int x = 0; x <= C; x++)
            lakeMax = Math.Max(lakeMax, Math.Abs(Tex(lk, x, y, 1)) + Math.Abs(Tex(lk, x, y, 2)));
        Check(lakeMax < 1e-6, $"lake: no flow from level noise (max {lakeMax:F3} m/s)");

        // 2. River down a slope along x: ground -0.1 per cell, band y 10..14 water 0.3 deep, raised banks.
        var river = new NascenteCells();
        for (int y = 0; y < C; y++) for (int x = 0; x < C; x++)
        {
            int k = x + y * C;
            river.Flags[k] = NascenteCells.FlagRead;
            bool inBand = y >= 10 && y <= 14;
            river.Ground[k] = -0.1f * x + (inBand ? 0 : 1);
            if (inBand) { river.Depth[k] = 0.3f; river.Flags[k] |= NascenteCells.FlagVisible; }
        }
        var r = NascenteSurfaceBuilder.Build(Alone(river), 2f);
        float u = Tex(r, 16, 12, 1), v = Tex(r, 16, 12, 2);
        float expected = 30f * (float)Math.Pow(0.3, 2.0 / 3.0) * (float)Math.Sqrt(0.05);
        Check(Math.Abs(u - expected) < 0.05f && Math.Abs(v) < 1e-4, $"river: flow +x {u:F2} m/s (expected {expected:F2}), across {v:F4}");
        Check(Tex(r, 16, 9, 3) == 2 && Tex(r, 16, 15, 3) == 2 && Tex(r, 16, 8, 3) == 0, "river: one bank cell on each side");
        float hBank = Tex(r, 16, 16, 0), hWater = Tex(r, 16, 15, 0);
        Check(Math.Abs(hBank - hWater) < 0.11f, $"river: outer bank corner near the water level ({hBank:F3} vs {hWater:F3})");

        // 3. Sea cells are never drawn, even next to water.
        var sea = new NascenteCells();
        sea.CopyFrom(pond);
        for (int y = 11; y <= 20; y++) { int k = 21 + y * C; sea.Flags[k] |= NascenteCells.FlagSea; sea.Ground[k] = 5; }
        var se = NascenteSurfaceBuilder.Build(Alone(sea), 2f);
        Check(Tex(se, 21, 15, 3) == 0, "sea: the Water Mod's sea cells are not drawn");

        // 4. Crater rim: a dry cell lower than the water next to it is not drawn.
        var rim = new NascenteCells();
        rim.CopyFrom(pond);
        rim.Ground[22 + 15 * C] = -3; // dry, 3 m below the pond's surface, next to bank cell 21
        rim.Ground[21 + 15 * C] = -2; // dry, below the surface, directly next to the water
        var ri = NascenteSurfaceBuilder.Build(Alone(rim), 2f);
        Check(Tex(ri, 21, 15, 3) == 0, "rim: dry cell below the water level is not a bank");

        // 5. Two chunks side by side with one pond across the border: shared corners and border texels agree.
        var a = new NascenteCells(); var b = new NascenteCells();
        for (int k = 0; k < NascenteCells.T; k++) { a.Flags[k] = b.Flags[k] = NascenteCells.FlagRead; }
        for (int y = 5; y <= 25; y++)
        {
            for (int x = 20; x < C; x++) { int k = x + y * C; a.Ground[k] = -2 + 0.01f * x; a.Depth[k] = 2 - 0.01f * x + 0.002f * y; a.Flags[k] |= NascenteCells.FlagVisible; }
            for (int x = 0; x < 12; x++) { int k = x + y * C; b.Ground[k] = -2 + 0.01f * (x + 32); b.Depth[k] = 2 - 0.01f * (x + 32) + 0.002f * y; b.Flags[k] |= NascenteCells.FlagVisible; }
        }
        var na = new NascenteCells[9]; na[4] = a; na[5] = b;   // b east of a
        var nb = new NascenteCells[9]; nb[4] = b; nb[3] = a;   // a west of b
        var sa = NascenteSurfaceBuilder.Build(na, 2f);
        var sb = NascenteSurfaceBuilder.Build(nb, 2f);
        float maxDiff = 0;
        for (int ky = -1; ky <= 33; ky++)
            for (int ch = 0; ch < 4; ch++)
            {
                maxDiff = Math.Max(maxDiff, Math.Abs(Tex(sa, 32, ky, ch) - Tex(sb, 0, ky, ch)));
                maxDiff = Math.Max(maxDiff, Math.Abs(Tex(sa, 33, ky, ch) - Tex(sb, 1, ky, ch)));
                maxDiff = Math.Max(maxDiff, Math.Abs(Tex(sa, 31, ky, ch) - Tex(sb, -1, ky, ch)));
            }
        Check(maxDiff < 1e-5f, $"border: shared corners and border texels agree (max diff {maxDiff:E1})");

        Bench.Run();
        Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
static class Bench
{
    public static void Run()
    {
        var rnd = new Random(3);
        var n = new NascenteCells[9];
        for (int q = 0; q < 9; q++)
        {
            var c = new NascenteCells();
            for (int k = 0; k < NascenteCells.T; k++)
            {
                c.Ground[k] = (float)(rnd.NextDouble() * 0.3 - 0.05 * (k % 32));
                bool wet = rnd.NextDouble() < 0.7;
                c.Depth[k] = wet ? (float)rnd.NextDouble() : 0;
                c.Flags[k] = (byte)(NascenteCells.FlagRead | (wet ? NascenteCells.FlagVisible : 0));
            }
            n[q] = c;
        }
        for (int w = 0; w < 200; w++) NascenteSurfaceBuilder.Build(n, 2f);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        const int N = 20000;
        for (int w = 0; w < N; w++) NascenteSurfaceBuilder.Build(n, 2f);
        Console.WriteLine($"builder: {sw.Elapsed.TotalMilliseconds * 1000 / N:F1} us per chunk");
        var a = n[4]; var b = new NascenteCells(); b.CopyFrom(a);
        sw.Restart();
        int m = 0;
        for (int w = 0; w < N; w++) m |= b.ChangeMask(a);
        Console.WriteLine($"change mask (no change): {sw.Elapsed.TotalMilliseconds * 1000 / N:F1} us per chunk, mask {m}");
        b.Depth[31 + 15 * 32] += 0.5f; b.Depth[0] += 0.5f;
        Console.WriteLine($"change at east edge and SW corner: mask {Convert.ToString(b.ChangeMask(a), 2).PadLeft(9, '0')}");
    }
}
