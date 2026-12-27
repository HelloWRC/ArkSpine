using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Services.FeatureHost;
using Windows.UI.Xaml;

namespace OhMyLockScreen.ArkSpine;

/// <summary>Only applied when the scene editor creates a new component.</summary>
public sealed class OperatorDefaults : IComponentDefaultFeaturesProvider
{
    internal const double Height = 180;
    private const string LayoutId = "omls.features.layout.layout";

    public IEnumerable<FeatureInfo> CreateDefaultFeatures()
    {
        // LayoutFeatureSettings belongs to the host, not the SDK. Resolve the registered
        // public type so the editor can edit, save and restore its own layout feature.
        var type = IAppHost.TryGetService<FeatureRegistryService>()?.Find(LayoutId)?.ClientSettingsType;
        if (type == null) return [];
        var layout = new FeatureInfo { Id = LayoutId };
        var settings = layout.GetSettingsOrCreate(type);
        if (!Set("IsAutoWidth", true) || !Set("IsAutoHeight", false) ||
            !Set(nameof(FrameworkElement.Height), Height) ||
            !Set(nameof(FrameworkElement.VerticalAlignment), VerticalAlignment.Bottom) ||
            !Set(nameof(FrameworkElement.HorizontalAlignment), HorizontalAlignment.Stretch)) return [];
        return new[] { layout };

        bool Set<T>(string name, T value)
        {
            var property = type.GetProperty(name);
            if (property?.CanWrite != true || property.PropertyType != typeof(T)) return false;
            property.SetValue(settings, value);
            return true;
        }
    }
}
