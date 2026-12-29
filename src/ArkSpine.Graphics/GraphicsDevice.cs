using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using BlendMode = Spine.BlendMode;
using Device = SharpDX.Direct3D11.Device;

namespace ArkSpine.Graphics;

/// <summary>One immediate context per rendering thread, shared by the components in that view.</summary>
internal sealed class GraphicsDevice : IDisposable
{
    [ThreadStatic] private static GraphicsDevice? _shared;
    private readonly Thread _owner = Thread.CurrentThread;
    private int _references;
    internal readonly Device Device;
    internal readonly Factory2 Factory;
    internal readonly DeviceContext Context;
    internal readonly bool Software;
    private readonly VertexShader _vertex;
    private readonly PixelShader _pixel;
    private readonly InputLayout _layout;
    private readonly SamplerState _sampler;
    private readonly RasterizerState _rasterizer;
    private readonly Dictionary<BlendMode, BlendState> _states = [];
    private readonly BlendState _crossfade;

    internal void VerifyAccess()
    {
        if (Thread.CurrentThread != _owner)
            throw new InvalidOperationException("请在创建渲染设备的线程上操作渲染表面。");
    }

    public static GraphicsDevice Acquire(bool software)
    {
        var instance = software ? new GraphicsDevice(true) : _shared ??= new GraphicsDevice(false);
        instance._references++;
        return instance;
    }

    private GraphicsDevice(bool software)
    {
        try
        {
            if (!software)
            {
                try { Device = new Device(DriverType.Hardware, DeviceCreationFlags.BgraSupport); }
                catch (SharpDXException) { software = true; }
            }
            Device ??= new Device(DriverType.Warp, DeviceCreationFlags.BgraSupport);
            Software = software;
            Context = Device.ImmediateContext;
            using var dxgi = Device.QueryInterface<SharpDX.DXGI.Device1>();
            // The context is shared, but presentation limits belong to each swap chain.
            using var adapter = dxgi.Adapter;
            Factory = adapter.GetParent<Factory2>();
            byte[] vs = Shader("Spine.vs");
            _vertex = new(Device, vs);
            _pixel = new(Device, Shader("Spine.ps"));
            _layout = new(Device, vs, [
                new InputElement("POSITION", 0, Format.R32G32_Float, 0, 0),
                new InputElement("TEXCOORD", 0, Format.R32G32_Float, 8, 0),
                new InputElement("COLOR", 0, Format.R32G32B32A32_Float, 16, 0),
                new InputElement("COLOR", 1, Format.R32G32B32_Float, 32, 0)
            ]);

            var sampler = SamplerStateDescription.Default();
            sampler.Filter = Filter.MinMagMipLinear;
            sampler.AddressU = sampler.AddressV = sampler.AddressW = TextureAddressMode.Clamp;
            _sampler = new(Device, sampler);
            var rasterizer = RasterizerStateDescription.Default();
            rasterizer.CullMode = CullMode.None;
            _rasterizer = new(Device, rasterizer);
            foreach (var mode in Enum.GetValues<BlendMode>())
            {
                var blend = BlendStateDescription.Default();
                ref var target = ref blend.RenderTarget[0];
                target.IsBlendEnabled = true;
                target.SourceBlend = mode == BlendMode.Multiply ? BlendOption.DestinationColor : BlendOption.One;
                target.DestinationBlend = mode switch
                {
                    BlendMode.Additive => BlendOption.One,
                    BlendMode.Screen => BlendOption.InverseSourceColor,
                    _ => BlendOption.InverseSourceAlpha
                };
                target.SourceAlphaBlend = BlendOption.One;
                target.DestinationAlphaBlend = BlendOption.InverseSourceAlpha;
                _states.Add(mode, new BlendState(Device, blend));
            }
            var fade = BlendStateDescription.Default();
            ref var layer = ref fade.RenderTarget[0];
            layer.IsBlendEnabled = true;
            layer.SourceBlend = layer.SourceAlphaBlend = BlendOption.BlendFactor;
            layer.DestinationBlend = layer.DestinationAlphaBlend = BlendOption.InverseBlendFactor;
            _crossfade = new BlendState(Device, fade);

            Context.InputAssembler.InputLayout = _layout;
            Context.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
            Context.VertexShader.Set(_vertex);
            Context.PixelShader.Set(_pixel);
            Context.PixelShader.SetSampler(0, _sampler);
            Context.Rasterizer.State = _rasterizer;
        }
        catch { Dispose(); throw; }
    }

    public void Blend(BlendMode mode) => Context.OutputMerger.SetBlendState(_states[mode]);

    public void Crossfade(float weight) => Context.OutputMerger.SetBlendState(_crossfade,
        new SharpDX.Mathematics.Interop.RawColor4(weight, weight, weight, weight));

    private static byte[] Shader(string name)
    {
        using var stream = typeof(GraphicsDevice).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"找不到着色器 {name}");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public void Invalidate()
    {
        if (ReferenceEquals(_shared, this)) _shared = null;
    }

    public void Dispose()
    {
        if (--_references > 0) return;
        Invalidate();
        Context?.ClearState();
        _crossfade?.Dispose();
        foreach (var state in _states.Values) state.Dispose();
        _rasterizer?.Dispose();
        _layout?.Dispose();
        _sampler?.Dispose();
        _vertex?.Dispose();
        _pixel?.Dispose();
        Factory?.Dispose();
        Context?.Dispose();
        Device?.Dispose();
    }
}
