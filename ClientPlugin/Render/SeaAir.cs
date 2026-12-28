using System;
using System.Diagnostics;
using System.Threading;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// The air over the whole sky, for the sea to mirror and to be lit by (Shaders/SeaAirCS.hlsl): the game's own atmosphere shader with this
/// frame's numbers, run once for each direction above the horizon. The game's sky maps hold ships and rooms within 130 m of the
/// camera in place of the sky, and an air weaker and greyer than one sees.
///
/// Runs on the transparent stage's context (<see cref="WaterRenderer"/>). It fails alone: then the sea mirrors the game's maps.
/// </summary>
public static class SeaAir
{
    private const int MapSlot = 19, MapSize = 128, ConstantsSize = 192;     // t19 and SEA_AIR_SIZE in SeaAir.hlsli

    private static MyComputeShaders.Id shader;
    private static volatile int compileState;           // 0 not asked for, 1 running, 2 ready, 3 failed
    private static MipMap map;
    private static bool failed, shown;
    private static Vector3 up;

    /// <summary>1 the map of this frame is there, 0 there is no air here (the skybox is the whole sky), -1 the sea has to take the game's maps.</summary>
    public static int State { get; private set; } = -1;

    public static void ResetForSession() => failed = false;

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
                    string flat = ShaderSet.FlatFile("SeaAirCS.hlsl");
                    ShippedShaders.Offer(ShaderSet.SourceDirectory(), flat, MyShaderProfile.cs_5_0, null);
                    shader = MyComputeShaders.Create(flat);
                    Log.Info($"Mirrored air: ready in {watch.ElapsedMilliseconds} ms; so far {ShippedShaders.Counts}");
                    compileState = 2;
                }
                catch (Exception e)
                {
                    compileState = 3;
                    Log.Error(e, "The mirrored air could not be prepared: the sea mirrors the game's sky maps for this session");
                }
            }) { IsBackground = true, Name = "WaterModShader mirrored air" }.Start();
        }
        return compileState == 2;
    }

    /// <summary>Before the sea is drawn: this frame's sky. Binds and unbinds the compute stage only.</summary>
    public static void Update(MyRenderContext rc, Vector3D planet, Vector3D camera)
    {
        shown = false;
        State = -1;
        if (failed || !Compiled())
            return;
        try
        {
            var settings = MyRender11.Environment.Planet;
            uint? id = MyAtmosphereRenderer.Enabled ? MyAtmosphereRenderer.GetNearestAtmosphereId(camera) : null;
            if (id == null)
            {
                State = 0;
                return;
            }
            var atmosphere = MyAtmosphereRenderer.m_atmospheres[id.Value];
            if (!atmosphere.LutsPrecomputed)            // the game does that when it first draws this air
                return;
            if (map == null || map.Device != MyRender11.DeviceInstance)
            {
                map?.Dispose();
                map = new MipMap("WaterSeaAir", MapSize, 1);
            }

            up = Vector3.Normalize((Vector3)(camera - planet));
            MyAtmosphereRenderer.FillAtmosphereConstants(camera, atmosphere, settings.AtmosphereIntensityMultiplier, 0, out var constants);
            int steps = MyRender11.Settings.User.AtmosphereShaderQuality switch { MyRenderQualityEnum.LOW => 1, MyRenderQualityEnum.NORMAL => 2, _ => 4 };
            var toUp = new Vector4(up, steps);
            var dim = new Vector4(settings.AtmosphereIntensityAmbientMultiplier * MyRender11.Environment.Data.EnvironmentLight.EnvAtmosphereBrightness
                / Math.Max(settings.AtmosphereIntensityMultiplier, 1e-3f), settings.AtmosphereDesaturationFactorForward, 0, 0);
            IConstantBuffer cb = rc.GetObjectCB(ConstantsSize);
            var mapping = MyMapping.MapDiscard(rc, cb);
            mapping.WriteAndPosition(ref constants);
            mapping.WriteAndPosition(ref toUp);
            mapping.WriteAndPosition(ref dim);
            mapping.Unmap();

            var cs = rc.ComputeShader;
            try
            {
                cs.SetConstantBuffer(0, MyCommon.FrameConstants);
                cs.SetConstantBuffer(1, cb);
                cs.SetConstantBuffer(2, cb);
                cs.SetSamplers(0, MySamplerStateManager.StandardSamplers);
                cs.SetSrv(5, MyAtmosphereRenderer.AtmosphereLUT[id.Value].TransmittanceLut);
                cs.SetSrv(10, WaterRenderer.Skybox());
                cs.SetUav(0, map);
                cs.Set(shader);
                rc.Dispatch(MapSize / 8, MapSize / 8, 1);
            }
            finally
            {
                cs.SetUav(0, null);
                cs.SetSrv(5, null);
                cs.SetSrv(10, null);
                cs.SetConstantBuffer(1, null);
                cs.SetConstantBuffer(2, null);
                cs.Set(null);
            }
            rc.GenerateMips(map);
            shown = true;
            State = 1;
        }
        catch (Exception e)
        {
            failed = true;
            State = -1;
            Log.Error(e, "The mirrored air failed: the sea mirrors the game's sky maps for this session");
        }
    }

    /// <summary>With the other maps of light, for every pass of the sea.</summary>
    public static void Bind(MyRenderContext rc)
    {
        if (shown)
            rc.PixelShader.SetSrv(MapSlot, map);
    }

    public static void Unbind(MyRenderContext rc) => rc.PixelShader.SetSrv(MapSlot, null);

    /// <summary>AirUp of WaterGlobals: straight up where the map was made; w <see cref="State"/>.</summary>
    public static Vector4 Up => new Vector4(up, State);
}
