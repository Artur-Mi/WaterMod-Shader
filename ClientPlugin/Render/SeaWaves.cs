using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// The small waves of the open sea (setting SeaWaves): a spectrum of about 30000 waves turned into slopes on the GPU every frame
/// (Shaders/SeaWavesCS.hlsl, <see cref="SeaSpectrum"/>), read by the surface shader at t18 (Shaders/SeaWaves.hlsli). Only what
/// one sees: ships float on the mod's own swell, as before.
///
/// Runs on the transparent stage's context (<see cref="WaterRenderer"/>). It fails alone: then the sea has the eight waves and
/// the noise it had before.
/// </summary>
public static class SeaWaves
{
    private const int MapSlot = 18, ClockSlot = 11;     // t18 (SeaWaves.hlsli), b11 of the compute stage (SeaWavesCS.hlsl)

    /// <summary>What the pixel shader needs to read them: the end of WaterGlobals (WaterCommon.hlsli).</summary>
    public const int VectorCount = 2 * SeaSpectrum.Tiles + 2;

    private static readonly ShaderMacro[][] Macros = { new[] { new ShaderMacro("K_ROWS", 1) }, new[] { new ShaderMacro("K_COLUMNS", 1) } };
    private static readonly MyComputeShaders.Id[] shaders = new MyComputeShaders.Id[2];
    private static volatile int compileState;           // 0 not asked for, 1 running, 2 ready, 3 failed
    private static volatile Vector4[] spectrum;

    private static ISrvUavBuffer waves, half;
    private static SlopeMap map;
    private static readonly SeaPlacement placement = new SeaPlacement();
    private static readonly Vector4[] clock = new Vector4[1 + SeaSpectrum.Tiles];
    private static Vector3D centre;
    private static bool failed;

    /// <summary>The map of this frame is there: the surface shader may read it.</summary>
    public static bool Shown { get; private set; }

    public static void ResetForSession()
    {
        failed = false;
        placement.Forget();
    }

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
                    string flat = ShaderSet.FlatFile("SeaWavesCS.hlsl"), folder = ShaderSet.SourceDirectory();
                    for (int i = 0; i < shaders.Length; i++)
                    {
                        ShippedShaders.Offer(folder, flat, MyShaderProfile.cs_5_0, Macros[i]);
                        shaders[i] = MyComputeShaders.Create(flat, Macros[i]);
                    }
                    spectrum = SeaSpectrum.Build();
                    Log.Info($"Sea waves: ready in {watch.ElapsedMilliseconds} ms; so far {ShippedShaders.Counts}");
                    compileState = 2;
                }
                catch (Exception e)
                {
                    compileState = 3;
                    Log.Error(e, "Sea waves could not be prepared: the sea keeps its simple small waves for this session");
                }
            }) { IsBackground = true, Name = "WaterModShader sea waves" }.Start();
        }
        return compileState == 2;
    }

    /// <summary>Before the sea is drawn: this frame's slopes. Binds and unbinds the compute stage only.</summary>
    /// <param name="planet">centre of the sea the camera is closest to</param>
    /// <param name="seconds">the detail waves' clock</param>
    public static void Update(MyRenderContext rc, Vector3D planet, Vector3D camera, double seconds)
    {
        Shown = false;
        if (failed || !Config.Current.SeaWaves || !Compiled())
            return;
        try
        {
            Prepare();
            if (planet != centre)
                placement.Forget();
            centre = planet;
            placement.Move(camera - planet);

            clock[0].X = (float)(seconds / SeaSpectrum.Period - Math.Floor(seconds / SeaSpectrum.Period));
            for (int i = 0; i < SeaSpectrum.Tiles; i++)
                clock[1 + i].X = (float)(2 * Math.PI / SeaSpectrum.Size[i]);
            IConstantBuffer cb = rc.GetObjectCB(clock.Length * 16);
            var mapping = MyMapping.MapDiscard(rc, cb);
            mapping.WriteAndPosition(clock, clock.Length, 0);
            mapping.Unmap();

            var cs = rc.ComputeShader;
            try
            {
                rc.DeviceContext.ComputeShader.SetConstantBuffer(ClockSlot, cb.Buffer);
                cs.SetSrv(0, waves);
                cs.SetUav(0, half);
                cs.Set(shaders[0]);
                rc.Dispatch(SeaSpectrum.N, SeaSpectrum.Tiles, 1);
                cs.SetUav(0, null);
                cs.SetSrv(0, half);
                cs.SetUav(0, map);
                cs.Set(shaders[1]);
                rc.Dispatch(SeaSpectrum.N, SeaSpectrum.Tiles, 1);
            }
            finally
            {
                cs.SetUav(0, null);
                cs.SetSrv(0, null);
                cs.Set(null);
                rc.DeviceContext.ComputeShader.SetConstantBuffer(ClockSlot, null);
            }
            rc.GenerateMips(map);
            Shown = true;
        }
        catch (Exception e)
        {
            failed = true;
            Log.Error(e, "Sea waves failed: the sea keeps its simple small waves for this session");
        }
    }

    public static void Bind(MyRenderContext rc)
    {
        if (Shown)
            rc.PixelShader.SetSrv(MapSlot, map);
    }

    public static void Unbind(MyRenderContext rc) => rc.PixelShader.SetSrv(MapSlot, null);

    /// <summary>The tiles' place, their size (w: 1 when they are there) and how rough each is (w: the waves too short to draw).</summary>
    public static void Write(Vector4[] to, int first)
    {
        placement.Rows.CopyTo(to, first);
        to[first + 2 * SeaSpectrum.Tiles] = new Vector4((float)SeaSpectrum.Size[0], (float)SeaSpectrum.Size[1], (float)SeaSpectrum.Size[2], Shown ? 1 : 0);
        to[first + 2 * SeaSpectrum.Tiles + 1] = new Vector4(SeaSpectrum.Variance[0], SeaSpectrum.Variance[1], SeaSpectrum.Variance[2], SeaSpectrum.Unresolved);
    }

    private static void Prepare()
    {
        if (map != null && map.Device == MyRender11.DeviceInstance)
            return;
        map?.Dispose();
        map = null;
        if (waves != null) MyManagers.Buffers.Dispose(waves);
        if (half != null) MyManagers.Buffers.Dispose(half);
        waves = half = null;
        var data = GCHandle.Alloc(spectrum, GCHandleType.Pinned);
        try { waves = MyManagers.Buffers.CreateSrvUav("WaterSeaSpectrum", spectrum.Length, 16, data.AddrOfPinnedObject()); }
        finally { data.Free(); }
        half = MyManagers.Buffers.CreateSrvUav("WaterSeaHalf", spectrum.Length, 8);
        map = new SlopeMap();
    }

    /// <summary>A layer per tile, with mip levels the GPU fills. Made here: the game's managers have no such kind.</summary>
    private sealed class SlopeMap : ISrvBindable, IUavBindable, IDisposable
    {
        public readonly SharpDX.Direct3D11.Device Device = MyRender11.DeviceInstance;
        private readonly Texture2D texture;

        public SlopeMap()
        {
            texture = new Texture2D(Device, new Texture2DDescription
            {
                Width = SeaSpectrum.N, Height = SeaSpectrum.N, ArraySize = SeaSpectrum.Tiles, MipLevels = 0, Format = Format.R16G16B16A16_Float,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, OptionFlags = ResourceOptionFlags.GenerateMipMaps,
                BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess | BindFlags.RenderTarget,
            });
            Srv = new ShaderResourceView(Device, texture);
            Uav = new UnorderedAccessView(Device, texture);
        }

        public ShaderResourceView Srv { get; }
        public UnorderedAccessView Uav { get; }
        public string Name => "WaterSeaSlopes";
        public SharpDX.Direct3D11.Resource Resource => texture;
        public Vector3I Size3 => new Vector3I(SeaSpectrum.N, SeaSpectrum.N, SeaSpectrum.Tiles);
        public Vector2I Size => new Vector2I(SeaSpectrum.N);

        public void Dispose()
        {
            Uav.Dispose();
            Srv.Dispose();
            texture.Dispose();
        }
    }
}
