using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using ArkSpine.Core.Playback;
using ArkSpine.Graphics;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Media.Imaging;
using WinRT;

namespace OhMyLockScreen.ArkSpine.Rendering;

internal sealed record Snapshot(int Width, int Height, byte[] Pixels)
{
    public WriteableBitmap ToBitmap()
    {
        var bitmap = new WriteableBitmap(Width, Height);
        using (var output = bitmap.PixelBuffer.AsStream()) output.Write(Pixels);
        bitmap.Invalidate();
        return bitmap;
    }
}

internal sealed class CompositionTarget : IDisposable
{
    private readonly RenderThread _renderer = RenderThread.Current;
    private readonly ISpinePlayer _actor;
    private readonly Action<CompositionTarget, Exception> _failed;
    private readonly Action _render;
    private readonly object _gate = new();
    private readonly record struct Frame(float Elapsed, double Width, double Height, double Scale);
    private Frame _next;
    private bool _queued;
    private bool _faulted;
    private volatile bool _disposed;
    private SpineSurface? _surface;
    private CompositionSurfaceBrush? _brush;
    private SpriteVisual? _visual;

    public CompositionTarget(ISpinePlayer actor, Action<CompositionTarget, Exception> failed)
    {
        _actor = actor;
        _failed = failed;
        _render = Render;
        _renderer.Retain();
    }

    public void Start(double width, double height, double scale, bool software, bool capture,
        Action<CompositionTarget, Snapshot?> ready)
    {
        _renderer.Post(() =>
        {
            if (_disposed) return;
            try
            {
                if (capture)
                {
                    ready(this, Capture(_actor, width, height, scale));
                    return;
                }
                _surface = new SpineSurface(_actor.Model.Textures, software);
                Draw(0, width, height, scale);
                ready(this, null);
            }
            catch (Exception error) { _failed(this, error); }
        });
    }

    // Called on the view only after the first present. No D3D work on this thread.
    public void Attach(FrameworkElement host)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        _brush = compositor.CreateSurfaceBrush(SurfaceForSwapChain(compositor, _surface!.NativePointer));
        _brush.Stretch = CompositionStretch.Fill;
        _visual = compositor.CreateSpriteVisual();
        _visual.Brush = _brush;
        _visual.RelativeSizeAdjustment = Vector2.One;
        ElementCompositionPreview.SetElementChildVisual(host, _visual);
    }

    public static void Detach(FrameworkElement host) => ElementCompositionPreview.SetElementChildVisual(host, null);

    // One pending frame per component. Preserve elapsed time but use the newest layout.
    public void RequestFrame(float elapsed, double width, double height, double scale)
    {
        lock (_gate)
        {
            _next = new(_next.Elapsed + elapsed, width, height, scale);
            if (_queued) return;
            _queued = true;
        }
        _renderer.Post(_render);
    }

    private void Render()
    {
        if (_disposed || _faulted) return;
        Frame frame;
        lock (_gate)
        {
            frame = _next;
            _next = default;
            _queued = false;
        }
        try { Draw(frame.Elapsed, frame.Width, frame.Height, frame.Scale); }
        catch (Exception error)
        {
            _faulted = true;
            _failed(this, error);
        }
    }

    private void Draw(float elapsed, double width, double height, double scale)
    {
        // Only Update writes the mesh. Input and hit testing share the actor lock,
        // but never wait for buffer allocation, GPU upload or presentation.
        lock (_actor) _actor.Update(elapsed, (float)width, (float)height);
        if (!_disposed) _surface!.Draw(_actor.Mesh, width, height, scale);
    }

    // RenderTargetBitmap cannot reliably capture a detached DXGI surface.
    internal static Snapshot Capture(ISpinePlayer actor, double width, double height, double scale)
    {
        using var surface = new SpineSurface(actor.Model.Textures);
        lock (actor)
        {
            actor.PrepareThumbnail();
            actor.Update(0, (float)width, (float)height);
        }
        surface.Draw(actor.Mesh, width, height, scale, present: false);
        return new(surface.Width, surface.Height, surface.ReadBgra());
    }

    private static unsafe ICompositionSurface SurfaceForSwapChain(Compositor compositor, nint swapChain)
    {
        // ICompositorInterop::CreateCompositionSurfaceForSwapChain (windows.ui.composition.interop.h).
        var iid = new Guid("25297D5C-3AD4-4C9C-B5CF-E36A38512330");
        using var access = ((IWinRTObject)compositor).NativeObject.As<WinRT.Interop.IUnknownVftbl>(iid);
        nint self = access.ThisPtr, surface = 0;
        var attach = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(nint**)self)[4];
        Marshal.ThrowExceptionForHR(attach(self, swapChain, &surface));
        try { return MarshalInterface<ICompositionSurface>.FromAbi(surface); }
        finally { Marshal.Release(surface); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_visual != null) _visual.Brush = null;
            if (_brush != null) _brush.Surface = null;
            _visual?.Dispose();
            _brush?.Dispose();
        }
        finally
        {
            // FIFO ensures the last draw has returned before releasing the context.
            _renderer.Post(() => _surface?.Dispose());
            _renderer.Release();
        }
    }
}
