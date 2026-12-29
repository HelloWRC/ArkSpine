using System.Diagnostics;
using ArkSpine.Core.Playback;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media.Imaging;

namespace OhMyLockScreen.ArkSpine.Rendering;

internal static class CostumePreview
{
    public static async Task<WriteableBitmap?> GetAsync(OperatorSettings owner, string key, CancellationToken token)
    {
        try
        {
            var renderer = RenderThread.Current;
            var view = Window.Current.Dispatcher;
            var model = owner.TryGetPrepared(key) ?? await Plugin.Assets.CachedModelAsync(key, token);
            if (model == null || token.IsCancellationRequested) return null;
            var result = new TaskCompletionSource<Snapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            renderer.Post(() =>
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    ISpinePlayer actor = global::ArkSpine.Core.Catalog.Costume.IsPortraitKey(key)
                        ? new Portrait(model, new PortraitFrame())
                        : new Actor(model, BehaviorOptions.Default with { Mode = Behavior.Idle }) { ScalePercent = 100 };
                    result.SetResult(CompositionTarget.Capture(actor, 96, 96, 1));
                }
                catch (Exception error) { result.SetException(error); }
            });
            var snapshot = await result.Task.ConfigureAwait(false);
            WriteableBitmap? bitmap = null;
            await ViewThread.RunAsync(view, () =>
            {
                if (!token.IsCancellationRequested) bitmap = snapshot.ToBitmap();
            }).ConfigureAwait(false);
            return bitmap;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception ex)
        {
            // Keep the entry selectable so the standard load path can recover a corrupt cache.
            Debug.WriteLine(ex);
            return null;
        }
    }
}
