using System;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using SharpDX.Direct3D;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// M8 step 7d (D27): the splashes of small things, for the render side. Their numbers go into b13; from those the sea's shader draws foam and rings,
/// <see cref="HullSpray"/> the drops and <see cref="HullBubbles"/> the bubbles, each in the same pass as a ship's. No simulation, no memory.
/// Fails alone: an error switches only the splashes off for the session.
/// </summary>
public static class Splashes
{
    private const int Slot = 13, Size = SplashFrame.Rows * 16;      // b13, WaterSplashes in Splash.hlsli

    private static volatile SplashFrame published;
    private static readonly Vector4[] rows = new Vector4[SplashFrame.Rows];
    private static int count;
    private static long planet;
    private static float swell;
    private static bool failed;

    private static volatile int state;              // 0 not asked for, 1 on their way, 2 ready, 3 failed
    private static readonly MyVertexShaders.Id[] dropsVs = new MyVertexShaders.Id[2];
    private static MyPixelShaders.Id dropsPs = MyPixelShaders.Id.NULL;
    private static readonly MyVertexShaders.Id[] bubblesVs = new MyVertexShaders.Id[4];

    /// <summary>Game thread: they would be drawn, so the mod's puff can go.</summary>
    public static bool Usable => state == 2 && !failed;

    /// <summary>Game thread, every tick there are any; null: none.</summary>
    public static void Publish(SplashFrame frame) => published = frame;

    public static void ResetForSession()
    {
        failed = false;
        count = 0;
        published = null;
    }

    /// <summary>Once per frame, before the sea is drawn: where they are now, on the sea the camera is closest to.</summary>
    internal static void Place(WaterSnapshot water, Vector3D camera, in WaterRenderer.CameraState st, long now, int variant, bool dryRooms)
    {
        count = 0;
        if (failed || !Config.Current.Splashes)
            return;
        if (state == 0)
        {
            state = 1;
            ShaderSet.Start("splashes", Load);
        }
        if (st.Height < 300)
        {
            // Asked for before the first splash, which would be over by the time they are there
            ShaderSet.Resolve(variant % ShaderSet.ShadowVariants + ShaderSet.SpraySet * ShaderSet.ShadowVariants);
            ShaderSet.Ready(ShaderSet.Bubbles, dryRooms);
        }
        var frame = published;
        if (frame == null || state != 2)
            return;
        try
        {
            planet = water.PlanetId;
            swell = (float)Math.Abs(st.Amplitude);
            count = frame.Lay(water, camera, frame.TickAt(now), st.Timer, (float)st.Amplitude, rows);
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    /// <summary>How many there are on this sea in this frame.</summary>
    public static int On(long planetId) => failed || planetId != planet ? 0 : count;

    /// <summary>There are some in this frame.</summary>
    public static bool Any => count > 0 && !failed;

    /// <summary>Marks the pixels their foam and rings can be on.</summary>
    public static void Mark(SeaParts parts, Vector3 up, ref Matrix viewProj, Vector2 screen)
    {
        if (failed)
            return;
        for (int i = 0; i < count; i++)
        {
            Vector4 at = rows[4 * i + 1], u = rows[4 * i + 2];
            float reach = Splash.Reach(u.W, rows[4 * i + 3].W, at.W);
            Vector3 x = new Vector3(u.X, u.Y, u.Z) * reach, z = Vector3.Cross(up, x);
            Vector4 rect = SeaParts.None;
            SeaParts.Cover(ref rect, new Vector3(at.X, at.Y, at.Z), x, up * (swell + 1), z, ref viewProj, screen);
            parts.Mark(rect);
        }
    }

    /// <summary>For the sea's second step. With none, nothing is there: zeros to the shader.</summary>
    public static void Bind(MyRenderContext rc)
    {
        if (count == 0 || failed)
        {
            rc.DeviceContext.PixelShader.SetConstantBuffer(Slot, null);
            return;
        }
        rc.DeviceContext.PixelShader.SetConstantBuffer(Slot, Write(rc).Buffer);
    }

    public static void Unbind(MyRenderContext rc) => rc.DeviceContext.PixelShader.SetConstantBuffer(Slot, null);

    private static IConstantBuffer Write(MyRenderContext rc)
    {
        IConstantBuffer cb = rc.GetObjectCB(Size);
        var m = MyMapping.MapDiscard(rc, cb);
        m.WriteAndPosition(rows, SplashFrame.Rows);
        m.Unmap();
        return cb;
    }

    /// <summary>Into the sum of <see cref="HullSpray.Draw"/>, whose pictures and depth are bound. kind: which of its vertex shaders.</summary>
    internal static void DrawDrops(MyRenderContext rc, int kind)
    {
        rc.VertexShader.Set(dropsVs[kind]);
        rc.PixelShader.Set(dropsPs);
        Draw(rc, 6, Splash.Drops);
    }

    /// <summary>Into one of the sums of <see cref="HullBubbles.Draw"/>, with its pixel shader. kind: which of its vertex shaders.</summary>
    internal static void DrawBubbles(MyRenderContext rc, int kind)
    {
        rc.VertexShader.Set(bubblesVs[kind]);
        Draw(rc, 4, Splash.Bubbles);
    }

    private static void Draw(MyRenderContext rc, int vertices, int each)
    {
        try
        {
            rc.DeviceContext.VertexShader.SetConstantBuffer(Slot, Write(rc).Buffer);
            rc.DrawInstanced(vertices, count * each, 0, 0);
        }
        catch (Exception e)
        {
            Fail(e);
        }
        finally
        {
            rc.DeviceContext.VertexShader.SetConstantBuffer(Slot, null);
        }
    }

    private static void Fail(Exception e)
    {
        failed = true;
        Log.Error(e, "Splashes failed; switched off for this session (the sea stays, and the Water Mod's puffs are back)");
    }

    // ---- the shaders

    private static readonly ShaderMacro[] Drops = { new ShaderMacro("SPLASH", 1) };
    // As HullSpray.Kinds
    private static readonly ShaderMacro[][] DropKinds = { Drops, new[] { new ShaderMacro("SPLASH", 1), new ShaderMacro("NO_SHADOWS", null) } };
    // As HullBubbles.Kinds
    private static readonly ShaderMacro[][] Bubbles =
    {
        new[] { new ShaderMacro("SPLASH", 1) }, new[] { new ShaderMacro("SPLASH", 1), new ShaderMacro("SINGLE", 1) },
        new[] { new ShaderMacro("SPLASH", 1), new ShaderMacro("NO_SHADOWS", null) }, new[] { new ShaderMacro("SPLASH", 1), new ShaderMacro("SINGLE", 1), new ShaderMacro("NO_SHADOWS", null) },
    };

    private static void Load()
    {
        try
        {
            foreach (int other in new[] { WaterRenderer.GlobalsSize, WaterRenderer.InstancesSize, WaterLights.CbSize, Marshal.SizeOf(typeof(HullConstants)), FloodLay.Rows * 16 })
                if (other == Size)
                    throw new InvalidOperationException($"a constant buffer of {Size} bytes is already in use");
            string folder = ShaderSet.SourceDirectory();
            HullSpray.Prepare(folder);              // the pictures, and what a ship's are drawn with
            HullBubbles.Prepare(folder);
            string vs, ps, bubbles;
            lock (HullSpray.Preparing)
            {
                vs = ShaderSet.FlatFile("HullSprayVS.hlsl");
                ps = ShaderSet.FlatFile("HullSprayPS.hlsl");
                bubbles = ShaderSet.FlatFile("HullBubblesVS.hlsl");
                for (int i = 0; i < dropsVs.Length; i++)
                {
                    ShippedShaders.Offer(folder, vs, MyShaderProfile.vs_5_0, DropKinds[i]);
                    dropsVs[i] = MyVertexShaders.Create(vs, DropKinds[i]);
                }
                ShippedShaders.Offer(folder, ps, MyShaderProfile.ps_5_0, Drops);
                dropsPs = MyPixelShaders.Create(ps, Drops);
                for (int i = 0; i < bubblesVs.Length; i++)
                {
                    ShippedShaders.Offer(folder, bubbles, MyShaderProfile.vs_5_0, Bubbles[i]);
                    bubblesVs[i] = MyVertexShaders.Create(bubbles, Bubbles[i]);
                }
            }
            if (Array.IndexOf(dropsVs, MyVertexShaders.Id.NULL) >= 0 || dropsPs == MyPixelShaders.Id.NULL || Array.IndexOf(bubblesVs, MyVertexShaders.Id.NULL) >= 0)
                throw new InvalidOperationException("no shader came back");
            state = 2;
            Log.Info("Splashes: ready");
        }
        catch (Exception e)
        {
            state = 3;
            Log.Error(e, "The shaders for splashes did not compile; the Water Mod's puffs stay");
        }
    }
}
