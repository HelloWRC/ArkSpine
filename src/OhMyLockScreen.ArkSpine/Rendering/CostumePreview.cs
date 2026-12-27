using System.Diagnostics;
using ArkSpine.Core.Playback;
using Windows.UI.Xaml.Media.Imaging;

namespace OhMyLockScreen.ArkSpine.Rendering;

internal static class CostumePreview
{
    public static async Task<WriteableBitmap?> GetAsync(OperatorSettings owner, string key, CancellationToken token)
    {
        try
        {
            var model = owner.TryGetPrepared(key) ?? await Plugin.Assets.CachedModelAsync(key, token);
            if (model == null || token.IsCancellationRequested) return null;
            ISpinePlayer actor = global::ArkSpine.Core.Catalog.Costume.IsPortraitKey(key)
                ? new Portrait(model, new PortraitFrame()) : new Actor(model, BehaviorOptions.Default with { Mode = Behavior.Idle }) { ScalePercent = 100 };
            actor.PrepareThumbnail();
            actor.Update(0, 96, 96);
            return CompositionTarget.Capture(actor, 96, 96, 1);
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
