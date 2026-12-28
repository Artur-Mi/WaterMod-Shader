using System;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRage.Render11.Resources;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>A half-float map that a compute shader writes and whose mip levels the GPU fills. The game's managers have no such kind.</summary>
internal sealed class MipMap : ISrvBindable, IUavBindable, IDisposable
{
    public readonly SharpDX.Direct3D11.Device Device = MyRender11.DeviceInstance;
    private readonly Texture2D texture;
    private readonly int width, height, layers;

    public MipMap(string name, int size, int layers) : this(name, size, size, layers, Format.R16G16B16A16_Float) { }

    public MipMap(string name, int width, int height, int layers, Format format)
    {
        Name = name;
        this.width = width;
        this.height = height;
        this.layers = layers;
        texture = new Texture2D(Device, new Texture2DDescription
        {
            Width = width, Height = height, ArraySize = layers, MipLevels = 0, Format = format,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, OptionFlags = ResourceOptionFlags.GenerateMipMaps,
            BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess | BindFlags.RenderTarget,
        });
        Srv = new ShaderResourceView(Device, texture);
        Uav = new UnorderedAccessView(Device, texture);
    }

    public ShaderResourceView Srv { get; }
    public UnorderedAccessView Uav { get; }
    public string Name { get; }
    public SharpDX.Direct3D11.Resource Resource => texture;
    public Vector3I Size3 => new Vector3I(width, height, layers);
    public Vector2I Size => new Vector2I(width, height);

    public void Dispose()
    {
        Uav.Dispose();
        Srv.Dispose();
        texture.Dispose();
    }
}
