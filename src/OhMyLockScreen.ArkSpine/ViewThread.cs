using System.Runtime.ExceptionServices;
using Windows.UI.Core;

namespace OhMyLockScreen.ArkSpine;

internal static class ViewThread
{
    internal static void Cancel(ref CancellationTokenSource? pending)
    {
        var operation = Interlocked.Exchange(ref pending, null);
        // A worker can finish and dispose its own CTS just as the window is closing.
        try { operation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    // A hosted lock-screen window may lack a SynchronizationContext. Always return to
    // the view that owns the component, including when two views use the same scene.
    internal static async Task<bool> RunAsync(CoreDispatcher view, Action update)
    {
        if (view.HasThreadAccess)
        {
            update();
            return true;
        }

        ExceptionDispatchInfo? failure = null;
        bool ran = await view.TryRunAsync(CoreDispatcherPriority.Normal, () =>
        {
            try { update(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        failure?.Throw();
        return ran;
    }
}
