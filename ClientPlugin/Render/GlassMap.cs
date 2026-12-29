using System;
using System.Collections.Generic;
using HarmonyLib;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using VRage.Render11.Common;
using VRage.Render11.GeometryStage2.Common;
using VRage.Render11.GeometryStage2.RenderPass;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Where the game's glass is on the screen, as a depth map of its own (D23). The game draws glass after the sea and knows of no water: a room's
/// water hides the pane behind it, tint and all, and from under water a pane's tint fell on the water before it. Both need the pane's place
/// from here. The game has two renderers for it: the instanced models (windows, screens) and an older one (cockpits, characters). Fails alone: then glass and water are as the game leaves them.
/// </summary>
public static class GlassMap
{
    /// <summary>
    /// What a pane covers of its own accord (the alpha its material adds) for <c>PaneLight</c> in WaterPS.hlsl to hold: the dark side of
    /// windows and canopies, 0.9. Their other side is clear but for its dirt, 1 to 2 %, and the game's other glass adds 0.5 at most.
    /// </summary>
    private const float Dark = 0.85f;

    private static bool failed;
    private static readonly List<MyRenderableProxy> older = new List<MyRenderableProxy>();

    public static void ResetForSession()
    {
        failed = false;
        older.Clear();
    }

    /// <summary>At the start of the transparent stage: what the game's older renderer is going to draw, before that empties its list.</summary>
    public static void Collect()
    {
        older.Clear();
        if (failed || !MyRender11.Settings.DrawTransparentModels)
            return;
        var list = MyTransparentModelRenderer.Renderables;
        for (int i = 0; i < list.Count; i++)
            older.Add(list[i].RenderProxy);
    }

    /// <summary>Whether the game will draw any glass in this frame.</summary>
    public static bool Any => !failed && MyRender11.DebugOverrides.OIT && (older.Count > 0 || Instanced);

    private static bool Instanced => MyRender11.Settings.DrawTransparentModelsInstanced && MyManagers.GeometryRenderer.HasTransparentInstances();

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
            if (Instanced)
                DrawInstanced(rc, dark, ref map);
            DrawOlder(rc, dark, ref map);
            if (map != null)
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

    private static MyPixelShaders.Id tint = MyPixelShaders.Id.NULL;
    private static volatile int state;      // of that shader: 0 not asked for, 1 on its way, 2 ready, 3 failed
    private static IBlendState times;

    /// <summary>Every frame that may need <see cref="Tint"/>: false while its shader is not there.</summary>
    public static bool CanTint()
    {
        if (state == 0)
        {
            state = 1;
            ShaderSet.Start("glass", Load);
        }
        return state == 2 && !failed;
    }

    private static void Load()
    {
        try
        {
            string ps = ShaderSet.FlatFile("PaneTintPS.hlsl");
            ShippedShaders.Offer(ShaderSet.SourceDirectory(), ps, MyShaderProfile.ps_5_0, null);
            tint = MyPixelShaders.Create(ps);
            state = tint == MyPixelShaders.Id.NULL ? 3 : 2;
        }
        catch (Exception e)
        {
            state = 3;
            Log.Error(e, "The shader for glass under the sea did not compile: windows there have no tint");
        }
    }

    /// <summary>
    /// Between the sea's two steps: the dark panes behind its surface into the copies of the scene (PaneTintPS.hlsl). The maps it reads, and that
    /// of the panes, are bound; the copies must not be. Leaves its states and targets bound.
    /// </summary>
    public static void Tint(MyRenderContext rc, IRtvBindable color, IDepthStencil depth)
    {
        if (!CanTint())
            return;
        try
        {
            if (times == null)
            {
                var desc = default(BlendStateDescription);
                desc.RenderTarget[0].IsBlendEnabled = true;
                desc.RenderTarget[0].RenderTargetWriteMask = ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue;
                desc.RenderTarget[0].BlendOperation = desc.RenderTarget[0].AlphaBlendOperation = BlendOperation.Add;
                desc.RenderTarget[0].SourceBlend = desc.RenderTarget[0].SourceAlphaBlend = BlendOption.Zero;
                desc.RenderTarget[0].DestinationBlend = BlendOption.SourceColor;
                desc.RenderTarget[0].DestinationAlphaBlend = BlendOption.One;
                times = MyManagers.BlendStates.CreateResource("WaterPaneTint", ref desc);
            }
            rc.SetRtv(depth.Dsv, color);
            rc.SetDepthStencilState(MyDepthStencilStateManager.DepthTestWrite);
            rc.SetBlendState(times);
            rc.VertexShader.Set(ShaderSet.VolumeVertexShader);
            rc.PixelShader.Set(tint);
            rc.Draw(3, 0);
        }
        catch (Exception e)
        {
            Fail(e);
        }
        rc.SetBlendState(null);
    }

    private static IBorrowedDepthStencilTexture Empty(MyRenderContext rc)
    {
        var size = MyGBuffer.Main.LBuffer.Size;
        var map = MyManagers.RwTexturesPool.BorrowDepthStencil("WaterGlass", size.X, size.Y, MyRender11.Settings.User.HqDepth);
        rc.ClearDsv(map.Dsv, DepthStencilClearFlags.Depth | DepthStencilClearFlags.Stencil, MyRender11.DepthClearValue, 0);
        return map;
    }

    private static void DrawInstanced(MyRenderContext rc, bool dark, ref IBorrowedDepthStencilTexture map)
    {
        var glass = MyManagers.GeometryRenderer.TransparentRenderData;
        for (int g = 0; g < glass.InstanceLodGroups.Count; g++)
        {
            var group = glass.InstanceLodGroups[g];
            // Faded models are left out: the Water Mod keeps two planes of 500 m around the camera that are faded away altogether, and what is
            // transparent before them got the water of all the way there
            var panes = group.State == MyInstanceLodState.Dithered ? null : group.Lod.PreprocessedParts.TransparentParts;
            if (panes == null)
                continue;
            bool bound = false;
            for (int i = 0; i < panes.Count; i++)
            {
                var material = panes[i].Material.Material;
                if (dark && material.ColorAdd.W < Dark)
                    continue;
                if (map == null)
                {
                    map = Empty(rc);
                    rc.SetScreenViewport();
                    rc.SetRtv(map.Dsv);
                    rc.SetDepthStencilState(MyDepthStencilStateManager.DefaultDepthState);
                    rc.SetBlendState(null);
                    rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
                    rc.PixelShader.Set(null);
                    MyRenderPassUtils.FillConstantBuffer(rc, MyCommon.ProjectionConstants, Matrix.Transpose(glass.ViewProjMatrix));
                    rc.VertexShader.SetConstantBuffer(0, MyCommon.FrameConstants);
                    rc.VertexShader.SetConstantBuffer(1, MyCommon.ProjectionConstants);
                    rc.VertexShader.SetConstantBuffer(2, MyRenderPassUtils.GetPlaceholderObjectCB(rc, 255u));
                    rc.SetVertexBuffer(2, glass.VBInstanceBuffer);
                }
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
                // One-sided as the game draws it: a window has a dark side and a clear one, and which of them the eye sees is up to how it was built in
                rc.SetRasterizerState(material.TriangleFaceCulling ? null : MyRasterizerStateManager.NocullRasterizerState);
                rc.DrawIndexedInstanced(panes[i].IndicesCount, group.InstancesCount, panes[i].IndexStart, 0, group.OffsetInInstanceBuffer);
            }
        }
    }

    /// <summary>Virtual and internal: Pulsar's compiler does not open those.</summary>
    private static Action<MyRenderingPass> end;

    /// <summary>With the game's own pass for them, as it draws their depth for the decals on glass.</summary>
    private static void DrawOlder(MyRenderContext rc, bool dark, ref IBorrowedDepthStencilTexture map)
    {
        var pass = MyTransparentModelPass.Instance;
        bool begun = false;
        for (int i = 0; i < older.Count; i++)
        {
            var proxy = older[i];
            if (proxy.Material.Info.GeometryTextureRef.IsUsed || !MyTransparentMaterials.TryGetMaterial(proxy.Material.Info.Name, out var material)
                || dark && material.ColorAdd.W < Dark)
                continue;
            if (!begun)
            {
                begun = true;
                map ??= Empty(rc);
                pass.SetDeferred(rc);
                pass.ViewProjection = MyRender11.Environment.Matrices.ViewProjectionAt0;
                pass.Viewport = new MyViewport(MyRender11.ResolutionI.X, MyRender11.ResolutionI.Y);
                pass.BeginDepthOnly();
                rc.SetRtv(map.Dsv);
            }
            pass.RecordCommandsDepthOnly(proxy);
        }
        if (begun)
        {
            end ??= AccessTools.MethodDelegate<Action<MyRenderingPass>>(AccessTools.Method(typeof(MyRenderingPass), "End"));
            end(pass);
            pass.Init();
        }
    }
}
