using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Render-thread side of Nascente's water (PLAN-NASCENTE.md N1). Inside the water pass, after the sea: picks the visible
/// chunks, keeps their surfaces in a texture array (one slice per chunk, whole-slice updates only), and draws cell chunks
/// and still lakes as two instanced draws of NascenteVS.hlsl with the sea's pixel shader.
/// Call <see cref="Select"/> first (CPU only: tells whether anything is in view), then <see cref="Draw"/> inside the pass.
/// </summary>
public static class NascenteRenderer
{
    public const int MaxSlices = 512;
    public const int Stride = 7;                 // NASCENTE_STRIDE in NascenteVS.hlsl
    public const int Cells = NascenteCells.C;    // NASCENTE_CELLS
    public const int LakeStep = 8;               // a lake is a 4 x 4 grid of 16 m groups
    public const double LakeDistance = 8000;     // like Nascente's own DistPlanos
    public const int UploadsPerFrame = 64;
    private const int SurfaceSlot = 20;          // t20 in the vertex shader
    private const int InstancesPerDraw = 512;    // MAX_INSTANCES * INSTANCE_STRIDE / Stride rounds down to 512 with Stride 7

    // RiverParams for the shaders (WaterCommon.hlsli): flow-map period (s; ShoreClockWrap 3584 s is a whole number of
    // periods), and the lift above Nascente's surface (m, and m per metre of distance).
    public const float FlowPeriod = 2f;
    public const float LiftBase = 0.04f;
    public const float LiftPerMetre = 2e-4f;

    private struct Slot
    {
        public int Index;
        public NascenteSurface Uploaded;
        public int LastUsed;
    }

    private static IRtvArrayTexture surfaceArray;
    private static SharpDX.Direct3D11.Resource surfaceResource;
    private static readonly Dictionary<(long spring, long chunk), Slot> slots = new Dictionary<(long, long), Slot>();
    private static readonly Stack<int> freeSlots = new Stack<int>();
    private static readonly List<(long spring, long chunk)> evict = new List<(long, long)>();
    private static int frame;

    private static IIndexBuffer cellIndices, lakeIndices;

    private static readonly Vector4[] cellInstances = new Vector4[MaxSlices * Stride];
    private static readonly Vector4[] lakeInstances = new Vector4[4096 * Stride];
    private static readonly NascenteSurface[] pendingSurface = new NascenteSurface[MaxSlices];
    private static readonly int[] pendingSlot = new int[MaxSlices];
    private static int cellCount, lakeCount, pendingCount;
    private static readonly Vector4D[] planes = new Vector4D[4];
    private static readonly HashSet<string> loggedOnce = new HashSet<string>();

    /// <summary>Chunks drawn last frame (cells + lakes), for the log.</summary>
    public static volatile int LastChunkCount;

    /// <summary>
    /// CPU part: frustum and distance culling, slot assignment and the per-chunk instance data (double precision, see
    /// NascenteVS.hlsl). Returns the number of chunks to draw.
    /// </summary>
    public static int Select(NascenteFrame water, Vector3D cameraPos, ref Matrix viewProjAt0, double cellDistance)
    {
        frame++;
        cellCount = lakeCount = pendingCount = 0;
        if (water.Springs.Length == 0)
            return 0;
        ExtractSidePlanes(ref viewProjAt0);
        foreach (var s in water.Springs)
        {
            foreach (var c in s.Cells)
                AddChunk(s, c, cameraPos, cellDistance, false);
            foreach (var c in s.Lakes)
                AddChunk(s, c, cameraPos, LakeDistance, true);
        }
        FreeOldSlots();
        LastChunkCount = cellCount + lakeCount;
        return cellCount + lakeCount;
    }

    private static void AddChunk(NascenteSpringView s, NascenteChunkView c, Vector3D cameraPos, double maxDistance, bool lake)
    {
        double cs = s.CellSize;
        double xc = (c.Bx * (double)Cells + Cells / 2) * cs, yc = (c.By * (double)Cells + Cells / 2) * cs;
        Vector3D vc = (s.Origin - s.Centre) + s.Dir * xc + s.Front * yc;
        double lc = vc.Length();
        Vector3D dirC = vc / lc;
        Vector3D pc = (s.Centre - cameraPos) + dirC * s.R0;

        double hMin = lake ? c.LakeLevel : c.Surface.MinHeight, hMax = lake ? c.LakeLevel : c.Surface.MaxHeight;
        Vector3D centre = pc + dirC * (0.5 * (hMin + hMax));
        double radius = Cells * cs * 0.75 + 0.5 * (hMax - hMin) + 2;
        if (centre.Length() - radius > maxDistance || !InFrustum(centre, radius))
            return;

        int slice = -1;
        if (!lake)
        {
            if (cellCount >= MaxSlices)
                return;
            slice = SliceFor(s.Id, c);
            if (slice < 0)
                return;
        }
        else if (lakeCount * Stride >= lakeInstances.Length)
        {
            LogOnce("lakes", $"More than {lakeInstances.Length / Stride} still-lake chunks in view; the farthest are not drawn");
            return;
        }

        var a = lake ? lakeInstances : cellInstances;
        int o = (lake ? lakeCount++ : cellCount++) * Stride;
        a[o + 0] = new Vector4((Vector3)pc, (float)lc);
        a[o + 1] = new Vector4((Vector3)dirC, (float)s.R0);
        a[o + 2] = new Vector4((Vector3)s.Dir, (float)cs);
        a[o + 3] = new Vector4((Vector3)s.Front, IntBits(slice));
        a[o + 4] = new Vector4(c.LakeLevel, IntBits(c.LakeMask), IntBits(lake ? LakeStep : 1), 0f);
        a[o + 5] = Vector4.Zero;
        a[o + 6] = Vector4.Zero;
    }

    /// <summary>The chunk's slice, uploading its surface when it changed (within the per-frame budget); -1 = skip it.</summary>
    private static int SliceFor(long springId, NascenteChunkView c)
    {
        var key = (springId, NascenteBridge.Key(c.Bx, c.By));
        if (!slots.TryGetValue(key, out var slot))
        {
            if (freeSlots.Count == 0 && slots.Count < MaxSlices)
                freeSlots.Push(slots.Count);
            if (freeSlots.Count == 0)
            {
                LogOnce("slices", $"More than {MaxSlices} Nascente chunks in view; the rest are not drawn");
                return -1;
            }
            slot = new Slot { Index = freeSlots.Pop() };
        }
        slot.LastUsed = frame;
        if (slot.Uploaded != c.Surface && pendingCount < UploadsPerFrame)
        {
            pendingSurface[pendingCount] = c.Surface;
            pendingSlot[pendingCount] = slot.Index;
            pendingCount++;
            slot.Uploaded = c.Surface;
        }
        slots[key] = slot;
        // Never uploaded (over this frame's budget): nothing valid in the slice yet.
        return slot.Uploaded == null ? -1 : slot.Index;
    }

    private static void FreeOldSlots()
    {
        if (frame % 60 != 0)
            return;
        evict.Clear();
        foreach (var kv in slots)
            if (frame - kv.Value.LastUsed > 300)
                evict.Add(kv.Key);
        foreach (var k in evict)
        {
            freeSlots.Push(slots[k].Index);
            slots.Remove(k);
        }
    }

    /// <summary>
    /// GPU part, inside the water pass (render targets, depth, pixel shader and lighting already bound by the caller, b8
    /// written for Nascente): uploads, then the cell and lake draws with <paramref name="vertexShader"/>. Leaves the vertex
    /// shader set; the caller sets its own back.
    /// </summary>
    public static void Draw(MyRenderContext rc, MyVertexShaders.Id vertexShader)
    {
        if (cellCount + lakeCount == 0)
            return;
        EnsureResources();
        if (surfaceArray.Resource != surfaceResource)
        {
            // New device (or first use): every slice must be uploaded again; draw them from the next frame.
            surfaceResource = surfaceArray.Resource;
            slots.Clear();
            freeSlots.Clear();
            cellCount = 0;
            pendingCount = 0;
        }
        for (int i = 0; i < pendingCount; i++)
        {
            var handle = GCHandle.Alloc(pendingSurface[i].Texels, GCHandleType.Pinned);
            try
            {
                rc.UpdateSubresource(new SharpDX.DataBox(handle.AddrOfPinnedObject(), NascenteSurface.Side * 16, 0), surfaceArray, pendingSlot[i]);
            }
            finally
            {
                handle.Free();
            }
            pendingSurface[i] = null;
        }
        pendingCount = 0;

        rc.VertexShader.Set(vertexShader);
        rc.VertexShader.SetSrv(SurfaceSlot, surfaceArray);
        DrawBatches(rc, cellIndices, Cells, cellInstances, cellCount);
        DrawBatches(rc, lakeIndices, Cells / LakeStep, lakeInstances, lakeCount);
        rc.VertexShader.SetSrv(SurfaceSlot, null);
        rc.SetIndexBuffer(null);
        rc.DeviceContext.VertexShader.SetConstantBuffer(9, null);
    }

    private static void DrawBatches(MyRenderContext rc, IIndexBuffer indices, int gridCells, Vector4[] instances, int count)
    {
        if (count == 0)
            return;
        rc.SetIndexBuffer(indices);
        IConstantBuffer cb = rc.GetObjectCB(WaterRenderer.InstancesSize);
        for (int first = 0; first < count; first += InstancesPerDraw)
        {
            int n = Math.Min(InstancesPerDraw, count - first);
            var mapping = MyMapping.MapDiscard(rc, cb);
            mapping.WriteAndPosition(instances, n * Stride, first * Stride);
            mapping.Unmap();
            rc.DeviceContext.VertexShader.SetConstantBuffer(9, cb.Buffer);
            rc.DrawIndexedInstanced(gridCells * gridCells * 6, n, 0, 0, 0);
        }
    }

    private static void EnsureResources()
    {
        surfaceArray ??= MyManagers.ArrayTextures.CreateRtvArray("NascenteSurface", NascenteSurface.Side, NascenteSurface.Side, MaxSlices,
            SharpDX.DXGI.Format.R32G32B32A32_Float);
        cellIndices ??= CreateGrid("NascenteCellGrid", Cells);
        lakeIndices ??= CreateGrid("NascenteLakeGrid", Cells / LakeStep);
    }

    /// <summary>(cells + 1)^2 shared vertices, two triangles per cell, as WaterRenderer.EnsureIndices.</summary>
    private static IIndexBuffer CreateGrid(string name, int cells)
    {
        int row = cells + 1;
        var indices = new ushort[cells * cells * 6];
        int k = 0;
        for (int y = 0; y < cells; y++)
        for (int x = 0; x < cells; x++)
        {
            ushort i00 = (ushort)(y * row + x), i10 = (ushort)(i00 + 1), i01 = (ushort)(i00 + row), i11 = (ushort)(i01 + 1);
            indices[k++] = i00; indices[k++] = i10; indices[k++] = i01;
            indices[k++] = i01; indices[k++] = i10; indices[k++] = i11;
        }
        var pin = GCHandle.Alloc(indices, GCHandleType.Pinned);
        try
        {
            return MyManagers.Buffers.CreateIndexBuffer(name, indices.Length, pin.AddrOfPinnedObject(),
                MyIndexBufferFormat.UShort, SharpDX.Direct3D11.ResourceUsage.Immutable, isGlobal: true);
        }
        finally
        {
            pin.Free();
        }
    }

    private static float IntBits(int v) => BitConverter.ToSingle(BitConverter.GetBytes(v), 0);

    private static void LogOnce(string key, string message)
    {
        if (loggedOnce.Add(key))
            Log.Warn(message);
    }

    private static bool InFrustum(Vector3D p, double r)
    {
        for (int i = 0; i < 4; i++)
        {
            var pl = planes[i];
            if (pl.X * p.X + pl.Y * p.Y + pl.Z * p.Z + pl.W < -r)
                return false;
        }
        return true;
    }

    // Left, right, bottom, top planes of a row-vector view-projection, as OceanQuadtree.ExtractSidePlanes.
    private static void ExtractSidePlanes(ref Matrix m)
    {
        planes[0] = new Vector4D(m.M14 + m.M11, m.M24 + m.M21, m.M34 + m.M31, m.M44 + m.M41);
        planes[1] = new Vector4D(m.M14 - m.M11, m.M24 - m.M21, m.M34 - m.M31, m.M44 - m.M41);
        planes[2] = new Vector4D(m.M14 + m.M12, m.M24 + m.M22, m.M34 + m.M32, m.M44 + m.M42);
        planes[3] = new Vector4D(m.M14 - m.M12, m.M24 - m.M22, m.M34 - m.M32, m.M44 - m.M42);
        for (int i = 0; i < 4; i++)
        {
            var p = planes[i];
            double len = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
            if (len > 0)
                planes[i] = p / len;
        }
    }
}
