using ArkSpine.Core.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.ArkSpine.Rendering;
using OhMyLockScreen.Shared.Extensions.Registry;
using OhMyLockScreen.Shared.Extensions.Scene;
using Windows.Storage;

namespace OhMyLockScreen.ArkSpine;

public sealed class Plugin : PluginBase
{
    public const string Id = "dev.hellowrc.ArkSpine";

    // Desktop preview and UWP get separate configuration roots but share the app's data folders.
    private static readonly Lazy<AssetStore> Store = new(() =>
        new AssetStore(Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, Id, "v1")));
    internal static AssetStore Assets => Store.Value;

    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        services.AddSingleton<FrameRateService>();
        services.AddSettingsPage<ArkSpineSettingsPage>();
        services.AddComponent<OperatorComponent, OperatorSettingsControl>();
        services.AddComponent<PortraitComponent, PortraitSettingsControl>();
    }
}
