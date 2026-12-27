using WinRT;

namespace OhMyLockScreen.ArkSpine.Rendering;

/// <summary>
/// Bind to the owning window's composition clock. CsWinRT can merge the static
/// Rendering event across UI threads, leaving a secondary display on the first view's clock.
/// </summary>
internal sealed unsafe class ViewRendering : IDisposable
{
    private readonly IObjectReference _source;
    private readonly EventRegistrationToken _token;
    private bool _disposed;

    public ViewRendering(EventHandler<object> draw)
    {
        // Windows.UI.Xaml.Media.ICompositionTargetStatics, windows.ui.xaml.media.h.
        _source = ActivationFactory.Get("Windows.UI.Xaml.Media.CompositionTarget",
            new Guid("2b1af03d-1ed2-4b59-bd00-7594ee92832b"));
        try
        {
            using var callback = ABI.System.EventHandler<object>.CreateMarshaler(draw);
            nint self = _source.ThisPtr;
            var add = (delegate* unmanaged[Stdcall]<nint, nint, EventRegistrationToken*, int>)(*(nint**)self)[6];
            EventRegistrationToken token;
            ExceptionHelpers.ThrowExceptionForHR(add(self, callback.ThisPtr, &token));
            _token = token;
        }
        catch
        {
            _source.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            nint self = _source.ThisPtr;
            var remove = (delegate* unmanaged[Stdcall]<nint, EventRegistrationToken, int>)(*(nint**)self)[7];
            ExceptionHelpers.ThrowExceptionForHR(remove(self, _token));
        }
        finally { _source.Dispose(); }
    }
}
