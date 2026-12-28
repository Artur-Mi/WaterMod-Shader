using System;
using System.Diagnostics;
using System.Threading;
using SharpDX.DXGI;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// The small copy of what stands above the water on the screen, with its mip levels, for the sea to mirror (Shaders/SeaMirrorCS.hlsl,
/// read by SeaMirror.hlsli): a mirror that waves have smeared is one look into a small copy, not many into the whole picture.
///
/// Runs on the transparent stage's context (<see cref="WaterRenderer"/>), after the scene copies. It fails alone: then the sea mirrors
/// only the sky.
/// </summary>
public static class SeaMirrorMap
{
    private const int ThingsSlot = 12, LightSlot = 13, ConstantsSize = 80;

    private static MyComputeShaders.Id shader;
    private static volatile int compileState;           // 0 not asked for, 1 running, 2 ready, 3 failed
    private static MipMap things, light;
    private static bool failed, shown;
    private static Vector4 place;
    private static float looks, taps, reach;

    public static void ResetForSession() => failed = false;

    /// <summary>
    /// What each level costs and shows: the looks along the ray, the looks at the image, the screen's pixels to a texel, how far a ray goes (m).
    /// Also in tools/fluidbox/MirrorScene.cs, which draws and times them.
    /// </summary>
    private static (int looks, int taps, int block, float reach) Level(SsrQuality quality) => quality switch
    {
        SsrQuality.High => (8, 6, 2, 400f),
        SsrQuality.Medium => (5, 4, 2, 250f),
        SsrQuality.Low => (4, 3, 4, 250f),
        _ => default,
    };

    /// <summary>On a thread of its own: the sea must not wait for it.</summary>
    private static bool Compiled()
    {
        if (compileState == 0)
        {
            compileState = 1;
            new Thread(() =>
            {
                try
                {
                    var watch = Stopwatch.StartNew();
                    string flat = ShaderSet.FlatFile("SeaMirrorCS.hlsl");
                    ShippedShaders.Offer(ShaderSet.SourceDirectory(), flat, MyShaderProfile.cs_5_0, null);
                    shader = MyComputeShaders.Create(flat);
                    Log.Info($"Mirrored things: ready in {watch.ElapsedMilliseconds} ms; so far {ShippedShaders.Counts}");
                    compileState = 2;
                }
                catch (Exception e)
                {
                    compileState = 3;
                    Log.Error(e, "The mirror could not be prepared: the sea mirrors only the sky for this session");
                }
            }) { IsBackground = true, Name = "WaterModShader mirror" }.Start();
        }
        return compileState == 2;
    }

    /// <summary>No mirror in this frame, until <see cref="Update"/> made one.</summary>
    public static void Clear() => shown = false;

    /// <summary>
    /// After the scene copies, before the sea is drawn into the scene. Binds and unbinds the compute stage only. height: the camera's above
    /// the calm sea; swell: how far under that the water may lie; radius: the sea's.
    /// </summary>
    public static void Update(MyRenderContext rc, SsrQuality quality, IRtvTexture color, IDepthStencil depth, Vector3 up, float height, float swell, float radius)
    {
        shown = false;
        if (failed || quality == SsrQuality.Off || height <= 0 || !Compiled())
            return;
        try
        {
            var level = Level(quality);
            int width = (color.Size.X + level.block - 1) / level.block, rows = (color.Size.Y + level.block - 1) / level.block;
            if (things == null || things.Device != MyRender11.DeviceInstance || things.Size.X != width || things.Size.Y != rows)
            {
                things?.Dispose();
                light?.Dispose();
                things = null;
                light = null;
                things = new MipMap("WaterMirrorThings", width, rows, 1, Format.R16G16_Float);
                light = new MipMap("WaterMirrorLight", width, rows, 1, Format.R16G16B16A16_Float);
            }

            // The rendered area can be smaller than the copies (dynamic resolution); it is their upper left part
            Vector2I screen = MyRender11.ResolutionI;
            ref readonly Matrix projection = ref MyRender11.Environment.Matrices.Projection;
            ref readonly Matrix toWorld = ref MyRender11.Environment.Matrices.InvViewAt0;
            // As compute_screen_ray in the game's Frame.hlsli, for the corners
            var corner = Vector3.TransformNormal(new Vector3((projection.M31 - 1) / projection.M11, (projection.M32 + 1) / projection.M22, -1), toWorld);
            var right = Vector3.TransformNormal(new Vector3(2 / projection.M11, 0, 0), toWorld);
            var down = Vector3.TransformNormal(new Vector3(0, -2 / projection.M22, 0), toWorld);

            IConstantBuffer cb = rc.GetObjectCB(ConstantsSize);
            var mapping = MyMapping.MapDiscard(rc, cb);
            var row = new Vector4(corner, screen.X);
            mapping.WriteAndPosition(ref row);
            row = new Vector4(right, screen.Y);
            mapping.WriteAndPosition(ref row);
            row = new Vector4(down, level.block);
            mapping.WriteAndPosition(ref row);
            row = new Vector4(up, height);
            mapping.WriteAndPosition(ref row);
            row = new Vector4(-swell, 0.5f / radius, 0.6f * height, 0);
            mapping.WriteAndPosition(ref row);
            mapping.Unmap();

            var cs = rc.ComputeShader;
            try
            {
                cs.SetConstantBuffer(0, MyCommon.FrameConstants);
                cs.SetConstantBuffer(1, cb);
                cs.SetSrv(0, color);
                cs.SetSrv(1, depth.SrvDepth);
                cs.SetUav(0, things);
                cs.SetUav(1, light);
                cs.Set(shader);
                rc.Dispatch((width + 7) / 8, (rows + 7) / 8, 1);
            }
            finally
            {
                cs.SetUav(0, null);
                cs.SetUav(1, null);
                cs.SetSrv(0, null);
                cs.SetSrv(1, null);
                cs.SetConstantBuffer(1, null);
                cs.Set(null);
            }
            rc.GenerateMips(things);
            rc.GenerateMips(light);
            float texelsX = screen.X / (float)level.block, texelsY = screen.Y / (float)level.block;
            place = new Vector4(texelsX, texelsY, texelsX / width, texelsY / rows);
            looks = level.looks;
            taps = level.taps;
            reach = level.reach;
            shown = true;
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "The mirror failed: the sea mirrors only the sky for this session");
        }
    }

    public static void Bind(MyRenderContext rc)
    {
        if (!shown)
            return;
        rc.PixelShader.SetSrv(ThingsSlot, things);
        rc.PixelShader.SetSrv(LightSlot, light);
    }

    public static void Unbind(MyRenderContext rc)
    {
        rc.PixelShader.SetSrv(ThingsSlot, null);
        rc.PixelShader.SetSrv(LightSlot, null);
    }

    /// <summary>For WaterGlobals: x the looks along the ray (0: no mirror), y the reach (m), z the looks at the image.</summary>
    public static Vector3 Looks => shown ? new Vector3(looks, reach, taps) : Vector3.Zero;

    /// <summary>MirrorPlace of WaterGlobals: xy the rendered area in texels of the copy, zw the part of the copy that it fills.</summary>
    public static Vector4 Place => place;
}
