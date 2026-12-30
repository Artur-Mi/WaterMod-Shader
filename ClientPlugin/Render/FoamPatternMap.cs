using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// The pattern of foam (<see cref="FoamPattern"/>) on the card: 11 MB, made once on a thread of its own. Until it is there, and if it cannot be
/// made, foam is smooth: an even film where it is thin, closed where it is thick.
/// </summary>
public static class FoamPatternMap
{
    private const int Slot = 1;                 // t1 in HullFoam.hlsli

    private sealed class Pattern : ISrvBindable
    {
        public SharpDX.Direct3D11.Device Device;
        public Texture2D Texture;
        public ShaderResourceView Srv { get; set; }
        public string Name => "WaterFoamPattern";
        public SharpDX.Direct3D11.Resource Resource => Texture;
        public Vector3I Size3 => new Vector3I(FoamPattern.Size, FoamPattern.Size, FoamPattern.Slices);
        public Vector2I Size => new Vector2I(FoamPattern.Size);
    }

    private static volatile Pattern pattern;
    private static volatile int state;          // 0 not asked for, 1 on its way, 2 ready, 3 failed

    /// <summary>Render thread, every frame: true when it is there. The first call starts it.</summary>
    private static bool Ready()
    {
        if (state == 2 && pattern.Device != MyRender11.DeviceInstance)
        {
            // A new device: the old one took the texture with it
            pattern.Srv.Dispose();
            pattern.Texture.Dispose();
            pattern = null;
            state = 0;
        }
        if (state == 0)
        {
            state = 1;
            Start(MyRender11.DeviceInstance);
        }
        return state == 2;
    }

    // Of its own: Ready runs every frame, and what a lambda captures is allocated where its method begins
    private static void Start(SharpDX.Direct3D11.Device device) =>
        new Thread(() => Make(device)) { IsBackground = true, Name = "WaterModShader foam" }.Start();

    private static void Make(SharpDX.Direct3D11.Device device)
    {
        try
        {
            var watch = Stopwatch.StartNew();
            sbyte[][] levels = FoamPattern.Build();
            var pins = new GCHandle[levels.Length];
            var data = new DataBox[levels.Length];
            var made = new Pattern { Device = device };
            try
            {
                for (int i = 0; i < levels.Length; i++)
                {
                    int row = 4 * (FoamPattern.Size >> i % FoamPattern.Levels);
                    pins[i] = GCHandle.Alloc(levels[i], GCHandleType.Pinned);
                    data[i] = new DataBox(pins[i].AddrOfPinnedObject(), row, levels[i].Length);
                }
                made.Texture = new Texture2D(device, new Texture2DDescription
                {
                    Width = FoamPattern.Size, Height = FoamPattern.Size, ArraySize = FoamPattern.Slices, MipLevels = FoamPattern.Levels,
                    Format = Format.R8G8B8A8_SNorm, SampleDescription = new SampleDescription(1, 0),
                    BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable,
                }, data);
            }
            finally
            {
                foreach (var pin in pins)
                    if (pin.IsAllocated)
                        pin.Free();
            }
            made.Srv = new ShaderResourceView(device, made.Texture);
            pattern = made;
            state = 2;
            Log.Info($"Pattern of foam: ready in {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception e)
        {
            state = 3;
            Log.Error(e, "The pattern of foam could not be made: foam looks smooth for this session");
        }
    }

    /// <summary>For the sea's second step.</summary>
    public static void Bind(MyRenderContext rc)
    {
        if (Ready())
            rc.PixelShader.SetSrv(Slot, pattern);
    }

    public static void Unbind(MyRenderContext rc) => rc.PixelShader.SetSrv(Slot, null);
}
