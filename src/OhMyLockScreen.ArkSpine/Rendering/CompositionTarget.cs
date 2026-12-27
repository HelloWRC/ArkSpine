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

internal sealed class CompositionTarget : IDisposable
{
    private readonly SpineSurface _surface;
    private readonly CompositionSurfaceBrush _brush;
    private readonly SpriteVisual _visual;
    private bool _disposed;

    public CompositionTarget(FrameworkElement host, IReadOnlyList<TexturePixels> textures, bool software = false)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
        _surface = new(textures, software);
        try
        {
            _brush = compositor.CreateSurfaceBrush(SurfaceForSwapChain(compositor, _surface.NativePointer));
            _brush.Stretch = CompositionStretch.Fill;
            _visual = compositor.CreateSpriteVisual();
            _visual.Brush = _brush;
            _visual.RelativeSizeAdjustment = Vector2.One;
        }
        catch { Dispose(); throw; }
    }

    public void Attach(FrameworkElement host) => ElementCompositionPreview.SetElementChildVisual(host, _visual);
    public static void Detach(FrameworkElement host) => ElementCompositionPreview.SetElementChildVisual(host, null);

    public void Present(PoseMesh mesh, double width, double height, double scale) =>
        _surface.Draw(mesh, width, height, scale);

    public static WriteableBitmap Capture(ISpinePlayer actor, double width, double height, double scale)
    {
        // The host uses RenderTargetBitmap, which cannot reliably capture a detached DXGI surface.
        using var surface = new SpineSurface(actor.Model.Textures);
        surface.Draw(actor.Mesh, width, height, scale, present: false);
        var bitmap = new WriteableBitmap(surface.Width, surface.Height);
        using (var output = bitmap.PixelBuffer.AsStream()) output.Write(surface.ReadBgra());
        bitmap.Invalidate();
        return bitmap;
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
        if (_visual != null) _visual.Brush = null;
        if (_brush != null) _brush.Surface = null;
        _visual?.Dispose();
        _brush?.Dispose();
        _surface.Dispose();
    }
}
