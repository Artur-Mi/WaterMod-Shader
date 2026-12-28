using System;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRage.Render11.Common;
using VRage.Render11.GeometryStage2.RenderPass;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Where the game's glass is on the screen, as a depth map of its own (D23). The game draws glass after the sea and knows of no water: a room's
/// water hides the pane behind it, tint and all, and from under water a pane's tint fell on the water before it. Both need the pane's place
/// from here. Only the glass of blocks (the game's instanced models). Fails alone: then glass and water are as the game leaves them.
/// </summary>
public static class GlassMap
{
    /// <summary>
    /// What a pane covers of its own accord (the alpha its material adds) for <c>PaneLight</c> in WaterPS.hlsl to hold: windows and canopies,
    /// 0.9, seen from inside. The game's other glass adds 0.5 at most.
    /// </summary>
    private const float Dark = 0.85f;

    private static bool failed;

    public static void ResetForSession() => failed = false;

    /// <summary>Whether the game will draw any glass in this frame.</summary>
    public static bool Any => !failed && MyRender11.DebugOverrides.OIT && MyRender11.Settings.DrawTransparentModelsInstanced
        && MyManagers.GeometryRenderer.HasTransparentInstances();

    public static void Fail(Exception e)
    {
        failed = true;
        Log.Error(e, "Glass and water could not be fitted together; windows in water look wrong for this session");
    }

    /// <summary>
    /// The nearest glass at each pixel, 0: none; dark: only of panes that swallow most of the light. Whether something stands before it is for the
    /// shader to ask. null: there is none to draw. Leaves its shaders and states bound; the caller sets its own and gives the map back.
    /// </summary>
    public static IBorrowedDepthStencilTexture Draw(MyRenderContext rc, bool dark)
    {
        if (!Any)
            return null;
        IBorrowedDepthStencilTexture map = null;
        try
        {
            var size = MyGBuffer.Main.LBuffer.Size;
            map = MyManagers.RwTexturesPool.BorrowDepthStencil("WaterGlass", size.X, size.Y, MyRender11.Settings.User.HqDepth);
            rc.ClearDsv(map.Dsv, DepthStencilClearFlags.Depth | DepthStencilClearFlags.Stencil, MyRender11.DepthClearValue, 0);
            rc.SetScreenViewport();
            rc.SetRtv(map.Dsv);
            rc.SetDepthStencilState(MyDepthStencilStateManager.DefaultDepthState);
            rc.SetBlendState(null);
            rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
            rc.PixelShader.Set(null);

            var glass = MyManagers.GeometryRenderer.TransparentRenderData;
            MyRenderPassUtils.FillConstantBuffer(rc, MyCommon.ProjectionConstants, Matrix.Transpose(glass.ViewProjMatrix));
            rc.VertexShader.SetConstantBuffer(0, MyCommon.FrameConstants);
            rc.VertexShader.SetConstantBuffer(1, MyCommon.ProjectionConstants);
            rc.VertexShader.SetConstantBuffer(2, MyRenderPassUtils.GetPlaceholderObjectCB(rc, 255u));
            rc.SetVertexBuffer(2, glass.VBInstanceBuffer);
            for (int g = 0; g < glass.InstanceLodGroups.Count; g++)
            {
                var group = glass.InstanceLodGroups[g];
                var panes = group.Lod.PreprocessedParts.TransparentParts;
                if (panes == null)
                    continue;
                bool bound = false;
                for (int i = 0; i < panes.Count; i++)
                {
                    var material = panes[i].Material.Material;
                    if (dark && material.ColorAdd.W < Dark)
                        continue;
                    if (!bound)
                    {
                        bound = true;
                        rc.SetVertexBuffer(0, group.Lod.VB0);
                        rc.SetVertexBuffer(1, group.Lod.VB1);
                        rc.SetIndexBuffer(group.Lod.IB);
                    }
                    var shaders = panes[i].GetShaderBundle(group.State, group.MetalnessColorable);
                    rc.SetInputLayout(shaders.InputLayout);
                    rc.VertexShader.Set(shaders.VertexShader);
                    // One-sided as the game draws it: a window is dark from inside only
                    rc.SetRasterizerState(material.TriangleFaceCulling ? null : MyRasterizerStateManager.NocullRasterizerState);
                    rc.DrawIndexedInstanced(panes[i].IndicesCount, group.InstancesCount, panes[i].IndexStart, 0, group.OffsetInInstanceBuffer);
                }
            }
            rc.SetRtvNull();        // or Direct3D quietly refuses to let the next shader read it
            return map;
        }
        catch (Exception e)
        {
            map?.Release();
            Fail(e);
            return null;
        }
    }
}
