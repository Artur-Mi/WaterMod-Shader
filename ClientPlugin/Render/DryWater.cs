using System;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRage.Render11.Scene;
using VRage.Render.Scene;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// M8 step 4, render side: the watertight rooms near the camera (<see cref="DryRooms"/>) for the sea's shaders, as
/// DryRooms.hlsli reads them. Each grid lies where the renderer draws it in this frame. Fails alone: an error switches it
/// off for the session and the plain shaders draw the sea.
/// </summary>
public static class DryWater
{
    private const int Slot = 11, CellSlot = 7, ShadowSlot = 16, MaxGrids = 4;
    private static readonly int Size = Marshal.SizeOf(typeof(Constants));

    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Vector4I Head;
        public Vector4 X0, Y0, Z0, X1, Y1, Z1, X2, Y2, Z2, X3, Y3, Z3;
        public Vector4I Size0, Size1, Size2, Size3;
        public Vector4 Up0, Up1, Up2, Up3;
        public Vector4 Low0, High0, Low1, High1, Low2, High2, Low3, High3;
        public Vector4 LitLow, LitHigh;
    }

    private static Constants c;
    private static readonly byte[][] sent = new byte[MaxGrids][];
    private static readonly int[] starts = new int[MaxGrids];
    private static readonly DryGrid[] grids = new DryGrid[MaxGrids];
    private static readonly MatrixD[] drawn = new MatrixD[MaxGrids];
    private static int count, sentCount;
    private static ISrvBuffer cells;
    private static bool failed;

    /// <summary>The camera is in a dry room or right beside one, in this frame.</summary>
    public static bool CameraDry { get; private set; }
    /// <summary>The camera itself is in such a room, over its water if it has any: no water before the glass around it.</summary>
    public static bool EyeDry { get; private set; }

    /// <summary>Rooms with water of their own are among them (step 7b).</summary>
    public static bool Flooding { get; private set; }
    public static int Count => count;
    public static ref readonly DryGrid Grid(int i) => ref grids[i];
    /// <summary>Where the renderer draws that grid in this frame.</summary>
    public static ref readonly MatrixD Drawn(int i) => ref drawn[i];

    public static void ResetForSession() => failed = false;

    public static void Clear()
    {
        count = 0;
        CameraDry = EyeDry = Flooding = false;
    }

    /// <summary>Once per frame, before the sea is drawn. False: no dry room near the camera.</summary>
    /// <param name="shadows">whether the water is drawn with the sun's shadows: without them a room's is as bright as the sea</param>
    public static bool Prepare(Vector3D camera, bool shadows)
    {
        Clear();
        if (failed)
            return false;
        try
        {
            var list = DryRooms.Current;
            if (list.Length == 0)
                return false;
            c = default;
            float nearest = float.MaxValue;
            int n = Math.Min(list.Length, MaxGrids);
            for (int i = 0; i < n; i++)
            {
                grids[i] = list[i];
                MatrixD m = list[i].World;
                // The game thread may already be a tick further than what is on the screen
                var actor = MyIDTracker<MyActor>.FindByID(list[i].RenderId);
                if (actor != null && Vector3D.DistanceSquared(actor.LastWorldMatrix.Translation, m.Translation) < 50 * 50)
                    m = actor.LastWorldMatrix;
                drawn[i] = m;
                var volume = list[i].Volume;
                Vector3D eye = camera - m.Translation;
                var local = new Vector3((float)Vector3D.Dot(eye, m.Right), (float)Vector3D.Dot(eye, m.Up), (float)Vector3D.Dot(eye, m.Backward));
                DryLevels levels = list[i].Levels;
                // The simulation's water is not level: from over it all is air up to its surface, from in it all is water
                if (list[i].Bursting != 0 && HullFluid.RoomShown)
                    levels.Set(list[i].Bursting, Vector3.Dot(levels.Up, local) > levels.Of(list[i].Bursting) ? -DryLevels.All : DryLevels.All);
                CameraDry |= volume.IsNear(local, levels);
                EyeDry |= volume.IsDry(local, levels);
                Flooding |= volume.Flood != null;
                if (shadows && volume.Flood != null)
                    TakeLight(i, volume, local, ref nearest);
                var up = new Vector4(levels.Up * volume.Cell, Vector3.Dot(levels.Up, volume.Origin));
                Vector3 q = (local - volume.Origin) / volume.Cell;
                var x = new Vector4((Vector3)m.Right / volume.Cell, q.X);
                var y = new Vector4((Vector3)m.Up / volume.Cell, q.Y);
                var z = new Vector4((Vector3)m.Backward / volume.Cell, q.Z);
                switch (i)
                {
                    case 0: c.X0 = x; c.Y0 = y; c.Z0 = z; c.Up0 = up; c.Low0 = levels.Low; c.High0 = levels.High; break;
                    case 1: c.X1 = x; c.Y1 = y; c.Z1 = z; c.Up1 = up; c.Low1 = levels.Low; c.High1 = levels.High; break;
                    case 2: c.X2 = x; c.Y2 = y; c.Z2 = z; c.Up2 = up; c.Low2 = levels.Low; c.High2 = levels.High; break;
                    default: c.X3 = x; c.Y3 = y; c.Z3 = z; c.Up3 = up; c.Low3 = levels.Low; c.High3 = levels.High; break;
                }
            }
            Send(n);
            c.Size0 = SizeOf(0, n);
            c.Size1 = SizeOf(1, n);
            c.Size2 = SizeOf(2, n);
            c.Size3 = SizeOf(3, n);
            c.Head = new Vector4I(n, CameraDry ? 1 : 0, Flooding ? 1 : 0, EyeDry ? 1 : 0);
            count = n;
            return true;
        }
        catch (Exception e)
        {
            failed = true;
            Clear();
            Log.Error(e, "Dry rooms failed; the sea shows inside them for this session");
            return false;
        }
    }

    /// <summary>
    /// Where on the screen (pixels) the rooms are that reach under the sea, after <see cref="Prepare"/>: an eye over the sea may look out of their windows into it.
    /// </summary>
    /// <param name="up">of the sea, at the camera</param>
    /// <param name="height">the camera's over the highest wave (m)</param>
    public static Vector4 OnScreen(Vector3D camera, Vector3 up, float height, ref Matrix viewProj, Vector2 screen)
    {
        Vector4 rect = SeaParts.None;
        for (int i = 0; i < count; i++)
        {
            var volume = grids[i].Volume;
            Vector3 half = (Vector3)volume.Size * (0.5f * volume.Cell);
            Vector3 middle = (Vector3)(Vector3D.Transform((Vector3D)(volume.Origin + half), drawn[i]) - camera);
            Vector3 x = (Vector3)drawn[i].Right * half.X, y = (Vector3)drawn[i].Up * half.Y, z = (Vector3)drawn[i].Backward * half.Z;
            float lowest = Vector3.Dot(middle, up) - Math.Abs(Vector3.Dot(x, up)) - Math.Abs(Vector3.Dot(y, up)) - Math.Abs(Vector3.Dot(z, up));
            if (height + lowest < 0)
                SeaParts.Cover(ref rect, middle, x, y, z, ref viewProj, screen);
        }
        return rect;
    }

    /// <summary>The flooded room the eye is in, or the nearest: RoomLightVS measures the sun in it.</summary>
    private static void TakeLight(int grid, DryVolume volume, Vector3 eye, ref float nearest)
    {
        var rooms = volume.Flood.Rooms;
        for (int i = 0; i < rooms.Length; i++)
        {
            Vector3 low = rooms[i].Low, high = rooms[i].High;
            float apart = Vector3.DistanceSquared(eye, Vector3.Clamp(eye, low, high));
            // In the boxes of several: the one whose cell it is
            if (apart == 0 && volume.At(eye) >> 4 == rooms[i].Number)
                apart = -1;
            if (apart >= nearest)
                continue;
            nearest = apart;
            c.LitLow = new Vector4((low - volume.Origin) / volume.Cell, rooms[i].Number);
            c.LitHigh = new Vector4((high - volume.Origin) / volume.Cell, grid + 0.9f * rooms[i].Sky);
        }
    }

    private static Vector4I SizeOf(int i, int n) => i < n ? new Vector4I(grids[i].Volume.Size.X, grids[i].Volume.Size.Y, grids[i].Volume.Size.Z, starts[i]) : default;

    /// <summary>All rooms' cells in one buffer, made anew only when a room has changed (a door, a hole) or a grid came near.</summary>
    private static void Send(int n)
    {
        bool same = cells?.Buffer != null && !cells.Buffer.IsDisposed && n == sentCount;
        for (int i = 0; same && i < n; i++)
            same = sent[i] == grids[i].Volume.Data;
        if (same)
            return;
        foreach (int other in new[] { WaterRenderer.GlobalsSize, WaterRenderer.InstancesSize, WaterLights.CbSize, Marshal.SizeOf(typeof(HullConstants)) })
            if (other == Size)
                throw new InvalidOperationException($"a constant buffer of {Size} bytes is already in use");
        int length = 0;
        for (int i = 0; i < n; i++)
        {
            starts[i] = length;
            length += (grids[i].Volume.Data.Length + 3) / 4;
        }
        var all = new uint[length];
        for (int i = 0; i < n; i++)
            Buffer.BlockCopy(grids[i].Volume.Data, 0, all, starts[i] * 4, grids[i].Volume.Data.Length);
        var old = cells;
        var pin = GCHandle.Alloc(all, GCHandleType.Pinned);
        try
        {
            cells = MyManagers.Buffers.CreateSrv("WaterDryRooms", length, 4, pin.AddrOfPinnedObject(), SharpDX.Direct3D11.ResourceUsage.Immutable);
        }
        finally { pin.Free(); }
        if (old?.Buffer != null && !old.Buffer.IsDisposed)
            MyManagers.Buffers.Dispose(old);
        for (int i = 0; i < MaxGrids; i++)
            sent[i] = i < n ? grids[i].Volume.Data : null;
        sentCount = n;
    }

    public static void Bind(MyRenderContext rc)
    {
        IConstantBuffer cb = rc.GetObjectCB(Size);
        var m = MyMapping.MapDiscard(rc, cb);
        m.WriteAndPosition(ref c);
        m.Unmap();
        rc.DeviceContext.PixelShader.SetConstantBuffer(Slot, cb.Buffer);
        rc.PixelShader.SetSrv(CellSlot, cells);
        bound = cb;
    }

    private static IConstantBuffer bound;

    /// <summary>The full-screen triangle for the shaders with dry rooms, after <see cref="Bind"/>: with what it needs to measure the light in a flooded room.</summary>
    public static void SetTriangle(MyRenderContext rc)
    {
        rc.VertexShader.Set(ShaderSet.RoomVertexShader);
        rc.DeviceContext.VertexShader.SetConstantBuffer(Slot, bound.Buffer);
        if (c.LitLow.W <= 0)
            return;     // no flooded room, or no shadows
        rc.VertexShader.SetSrv(CellSlot, cells);
        rc.VertexShader.SetConstantBuffer(0, MyCommon.FrameConstants);
        rc.VertexShader.SetConstantBuffer(4, MyManagers.Shadows.ShadowCascades.CascadeConstantBuffer);
        rc.VertexShader.SetSampler(15, MySamplerStateManager.Shadowmap);
        rc.VertexShader.SetSrv(ShadowSlot, MyManagers.Shadows.ShadowCascades.CascadeShadowmapArray);
    }

    public static void Unbind(MyRenderContext rc)
    {
        rc.DeviceContext.PixelShader.SetConstantBuffer(Slot, null);
        rc.PixelShader.SetSrv(CellSlot, null);
        rc.DeviceContext.VertexShader.SetConstantBuffer(Slot, null);
        rc.VertexShader.SetSrv(CellSlot, null);
        rc.VertexShader.SetSrv(ShadowSlot, null);
    }

    /// <summary>Dry metres between two points in this frame (light glare). Render thread.</summary>
    public static double Between(Vector3D from, Vector3D to)
    {
        double sum = 0;
        for (int i = 0; i < count; i++)
            sum += grids[i].Between(ref drawn[i], from, to);
        return sum;
    }
}
