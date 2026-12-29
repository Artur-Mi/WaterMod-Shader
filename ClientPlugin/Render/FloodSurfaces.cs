using System;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// M8 step 7b, render side: the level water in the rooms that fill or drain (<see cref="Flood"/>), as part of the sea's first step: into its
/// depth and its two maps, so that all of the sea's lighting is on it. Fails alone: without it such a room shows its water without a surface.
/// </summary>
public static class FloodSurfaces
{
    private const int Most = FloodLay.Most;
    private const int Slot = 11, PixelSlot = 13;        // b11 of the vertex stage, b13 of the pixel stage: FLOOD_REG in FloodVS.hlsl and FloodPS.hlsl
    private const int Rows = FloodLay.Rows, Size = Rows * 16;
    private const int PatchVertices = 20 * 12 * 6;      // PATCH_X, PATCH_Y in FloodVS.hlsl

    private static MyVertexShaders.Id vertexShader = MyVertexShaders.Id.NULL;
    private static MyPixelShaders.Id pixelShader = MyPixelShaders.Id.NULL;
    private static volatile int state;      // 0 not asked for, 1 on its way, 2 ready, 3 failed
    private static bool failed;
    private static readonly Vector4[] rows = new Vector4[Rows];

    public static void ResetForSession() => failed = false;

    /// <summary>Every frame with dry rooms: the shaders are there when the first one is holed.</summary>
    public static void Prepare()
    {
        if (state != 0)
            return;
        state = 1;
        ShaderSet.Start("flooding", Load);
    }

    private static void Load()
    {
        try
        {
            string folder = ShaderSet.SourceDirectory(), vs = ShaderSet.FlatFile("FloodVS.hlsl"), ps = ShaderSet.FlatFile("FloodPS.hlsl");
            ShippedShaders.Offer(folder, vs, MyShaderProfile.vs_5_0, null);
            vertexShader = MyVertexShaders.Create(vs);
            ShippedShaders.Offer(folder, ps, MyShaderProfile.ps_5_0, null);
            pixelShader = MyPixelShaders.Create(ps);
            foreach (int other in new[] { WaterRenderer.GlobalsSize, WaterRenderer.InstancesSize, WaterLights.CbSize, Marshal.SizeOf(typeof(HullConstants)) })
                if (other == Size)
                    throw new InvalidOperationException($"a constant buffer of {Size} bytes is already in use");
            state = 2;
        }
        catch (Exception e)
        {
            state = 3;
            Log.Error(e, "The shaders for flooding rooms did not compile: their water has no surface");
        }
    }

    /// <summary>In the sea's first step, after its mesh, with its targets and depth bound.</summary>
    public static void Draw(MyRenderContext rc, Vector3D camera)
    {
        if (failed || state != 2 || !DryWater.Flooding)
            return;
        try
        {
            int n = 0, holes = 0, most = 0;
            for (int g = 0; g < DryWater.Count; g++)
            {
                ref readonly var grid = ref DryWater.Grid(g);
                if (grid.Surfaces == null) continue;
                ref readonly var drawn = ref DryWater.Drawn(g);
                for (int i = 0; i < grid.Surfaces.Length && n < Most; i++)
                {
                    int simulated = HullFluid.RoomShown && BurstSurface.Usable ? grid.Bursting : 0;
                    if (grid.Surfaces[i].Number == simulated)
                        continue;
                    int its = FloodLay.LayMouths(grid.Surfaces, i, simulated, grid.Levels.Up, in drawn, camera, rows, 4 * Most + FloodLay.MouthRows * holes);
                    Square(n++, g, in grid.Surfaces[i], grid.Levels.Up, in drawn, camera, holes + 64 * its);
                    holes += its;
                    most = Math.Max(most, its);
                }
            }
            if (n == 0)
                return;
            IConstantBuffer cb = rc.GetObjectCB(Size);
            var m = MyMapping.MapDiscard(rc, cb);
            m.WriteAndPosition(rows, Rows);
            m.Unmap();
            rc.DeviceContext.VertexShader.SetConstantBuffer(Slot, cb.Buffer);
            rc.DeviceContext.PixelShader.SetConstantBuffer(PixelSlot, cb.Buffer);
            rc.VertexShader.Set(vertexShader);
            rc.PixelShader.Set(pixelShader);
            rc.DrawInstanced(6 + PatchVertices * most, n, 0, 0);
            rc.DeviceContext.VertexShader.SetConstantBuffer(Slot, null);
            rc.DeviceContext.PixelShader.SetConstantBuffer(PixelSlot, null);
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "The water in flooding rooms could not be drawn; it has no surface for this session");
        }
    }

    /// <param name="holes">its first one in the rows, and 64 times how many</param>
    /// <summary>A level square around the whole room, its sides along the grid's own as far as they lie level.</summary>
    private static void Square(int at, int grid, in FloodSurface s, Vector3 up, in MatrixD drawn, Vector3D camera, int holes)
    {
        FloodLay.Lay(s, up, out Vector3 u, out Vector3 v);
        Vector3 middle = (Vector3)(Vector3D.Transform((Vector3D)s.Middle, drawn) - camera), inlet = (Vector3)(Vector3D.Transform((Vector3D)s.Inlet, drawn) - camera);
        rows[4 * at] = new Vector4(middle, s.Churn);
        rows[4 * at + 1] = new Vector4(Vector3.TransformNormal(u, drawn), grid);
        rows[4 * at + 2] = new Vector4(Vector3.TransformNormal(v, drawn), s.Number);
        rows[4 * at + 3] = new Vector4(inlet, holes);
    }
}
