using System.Runtime.CompilerServices;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;
using ArkSpine.Core.Playback;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using Buffer = SharpDX.Direct3D11.Buffer;
using MapFlags = SharpDX.Direct3D11.MapFlags;

namespace ArkSpine.Graphics;

/// <summary>One transparent swap chain per visible component. No CPU readback during playback.</summary>
public sealed class SpineSurface : IDisposable
{
    // Per-chain latency prevents the first actor to present on a shared device
    // from consuming the entire frame budget of every other actor in this view.
    private const SwapChainFlags ChainFlags = SwapChainFlags.FrameLatencyWaitAbleObject;
    private readonly GraphicsDevice _graphics;
    private readonly SwapChain1 _chain;
    private readonly List<ShaderResourceView> _textures = [];
    private RenderTargetView? _target;
    private PoseMesh? _cachedPose;
    private int _cachedRevision;
    private ShaderResourceView? _outgoing;
    private RenderTargetView? _outgoingTarget;
    private Buffer? _buffer;
    private int _capacity;
    private bool _disposed;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public nint NativePointer => _chain.NativePointer;
    public bool Software => _graphics.Software;

    public SpineSurface(TexturePixels texture, bool software = false) : this([texture], software) { }

    public unsafe SpineSurface(IReadOnlyList<TexturePixels> textures, bool software = false)
    {
        _graphics = GraphicsDevice.Acquire(software);
        try
        {
            var description = new SwapChainDescription1
            {
                Width = 1, Height = 1, BufferCount = 2, SwapEffect = SwapEffect.FlipSequential,
                Format = Format.B8G8R8A8_UNorm, Usage = Usage.RenderTargetOutput,
                SampleDescription = new SampleDescription(1, 0), AlphaMode = AlphaMode.Premultiplied,
                Scaling = Scaling.Stretch, Flags = ChainFlags
            };
            _chain = new SwapChain1(_graphics.Factory, _graphics.Device, ref description);
            using (var queue = _chain.QueryInterface<SwapChain2>()) queue.MaximumFrameLatency = 1;
            foreach (var texture in textures)
            {
                if ((long)texture.Width * texture.Height * 4 != texture.Rgba.Length)
                    throw new InvalidDataException("纹理像素数量不正确。");
                fixed (byte* bytes = texture.Rgba)
                {
                    using var source = new Texture2D(_graphics.Device, new Texture2DDescription
                    {
                        Width = texture.Width, Height = texture.Height, Format = Format.R8G8B8A8_UNorm,
                        ArraySize = 1, MipLevels = 1, SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Immutable, BindFlags = BindFlags.ShaderResource
                    }, new DataRectangle((nint)bytes, texture.Width * 4));
                    _textures.Add(new(_graphics.Device, source));
                }
            }
        }
        catch { Dispose(); throw; }
    }

    private void Resize(int width, int height)
    {
        if (_target != null && Width == width && Height == height) return;
        _graphics.Context.OutputMerger.ResetTargets();
        ReleaseOutgoing();
        _target?.Dispose();
        _target = null;
        _chain.ResizeBuffers(2, width, height, Format.Unknown, ChainFlags);
        using var frame = _chain.GetBackBuffer<Texture2D>(0);
        _target = new(_graphics.Device, frame);
        Width = width;
        Height = height;
    }

    public void Draw(PoseMesh mesh, double width, double height, double pixelScale = 1, bool present = true)
    {
        _graphics.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (width <= 0 || height <= 0) return;
        double ratio = Math.Min(pixelScale, 4096d / Math.Max(width, height));
        try
        {
            Resize(Math.Max(1, (int)Math.Round(width * ratio)), Math.Max(1, (int)Math.Round(height * ratio)));
            var context = _graphics.Context;
            context.Rasterizer.SetViewport(0, 0, Width, Height);
            if (mesh.Outgoing == null && _cachedPose != null) ReleaseOutgoing();
            if (mesh.Outgoing is { } prior && (prior != _cachedPose || prior.Revision != _cachedRevision))
                CacheOutgoing(prior);
            Paint(mesh, _target!);
            if (_outgoing != null)
            {
                // Interpolate complete premultiplied poses, not individual slots.
                // Fading each slot separately would expose hidden overlapping layers.
                Upload(FullScreen);
                _graphics.Crossfade(mesh.OutgoingOpacity);
                context.PixelShader.SetShaderResource(0, _outgoing);
                context.Draw(FullScreen.Length, 0);
                context.PixelShader.SetShaderResource(0, null);
            }
            context.OutputMerger.ResetTargets();
            if (present)
            {
                var result = _chain.TryPresent(0, PresentFlags.DoNotWait);
                if (result != SharpDX.DXGI.ResultCode.WasStillDrawing) result.CheckError();
            }
        }
        catch (SharpDXException) { _graphics.Invalidate(); throw; }
    }

    private void Paint(PoseMesh mesh, RenderTargetView target)
    {
        var context = _graphics.Context;
        context.OutputMerger.SetTargets(target);
        context.ClearRenderTargetView(target, new RawColor4(0, 0, 0, 0));
        if (mesh.Count == 0) return;
        Upload(mesh.Vertices);
        int page = -1;
        foreach (var range in mesh.Ranges)
        {
            if (page != range.Page) context.PixelShader.SetShaderResource(0, _textures[page = range.Page]);
            _graphics.Blend(range.Mode);
            context.Draw(range.Count, range.Start);
        }
        context.PixelShader.SetShaderResource(0, null);
    }

    private static readonly MeshVertex[] FullScreen =
    [
        new(new Vector2(-1, 1), new Vector2(0, 0), Vector4.One, Vector3.Zero),
        new(new Vector2(3, 1), new Vector2(2, 0), Vector4.One, Vector3.Zero),
        new(new Vector2(-1, -3), new Vector2(0, 2), Vector4.One, Vector3.Zero)
    ];

    private void CacheOutgoing(PoseMesh pose)
    {
        if (_outgoingTarget == null)
        {
            using var image = new Texture2D(_graphics.Device, new Texture2DDescription
            {
                Width = Width, Height = Height, Format = Format.B8G8R8A8_UNorm,
                ArraySize = 1, MipLevels = 1, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
            });
            _outgoingTarget = new RenderTargetView(_graphics.Device, image);
            _outgoing = new ShaderResourceView(_graphics.Device, image);
        }
        Paint(pose, _outgoingTarget);
        _graphics.Context.OutputMerger.ResetTargets();
        _cachedPose = pose;
        _cachedRevision = pose.Revision;
    }

    private void ReleaseOutgoing()
    {
        _outgoing?.Dispose();
        _outgoing = null;
        _outgoingTarget?.Dispose();
        _outgoingTarget = null;
        _cachedPose = null;
    }

    private unsafe void Upload(ReadOnlySpan<MeshVertex> vertices)
    {
        int stride = Unsafe.SizeOf<MeshVertex>();
        if (_capacity < vertices.Length)
        {
            int capacity = Math.Max(512, Math.Max(_capacity * 2, vertices.Length));
            var replacement = new Buffer(_graphics.Device, checked(capacity * stride),
                ResourceUsage.Dynamic, BindFlags.VertexBuffer, CpuAccessFlags.Write, ResourceOptionFlags.None, 0);
            _buffer?.Dispose();
            _buffer = replacement;
            _capacity = capacity;
        }
        var context = _graphics.Context;
        var mapped = context.MapSubresource(_buffer, 0, MapMode.WriteDiscard, MapFlags.None);
        try { vertices.CopyTo(new Span<MeshVertex>((void*)mapped.DataPointer, vertices.Length)); }
        finally { context.UnmapSubresource(_buffer, 0); }
        context.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_buffer, stride, 0));
    }

    /// <summary>For XAML thumbnail capture only. Call after Draw with present:false.</summary>
    public unsafe byte[] ReadBgra()
    {
        _graphics.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_target == null) throw new InvalidOperationException("请先绘制画面。");
        using var source = _chain.GetBackBuffer<Texture2D>(0);
        var description = source.Description;
        description.BindFlags = BindFlags.None;
        description.CpuAccessFlags = CpuAccessFlags.Read;
        description.Usage = ResourceUsage.Staging;
        description.OptionFlags = ResourceOptionFlags.None;
        using var copy = new Texture2D(_graphics.Device, description);
        var context = _graphics.Context;
        context.CopyResource(source, copy);
        var memory = context.MapSubresource(copy, 0, MapMode.Read, MapFlags.None);
        try
        {
            int stride = Width * 4;
            var pixels = new byte[stride * Height];
            for (int y = 0; y < Height; y++)
                new ReadOnlySpan<byte>((byte*)memory.DataPointer + y * memory.RowPitch, stride)
                    .CopyTo(pixels.AsSpan(y * stride));
            return pixels;
        }
        finally { context.UnmapSubresource(copy, 0); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _graphics.VerifyAccess();
        _disposed = true;
        ReleaseOutgoing();
        _target?.Dispose();
        _buffer?.Dispose();
        foreach (var texture in _textures) texture.Dispose();
        _chain?.Dispose();
        _graphics.Dispose();
    }
}
