using System;

namespace ClientPlugin.Bridge;

/// <summary>
/// Raw cells of one Nascente chunk (32 x 32 cells), as copied by the render API's CopyChunk. Game thread only.
/// Heights are metres above the spring's radius R0, like Nascente's own G and W.
/// </summary>
public sealed class NascenteCells
{
    public const int C = 32;
    public const int T = C * C;

    // Flags written by CopyChunk (NascenteRenderApi.cs).
    public const byte FlagVisible = 1; // Nascente's AguaVisivel: water it would draw
    public const byte FlagSea = 2;     // inside the Water Mod's sea
    public const byte FlagBlock = 4;   // the cell's floor is a block (dam)
    public const byte FlagRead = 8;    // ground sampled

    public readonly float[] Ground = new float[T];
    public readonly float[] Depth = new float[T];
    public readonly byte[] Flags = new byte[T];

    public void CopyFrom(NascenteCells other)
    {
        Array.Copy(other.Ground, Ground, T);
        Array.Copy(other.Depth, Depth, T);
        Array.Copy(other.Flags, Flags, T);
    }

    /// <summary>
    /// Which surfaces a change from <paramref name="old"/> to this data touches: bit (dy + 1) * 3 + (dx + 1) for this chunk
    /// (bit 4) and for each neighbour whose border texels see a changed cell (cells within 3 of the shared edge, PLAN-NASCENTE.md
    /// D3). 0 = no change beyond 1 cm of water or 5 cm of ground (Nascente redraws at 1 cm, MudouAgua).
    /// </summary>
    public int ChangeMask(NascenteCells old)
    {
        int mask = 0;
        for (int k = 0; k < T; k++)
        {
            float dw = Depth[k] - old.Depth[k], dg = Ground[k] - old.Ground[k];
            if (Flags[k] == old.Flags[k] && dw <= 0.01f && dw >= -0.01f && dg <= 0.05f && dg >= -0.05f)
                continue;
            int i = k % C, j = k / C;
            int dx = i <= 2 ? -1 : i >= C - 3 ? 1 : 0;   // the builder's window reaches 3 cells into each neighbour
            int dy = j <= 2 ? -1 : j >= C - 3 ? 1 : 0;
            mask |= 1 << 4;
            if (dx != 0) mask |= 1 << (4 + dx);
            if (dy != 0) mask |= 1 << (4 + 3 * dy);
            if (dx != 0 && dy != 0) mask |= 1 << (4 + 3 * dy + dx);
        }
        return mask;
    }
}

/// <summary>
/// The GPU-ready surface of one chunk: 35 x 35 texels of float4 for the corners -1..33 (one texel of border on each side,
/// so the vertex shader's slopes are continuous across chunks). Immutable once published.
/// x = surface height (m above R0), y, z = flow along the spring's Dir and Frente (m/s), w = code of the cell whose
/// lower-left corner this texel is: 0 not drawn, 1 water, 2 bank (drawn at the water level; the terrain hides it).
/// </summary>
public sealed class NascenteSurface
{
    public const int Side = NascenteCells.C + 3;     // 35: corners -1..33
    public const int TexelFloats = Side * Side * 4;

    public readonly float[] Texels = new float[TexelFloats];

    /// <summary>Lowest and highest drawn corner of the chunk itself (corners 0..32), for culling.</summary>
    public float MinHeight, MaxHeight;

    /// <summary>Drawn cells of the chunk itself (water + bank).</summary>
    public int DrawnCells;
}

/// <summary>
/// Turns Nascente's cells into the drawn surface (PLAN-NASCENTE.md, design D3). Pure function, game thread, no allocation
/// except the returned surface.
/// <list type="bullet">
/// <item>Water cells: Nascente's own visibility rule (AguaVisivel, flag 1). A corner touching water cells takes the mean
/// of their surfaces (ground + depth), exactly like Nascente's Superficie.</item>
/// <item>Bank cells: not water, not sea, next to a water cell (8-neighbourhood), and either a block cell or ground at or
/// above that water (within 5 cm). They are drawn flat at the highest neighbouring water level, so the terrain or the
/// block cuts the shoreline per pixel instead of the 2 m cell edge (Nascente caps its margin cells the same way).</item>
/// <item>Corners touching neither get the mean of their known neighbours (two passes), so slopes stay flat at the edge.</item>
/// <item>Flow (visual only): Manning's formula from the surface slope and the depth, v = 30 d^(2/3) sqrt(S), capped at
/// 6 m/s, downhill. The same on servers and multiplayer clients (clients have no fluxes).</item>
/// </list>
/// </summary>
public static class NascenteSurfaceBuilder
{
    public const float CodeNone = 0f, CodeWater = 1f, CodeBank = 2f;

    private const int C = NascenteCells.C;
    private const float BankTolerance = 0.05f;
    private const float ManningK = 30f;
    private const float MaxSpeed = 6f;
    // Below StillSlope the surface counts as still: Nascente's lakes keep a few mm of level noise between cells, and in deep
    // water Manning's formula turns even that into the 6 m/s cap (a whole awake lake chunk turned white). The speed ramps
    // in between StillSlope and twice it.
    private const float StillSlope = 0.01f;

    // Cell window: cells -3..34 (38); corner window: corners -2..34 (37).
    private const int CellLo = -3, CellN = C + 6;
    private const int CornerLo = -2, CornerN = C + 5;

    private static readonly float[] ground = new float[CellN * CellN];
    private static readonly float[] depth = new float[CellN * CellN];
    private static readonly float[] level = new float[CellN * CellN];   // bank cells: the water level they are drawn at
    private static readonly byte[] code = new byte[CellN * CellN];      // 0 none, 1 water, 2 bank
    private static readonly byte[] flags = new byte[CellN * CellN];
    private static readonly float[] height = new float[CornerN * CornerN];
    private static readonly float[] cornerDepth = new float[CornerN * CornerN];
    private static readonly byte[] known = new byte[CornerN * CornerN];   // 0 unknown, 1 from water, 2 from bank, 3 filled
    private static readonly float[] fillTmp = new float[CornerN * CornerN];
    private static readonly byte[] filled = new byte[CornerN * CornerN];

    // depth^(2/3) for Manning's formula, per centimetre up to 20 m (Math.Pow per corner cost more than the rest together).
    private const int PowSteps = 2001;
    private static readonly float[] depthPow = MakeDepthPow();

    private static float[] MakeDepthPow()
    {
        var a = new float[PowSteps];
        for (int i = 0; i < PowSteps; i++)
            a[i] = (float)Math.Pow(i * 0.01, 2.0 / 3.0);
        return a;
    }

    private static int Ci(int cx, int cy) => (cy - CellLo) * CellN + (cx - CellLo);
    private static int Ki(int kx, int ky) => (ky - CornerLo) * CornerN + (kx - CornerLo);

    /// <summary>
    /// Builds the surface of the centre chunk. <paramref name="neighbours"/> is 3 x 3, index (dy + 1) * 3 + (dx + 1),
    /// [4] = the chunk itself (never null); a missing neighbour (null) counts as no water.
    /// </summary>
    public static NascenteSurface Build(NascenteCells[] neighbours, float cellSize)
    {
        // 1. Gather the cell window.
        for (int cy = CellLo; cy < CellLo + CellN; cy++)
        for (int cx = CellLo; cx < CellLo + CellN; cx++)
        {
            int dx = cx < 0 ? -1 : cx >= C ? 1 : 0;
            int dy = cy < 0 ? -1 : cy >= C ? 1 : 0;
            var src = neighbours[(dy + 1) * 3 + (dx + 1)];
            int i = Ci(cx, cy);
            if (src == null)
            {
                ground[i] = 0; depth[i] = 0; flags[i] = 0;
                continue;
            }
            int k = (cx - dx * C) + (cy - dy * C) * C;
            ground[i] = src.Ground[k];
            depth[i] = src.Depth[k];
            flags[i] = src.Flags[k];
        }

        // 2. Water and bank cells. Banks need their 8 neighbours, so the outermost ring of the window is never a bank.
        for (int i = 0; i < code.Length; i++)
            code[i] = (flags[i] & NascenteCells.FlagVisible) != 0 && (flags[i] & NascenteCells.FlagSea) == 0 ? (byte)1 : (byte)0;
        for (int cy = CellLo + 1; cy < CellLo + CellN - 1; cy++)
        for (int cx = CellLo + 1; cx < CellLo + CellN - 1; cx++)
        {
            int i = Ci(cx, cy);
            level[i] = float.MinValue;
            if (code[i] == 1 || (flags[i] & NascenteCells.FlagSea) != 0)
                continue;
            float top = float.MinValue;
            for (int oy = -1; oy <= 1; oy++)
            for (int ox = -1; ox <= 1; ox++)
            {
                int n = Ci(cx + ox, cy + oy);
                if (code[n] == 1)
                    top = Math.Max(top, ground[n] + depth[n]);
            }
            if (top == float.MinValue)
                continue;
            bool block = (flags[i] & NascenteCells.FlagBlock) != 0;
            if (block || ground[i] >= top - BankTolerance)
            {
                code[i] = 2;
                level[i] = top;
            }
        }

        // 3. Corner heights from the cells around each corner: cells (kx-1..kx, ky-1..ky).
        for (int ky = CornerLo; ky < CornerLo + CornerN; ky++)
        for (int kx = CornerLo; kx < CornerLo + CornerN; kx++)
        {
            float waterSum = 0, waterDepth = 0, bankSum = 0;
            int waterCount = 0, bankCount = 0;
            for (int oy = -1; oy <= 0; oy++)
            for (int ox = -1; ox <= 0; ox++)
            {
                int n = Ci(kx + ox, ky + oy);
                if (code[n] == 1) { waterSum += ground[n] + depth[n]; waterDepth += depth[n]; waterCount++; }
                else if (code[n] == 2) { bankSum += level[n]; bankCount++; }
            }
            int k = Ki(kx, ky);
            if (waterCount > 0) { height[k] = waterSum / waterCount; cornerDepth[k] = waterDepth / waterCount; known[k] = 1; }
            else if (bankCount > 0) { height[k] = bankSum / bankCount; cornerDepth[k] = 0; known[k] = 2; }
            else { height[k] = 0; cornerDepth[k] = 0; known[k] = 0; }
        }

        // 4. Unknown corners: the mean of their known 4-neighbours, twice, so the drawn edge has a flat slope.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int ky = CornerLo; ky < CornerLo + CornerN; ky++)
            for (int kx = CornerLo; kx < CornerLo + CornerN; kx++)
            {
                int k = Ki(kx, ky);
                filled[k] = 0;
                if (known[k] != 0)
                    continue;
                float sum = 0;
                int count = 0;
                if (kx > CornerLo && known[Ki(kx - 1, ky)] != 0) { sum += height[Ki(kx - 1, ky)]; count++; }
                if (kx < CornerLo + CornerN - 1 && known[Ki(kx + 1, ky)] != 0) { sum += height[Ki(kx + 1, ky)]; count++; }
                if (ky > CornerLo && known[Ki(kx, ky - 1)] != 0) { sum += height[Ki(kx, ky - 1)]; count++; }
                if (ky < CornerLo + CornerN - 1 && known[Ki(kx, ky + 1)] != 0) { sum += height[Ki(kx, ky + 1)]; count++; }
                if (count > 0)
                {
                    fillTmp[k] = sum / count;
                    filled[k] = 1;
                }
            }
            for (int k = 0; k < known.Length; k++)
            {
                if (filled[k] != 0)
                {
                    height[k] = fillTmp[k];
                    known[k] = 3;
                }
            }
        }

        // 5. Texels for corners -1..33 (slopes need -2..34), and the chunk's own extent.
        var surface = new NascenteSurface();
        var t = surface.Texels;
        float minH = float.MaxValue, maxH = float.MinValue;
        float inv2 = 1f / (2f * cellSize);
        for (int ky = -1; ky <= C + 1; ky++)
        for (int kx = -1; kx <= C + 1; kx++)
        {
            int k = Ki(kx, ky);
            float h = height[k];
            float u = 0, v = 0;
            if (known[k] == 1 && cornerDepth[k] > 0)
            {
                float sx = (height[Ki(kx + 1, ky)] - height[Ki(kx - 1, ky)]) * inv2;
                float sy = (height[Ki(kx, ky + 1)] - height[Ki(kx, ky - 1)]) * inv2;
                float s = (float)Math.Sqrt(sx * sx + sy * sy);
                if (s > StillSlope)
                {
                    float ramp = Math.Min(1f, (s - StillSlope) / StillSlope);
                    float speed = ramp * Math.Min(MaxSpeed, ManningK * depthPow[Math.Min((int)(cornerDepth[k] * 100f + 0.5f), PowSteps - 1)] * (float)Math.Sqrt(s));
                    u = -sx / s * speed;
                    v = -sy / s * speed;
                }
            }
            int o = ((ky + 1) * NascenteSurface.Side + (kx + 1)) * 4;
            t[o] = h;
            t[o + 1] = u;
            t[o + 2] = v;
            t[o + 3] = code[Ci(kx, ky)];   // the cell whose lower-left corner this is (cells -1..33 are in the window)

            if (kx >= 0 && kx <= C && ky >= 0 && ky <= C && (known[k] == 1 || known[k] == 2))
            {
                minH = Math.Min(minH, h);
                maxH = Math.Max(maxH, h);
            }
        }
        int drawn = 0;
        for (int cy = 0; cy < C; cy++)
        for (int cx = 0; cx < C; cx++)
            if (code[Ci(cx, cy)] != 0)
                drawn++;
        surface.DrawnCells = drawn;
        surface.MinHeight = drawn > 0 ? minH : 0;
        surface.MaxHeight = drawn > 0 ? maxH : 0;
        return surface;
    }
}
