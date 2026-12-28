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
/// The noise of the light on the seabed (<see cref="CausticNoise"/>) on the card: 4 MB, made once on a thread of its own. Until it is there, and
/// if it cannot be made, the seabed has no such light.
/// </summary>
public static class CausticMap
{
    private const int Slot = 14;                // t14 in WaterPS.hlsl

    private sealed class Volume : ISrvBindable
    {
        public SharpDX.Direct3D11.Device Device;
        public Texture3D Texture;
        public ShaderResourceView Srv { get; set; }
        public string Name => "WaterCausticNoise";
        public SharpDX.Direct3D11.Resource Resource => Texture;
        public Vector3I Size3 => new Vector3I(CausticNoise.Size);
        public Vector2I Size => new Vector2I(CausticNoise.Size);
    }

    private static volatile Volume volume;
    private static volatile int state;          // 0 not asked for, 1 on its way, 2 ready, 3 failed

    /// <summary>It is bound, so the shader may show the light. Not the same as being ready: that can come between two calls of a frame.</summary>
    public static bool Bound { get; private set; }

    /// <summary>Render thread, every frame that wants it: true when it is there. The first call starts it.</summary>
    private static bool Ready()
    {
        if (state == 2 && volume.Device != MyRender11.DeviceInstance)
        {
            // A new device: the old one took the texture with it
            volume.Srv.Dispose();
            volume.Texture.Dispose();
            volume = null;
            state = 0;
        }
        if (state == 0)
        {
            state = 1;
            var device = MyRender11.DeviceInstance;
            new Thread(() => Make(device)) { IsBackground = true, Name = "WaterModShader caustics" }.Start();
        }
        return state == 2;
    }

    private static void Make(SharpDX.Direct3D11.Device device)
    {
        try
        {
            var watch = Stopwatch.StartNew();
            short[] noise = CausticNoise.Build();
            const int size = CausticNoise.Size;
            var made = new Volume { Device = device };
            var pin = GCHandle.Alloc(noise, GCHandleType.Pinned);
            try
            {
                made.Texture = new Texture3D(device, new Texture3DDescription
                {
                    Width = size, Height = size, Depth = size, MipLevels = 1, Format = Format.R16_SNorm,
                    BindFlags = BindFlags.ShaderResource, Usage = ResourceUsage.Immutable,
                }, new[] { new DataBox(pin.AddrOfPinnedObject(), size * 2, size * size * 2) });
            }
            finally
            {
                pin.Free();
            }
            made.Srv = new ShaderResourceView(device, made.Texture);
            volume = made;
            state = 2;
            Log.Info($"Light on the seabed: ready in {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception e)
        {
            state = 3;
            Log.Error(e, "The noise for the light on the seabed could not be made: the seabed stays without it for this session");
        }
    }

    public static void Bind(MyRenderContext rc, bool wanted)
    {
        Bound = wanted && Ready();
        if (Bound)
            rc.PixelShader.SetSrv(Slot, volume);
    }

    public static void Unbind(MyRenderContext rc)
    {
        Bound = false;
        rc.PixelShader.SetSrv(Slot, null);
    }
}
