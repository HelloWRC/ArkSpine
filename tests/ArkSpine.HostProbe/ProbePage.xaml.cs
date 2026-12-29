using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArkSpine.Checks;
using OhMyLockScreen.Controls;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using OhMyLockScreen.Core;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Core.Helpers.Serialization;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Services;
using OhMyLockScreen.Services.FeatureHost;
using OhMyLockScreen.Services.Features.Layout;
using OhMyLockScreen.Services.Plugins;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.FeatureHost;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Extensions.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Scene;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Resources.Core;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Automation.Provider;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using LoadingRing = Microsoft.UI.Xaml.Controls.ProgressRing;

namespace OhMyLockScreen;

public sealed partial class ProbePage : Page
{
    private const string Id = "dev.hellowrc.ArkSpine";
    private const BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string _root = ApplicationData.Current.LocalFolder.Path;

    public ProbePage() => InitializeComponent();

    private async void OnLoad(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoad;
        try
        {
            await Test();
            App.Log("PASS package, PRI, settings, drawer, animation, screenshot, scene export, cleanup");
        }
        catch (Exception ex) { App.Log("FAIL " + ex); }
        finally
        {
            Application.Current.Exit();
        }
    }

    private static void Require(bool check, string what)
    {
        if (!check) throw new InvalidOperationException(what);
        App.Log("OK " + what);
    }

    private static async Task Wait(Func<bool> ready, string label)
    {
        for (int i = 0; i < 100; i++)
        {
            if (ready()) return;
            await Task.Delay(80);
        }
        throw new TimeoutException(label);
    }

    private static T Get<T>(FrameworkElement element, string name) where T : FrameworkElement =>
        (T?)element.FindName(name) ?? throw new Exception($"Missing {element.GetType().Name}.{name}");

    private static object? Field(object obj, string name) => obj.GetType().GetField(name, NonPublic)!.GetValue(obj);
    private static object? Value(object obj, string name) => obj.GetType().GetProperty(name)!.GetValue(obj);
    private static void Invoke(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
    private static IEnumerable<T> Descendants<T>(DependencyObject element)
    {
        if (element is T value) yield return value;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            foreach (var item in Descendants<T>(VisualTreeHelper.GetChild(element, i))) yield return item;
    }

    private sealed class TestSceneHost : Grid, ISceneVideoHost
    {
        public OhMyLockScreen.VideoSurface.VideoPlaybackClock BackgroundVideoClock => throw new NotSupportedException();
        public bool IsBackgroundVideoActive => false;
        public bool IsVideoIdle => false;
        public bool IsDismissing { get; private set; }
        public bool SkipVideoPlayback { get; init; }
        public event EventHandler? BackgroundVideoStateChanged { add { } remove { } }
        public event EventHandler? VideoIdleChanged { add { } remove { } }
        public event EventHandler? DismissalStarted;
        public void ReportSoftwareRendering(object source, bool software) { }
        public void Dismiss()
        {
            IsDismissing = true;
            DismissalStarted?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task Test()
    {
        var catalog = new PluginCatalog(_root);
        using (var package = File.OpenRead(Path.Combine(Package.Current.InstalledLocation.Path, "ArkSpine.omls-plugin")))
            await catalog.StageInstallAsync(package, CancellationToken.None);
        catalog.PrepareStartup();
        var plugin = catalog.Plugins.Single();
        Require(plugin.Manifest.Id == Id && catalog.Errors.Count == 0, "isolated PluginCatalog");
        Seed();
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(SceneSettings).Assembly);
        AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly(typeof(App).Assembly);
        using var settings = new SettingsService(NullLogger<SettingsService>.Instance, Path.Combine(_root, "isolated.json"));
        using var scenes = new SceneService(settings, NullLogger<SceneService>.Instance, _root);
        var scene = new SceneSettings { Name = "ArkSpine fixture" };
        var folder = Directory.CreateDirectory(Path.Join(scenes.ScenesPath, scene.SceneId.ToString("N")));
        ConfigureFileHelper.SaveConfig(Path.Join(folder.FullName, "scene.json"), scene);
        scenes.Initialize();
        var storage = new SceneBlobStorageService(scenes);
        using var host = new HostBuilder().ConfigureServices((context, services) =>
        {
            services.AddLogging();
            services.AddFeature<LayoutFeature>();
            services.AddSingleton<IFeatureService, FeatureService>();
            services.AddSingleton<ISceneBlobStorageService>(storage);
            services.AddSingleton<IComponentsService, ComponentsService>();
            PluginLoader.Initialize(context, services, catalog.Plugins, catalog.ConfigsPath, false,
                (assembly, info) => PluginXamlResources.Register(info.Manifest.Id, info.DirectoryPath, assembly, NullLogger.Instance),
                assembly => PluginXamlResources.Unregister(assembly, NullLogger.Instance),
                AutoJsonPolymorphicRegistrationHelper.DiscoverAndRegisterForAssembly);
        }).Build();
        IAppHost.Host = host;
        if (!plugin.IsLoaded) throw new Exception(plugin.Error);
        var assembly = plugin.Instance!.GetType().Assembly;
        Require(AssemblyLoadContext.GetLoadContext(assembly) != AssemblyLoadContext.Default, "private plugin load context");
        var resources = ResourceManager.Current.AllResourceMaps[Id];
        foreach (string view in new[] { "OperatorSettingsControl", "OperatorComponent", "ModelDrawer", "ArkSpineSettingsPage" })
            Require(resources.ContainsKey($"Files/{assembly.GetName().Name}/{view}.xbf"), view + " XBF");

        PluginXamlResources.AttachToView(this);
        await CheckRateSettings(host);
        var registry = host.Services.GetRequiredService<ComponentRegistryService>();
        var registration = registry.Registered.Single(r => r.Id == Id + ".operator");
        Require(registry.Registered.Count == 2 && registry.Find(Id + ".portrait") != null, "separate portrait and operator registrations");
        var node = registration.CreateSettings();
        var layout = node.Features.Single(f => f.Id == "omls.features.layout.layout").GetSettings<LayoutFeatureSettings>();
        Require(layout is { Height: 180, IsAutoHeight: false, IsAutoWidth: true,
            HorizontalAlignment: HorizontalAlignment.Stretch, VerticalAlignment: VerticalAlignment.Bottom },
            "default layout: stretch, bottom, fixed 180 DIP");
        Require(!ReferenceEquals(registration.CreateSettings().Features.Single().Settings, layout),
            "per-instance default layout");
        var service = host.Services.GetRequiredService<IComponentsService>();
        var converter = new SceneBlobUriConverter(storage, scene.SceneId);
        var presenter = new ComponentPresenter { IsEditing = true, BlobUriConverter = converter, Settings = node };
        var stage = new TestSceneHost();
        stage.Children.Add(presenter);
        Live.Content = stage;
        var inspector = service.CreateSettingsControl(node)!;
        ((ISceneBlobContextTarget)inspector).BlobUriConverter = converter;
        Inspector.Content = inspector;
        await Wait(() => presenter.Content is ComponentBase { IsLoaded: true } && inspector.IsLoaded, "component + inspector");
        var component = (ComponentBase)presenter.Content;
        await Wait(() => component.ActualHeight == 180 && stage.ActualHeight > 180, "layout attached");
        CheckLayout(component, stage);
        Require(Get<Border>(component, "Placeholder").Visibility == Visibility.Visible, "editor placeholder");
        Require(RingOff(component), "no spinner before a model is chosen");
        await Task.Delay(400);
        await Screenshot(Card, "empty.png");
        var choose = Get<Button>(inspector, "Choose");
        Invoke(choose);
        await Wait(() => Drawer.DrawerContent is UserControl { IsLoaded: true }, "drawer opened");
        var drawer = (UserControl)Drawer.DrawerContent!;
        var rows = Get<ListView>(drawer, "Rows");
        await Wait(() => rows.Items.Count >= 4, "model index");
        await Task.Delay(450);
        await Screenshot(drawer, "drawer.png");
        var search = Get<TextBox>(drawer, "Search");
        search.Text = "orbit";
        await Wait(() => rows.Items.Count == 1, "filter alias");
        var group = rows.Items[0];
        drawer.GetType().GetMethod("ShowGroup", NonPublic)!.Invoke(drawer,
            [group.GetType().GetProperty("Group", NonPublic)!.GetValue(group)]);
        Require(rows.Items.Count == 2, "both outfits");
        await Wait(() => Value(rows.Items[1], "Preview") != null, "cached outfit thumbnail");
        Require(Value(rows.Items[0], "Preview") == null, "unselected, uncached thumbnail never downloaded");
        await Task.Delay(250);
        await Screenshot(drawer, "outfits.png");
        var row = rows.Items[1];
        void Apply() => drawer.GetType().GetMethod("Apply", NonPublic)!.Invoke(drawer,
            [row.GetType().GetProperty("Costume", NonPublic)!.GetValue(row)]);
        // Hold the fixture's cache lock so both fast and slow machines exercise the loading state.
        var store = plugin.Instance!.GetType().GetProperty("Assets", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var path = store.GetType().GetMethod("CachePath", NonPublic)!.Invoke(store, ["models", "001_orbit_blue#1"]);
        var gate = (SemaphoreSlim)store.GetType().GetMethod("Gate", NonPublic)!.Invoke(store, [path])!;
        await gate.WaitAsync();
        try
        {
            Apply();
            await CheckLoading(component);
            drawer.GetType().GetMethod("Cancel", NonPublic)!.Invoke(drawer, null);
            Require(RingOff(component) && Get<Border>(component, "Placeholder").Visibility == Visibility.Visible,
                "cancel stops ring and restores the empty state");
            Apply();
        }
        finally { gate.Release(); }
        await Wait(() => !Drawer.IsDrawerOpen && Value(node.Settings!, "Selection") != null, "apply costume");
        var choice = Value(node.Settings!, "Selection")!;
        Require((string?)Value(choice, "Key") == "001_orbit_blue#1", "specific outfit key");
        var surface = Get<FrameworkElement>(component, "SurfaceHost");
        bool Attached() => ElementCompositionPreview.GetElementChildVisual(surface) is SpriteVisual
            { Brush: CompositionSurfaceBrush { Surface: not null } };
        await Wait(Attached, "WUC surface");
        Require(await ((IComponentLoadState)component).LoadCompletion, "ready first frame");
        Require(RingOff(component), "first frame stops the ring");
        var slider = Get<Slider>(inspector, "OperatorScale");
        var originalActor = Field(component, "_actor")!;
        var hitSample = new System.Numerics.Vector2((float)surface.ActualWidth * .5f + 52, 90);
        bool HitAtSample()
        {
            lock (originalActor) return (bool)originalActor.GetType().GetMethod("HitTest")!.Invoke(originalActor, [hitSample])!;
        }
        Require(slider.Value == 50 && !HitAtSample(), "50% default scale and initial hit area");
        slider.Value = 90;
        await Wait(() => (double)Value(originalActor, "ScalePercent")! == 90 && HitAtSample(), "live scale and hit area");
        Require(ReferenceEquals(originalActor, Field(component, "_actor")) && component.ActualHeight == 180 &&
                layout.Height == 180 && (double)Value(node.Settings!, "ScalePercent")! == 90, "scale without reloading or resizing component");
        Invoke(Get<Button>(inspector, "ResetScale"));
        await Wait(() => slider.Value == 50 && !HitAtSample(), "reset scale");
        Require((double)Value(originalActor, "ScalePercent")! == 50, "scale reset");
        Get<Microsoft.UI.Xaml.Controls.Expander>(inspector, "VoiceSection").IsExpanded = true;
        await Task.Delay(600);
        Require(Get<Image>(inspector, "Avatar").Source != null, "selected costume thumbnail");
        await Screenshot(Card, "settings.png");
        Card.Width = 285;
        Card.RequestedTheme = ElementTheme.Light;
        await Task.Delay(350);
        await Screenshot(Card, "compact.png");
        Card.ClearValue(WidthProperty);
        Card.ClearValue(RequestedThemeProperty);
        Get<CheckBox>(inspector, "Automatic").IsChecked = false;
        await Wait(() => Get<ComboBox>(inspector, "FixedAction").Visibility == Visibility.Visible, "mode binding");
        Get<ComboBox>(inspector, "FixedAction").SelectedIndex = 2;
        await Wait(() => Value(node.Settings!, "FixedAction")?.ToString() == "Sit", "fixed choice");
        presenter.IsEditing = false;
        await Task.Delay(550);
        await Screenshot(Card, "fixed.png");
        var actor = Field(component, "_actor")!;
        Require(Value(actor, "CurrentClip")?.ToString() == "Sit_Loop", "live sit pose");
        slider.Value = 75;
        await Wait(() => (double)Value(actor, "ScalePercent")! == 75, "scale while seated");
        Require(Value(actor, "CurrentClip")?.ToString() == "Sit_Loop", "scale preserves current animation");
        component.GetType().GetMethod("ShowModes", NonPublic)!.Invoke(component,
            [actor, new Windows.Foundation.Point(surface.ActualWidth / 2, surface.ActualHeight / 2)]);
        await Wait(() => Field(component, "_menu") is MenuFlyout { IsOpen: true }, "context menu");
        var menu = (MenuFlyout)Field(component, "_menu")!;
        Require(menu.Items.OfType<ToggleMenuFlyoutItem>().Single(i => i.IsChecked).Text == "坐下" &&
                menu.Items.OfType<MenuFlyoutItem>().Any(i => i.Text.Contains("一次")), "context choices reflect loaded model");
        Require(menu.Items.OfType<ToggleMenuFlyoutItem>().Single(i => i.Text == "睡眠").IsEnabled,
            "sleep command available throughout the day");
        menu.Hide();
        await Task.Delay(300);
        var selector = Get<ComboBox>(inspector, "FixedAction");
        selector.SelectedIndex = 3;
        await Wait(() => Value(actor, "CurrentClip")?.ToString() == "Sit_End", "seated exit before sleep");
        Require(Value(actor, "Current")?.ToString() == "Sleep", "native exit runs before the requested sleep pose");
        await Wait(() => Value(actor, "CurrentClip")?.ToString() == "Sleep", "manual sleep from editor");
        Require(selector.SelectedItem?.ToString() == "睡眠", "fixed sleep has no night restriction");
        selector.SelectedIndex = 2;
        await Wait(() => Value(actor, "CurrentClip")?.ToString() == "Sit_Begin", "seated entrance after sleep");
        Require(Value(actor, "Current")?.ToString() == "Sit", "native entrance runs before returning to the seated loop");
        await Wait(() => Value(actor, "CurrentClip")?.ToString() == "Sit_Loop", "return to sit");
        layout.Height = 145;
        layout.Width = 278;
        layout.IsAutoWidth = false;
        // At 150% scaling a 145 DIP height falls halfway between physical pixels.
        bool Resized(FrameworkElement view) =>
            Math.Abs(view.ActualHeight - 145) * view.XamlRoot.RasterizationScale <= .501 &&
            Math.Abs(view.ActualWidth - 278) * view.XamlRoot.RasterizationScale <= .501;
        await Wait(() => Attached() && Resized(surface), "resize");
        Require(presenter.Height == 145 && presenter.Width == 278 && Resized(presenter),
            $"user layout overrides are honored ({surface.ActualWidth}x{surface.ActualHeight} DIP at {surface.XamlRoot.RasterizationScale:P0})");
        layout.Height = 180;
        layout.IsAutoWidth = true;
        await Wait(() => surface.ActualHeight == 180 && surface.ActualWidth > 278, "restore size");
        Live.Visibility = Visibility.Collapsed;
        await Wait(() => !Attached(), "hidden renderer disposed");
        Live.Visibility = Visibility.Visible;
        await Wait(Attached, "renderer restored");

        await VerifyRecordings(assembly, node.Settings!, scene.SceneId, converter);
        Invoke(Get<Button>(inspector, "Listen"));
        await Wait(() => Field(inspector, "_preview") != null, "preview player");
        await Task.Delay(1300);
        var player = Field(inspector, "_preview")!;
        Require(Field(player, "_player") == null && string.IsNullOrEmpty(Get<TextBlock>(inspector, "VoiceStatus").Text),
            "silent WAV playback and release");
        scene.Layers.Add(new LayerSettings { Kind = LayoutKind.Grid, Children = { node } });
        scenes.QueueSave(scene);
        using var stream = new MemoryStream();
        await scenes.ExportAsync(scene.SceneId, stream);
        stream.Position = 0;
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
        {
            Require(zip.Entries.Count(e => e.FullName.StartsWith("Blobs/", StringComparison.OrdinalIgnoreCase)) == 1,
                "only the opted-in recording was included");
            using var reader = new StreamReader(zip.GetEntry("scene.json")!.Open());
            Require(!reader.ReadToEnd().Contains("FrameRate", StringComparison.OrdinalIgnoreCase), "frame rates stay out of scene data");
        }
        stream.Position = 0;
        var imported = await scenes.ImportAsync(stream);
        var restored = imported.Layers.Single().Children.Single();
        Require(restored.Settings != null && Value(restored.Settings, "FixedAction")?.ToString() == "Sit",
            "OMLS serialization and import");
        Require(restored.Features.Single().Settings is LayoutFeatureSettings
            { Height: 180, IsAutoHeight: false, IsAutoWidth: true, VerticalAlignment: VerticalAlignment.Bottom },
            "layout survives scene export and import");
        Require((double)Value(restored.Settings!, "ScalePercent")! == 75, "scale survives scene export and import");
        stage.Dismiss();
        await Wait(() => !Attached(), "dismiss removed renderer");
        await CheckColdLoad(restored, gate);
        var thumbnails = new TestSceneHost { SkipVideoPlayback = true };
        var shot = new ComponentPresenter { IsEditing = false, Settings = restored,
            BlobUriConverter = new SceneBlobUriConverter(storage, imported.SceneId) };
        thumbnails.Children.Add(shot);
        Live.Content = thumbnails;
        await Wait(() => shot.Content is ComponentBase { IsLoaded: true } c && Get<Image>(c, "Thumbnail").Source != null, "XAML thumbnail");
        var restoredComponent = (ComponentBase)shot.Content;
        Require(await ((IComponentLoadState)restoredComponent).LoadCompletion &&
            Field(restoredComponent, "_surface") == null && Field(restoredComponent, "_voice") == null,
            "silent thumbnail without frame loop");
        await Task.Delay(300);
        await Screenshot(Preview, "thumbnail.png");
        Require(Value(Field(restoredComponent, "_actor")!, "CurrentClip")?.ToString() == "Sit_Loop",
            "saved thumbnail shows seated hold");
        Require((double)Value(Field(restoredComponent, "_actor")!, "ScalePercent")! == 75, "thumbnail uses saved scale");
        CheckLayout(restoredComponent, thumbnails);
        await TestFullScene(imported);
        await MeasureFrames(restored);
        await TestPortrait(service, registry.Find(Id + ".portrait")!.CreateSettings(), restored);
        Live.Content = Inspector.Content = null;
        await Wait(() => !component.IsLoaded && !restoredComponent.IsLoaded && !inspector.IsLoaded, "unload");
        IAppHost.Host = null;
    }

    private static bool RingOff(ComponentBase component) =>
        Get<LoadingRing>(component, "LoadingProgressRing") is { IsActive: false, Visibility: Visibility.Collapsed };

    private static async Task CheckLoading(ComponentBase component)
    {
        var ring = Get<LoadingRing>(component, "LoadingProgressRing");
        await Wait(() => ring.IsActive && ring.ActualWidth > 0 && ring.Visibility == Visibility.Visible, "visible loading ring");
        var offset = ring.TransformToVisual(component).TransformPoint(default);
        Require(ring.IsIndeterminate && !ring.IsHitTestVisible &&
            ring.ReadLocalValue(WidthProperty) == DependencyProperty.UnsetValue &&
            ring.ReadLocalValue(HeightProperty) == DependencyProperty.UnsetValue &&
            Math.Abs(2 * offset.X + ring.ActualWidth - component.ActualWidth) < 1 &&
            Math.Abs(2 * offset.Y + ring.ActualHeight - component.ActualHeight) < 1 &&
            Get<Border>(component, "Placeholder").Visibility == Visibility.Collapsed,
            $"centered default ProgressRing {ring.ActualWidth}x{ring.ActualHeight}, editor={component.IsEditing}");
    }

    private async Task CheckColdLoad(ComponentSettings restored, SemaphoreSlim gate)
    {
        var runtime = new ComponentPresenter { IsEditing = false, Settings = restored };
        ComponentBase component;
        await gate.WaitAsync();
        try
        {
            Live.Content = runtime;
            await Wait(() => runtime.Content is ComponentBase { IsLoaded: true }, "runtime load");
            component = (ComponentBase)runtime.Content;
            await CheckLoading(component);
            await Task.Delay(450);
            await Screenshot(component, "loading.png");
            Live.Visibility = Visibility.Collapsed;
            Require(RingOff(component), "pending ring stops when the component is hidden");
            Live.Visibility = Visibility.Visible;
            await CheckLoading(component);
        }
        finally { gate.Release(); }
        await Wait(() => Field(component, "_surface") != null, "cold first frame");
        Require(RingOff(component), "runtime loading ring ends on success");

        var broken = ConfigureFileHelper.CopyObject(restored);
        var selection = Value(broken.Settings!, "Selection")!;
        selection.GetType().GetProperty("Key")!.SetValue(selection, "invalid/key");
        var failed = new ComponentPresenter { IsEditing = true, Settings = broken };
        Live.Content = failed;
        await Wait(() => failed.Content is ComponentBase { IsLoaded: true } view &&
            Get<TextBlock>(view, "Status").Text.Contains("无法显示"), "model failure");
        Require(RingOff((ComponentBase)failed.Content), "failed model stops ring and shows editor error");
    }

    private static void CheckLayout(FrameworkElement component, FrameworkElement parent)
    {
        var offset = component.TransformToVisual(parent).TransformPoint(default);
        Require(Math.Abs(offset.Y + component.ActualHeight - parent.ActualHeight) < 1 &&
            Math.Abs(component.ActualHeight - 180) < 1 && Math.Abs(offset.X) < 1 &&
            Math.Abs(component.ActualWidth - parent.ActualWidth) < 1,
            $"layout at ({offset.X},{offset.Y}) {component.ActualWidth}x{component.ActualHeight} in {parent.ActualWidth}x{parent.ActualHeight}");
    }

    private static void CheckOverlap(ComponentBase back, ComponentBase front)
    {
        var stage = Get<Grid>(back, "Stage");
        var hit = front.GetType().GetMethod("HitOperator", NonPublic)!;
        object? Target(double offset)
        {
            var point = new Windows.Foundation.Point(stage.ActualWidth / 2 + offset, 130);
            var hostPoint = stage.TransformToVisual(null).TransformPoint(point);
            return hit.Invoke(front, [hostPoint, null]);
        }

        Require(ReferenceEquals(Target(0), front), "overlapping visible pixels select only the front operator");
        var transform = front.RenderTransform;
        try
        {
            front.RenderTransform = new TranslateTransform { X = 110 };
            Require(ReferenceEquals(Target(0), back), "transparent front stage passes the hit to the rear operator");
            Require(ReferenceEquals(Target(110), front), "translated operator uses local hit coordinates");
            Require(Target(-110) == null, "empty space across both layers remains available to the host");
        }
        finally { front.RenderTransform = transform; }
    }

    private async Task TestFullScene(SceneSettings imported)
    {
        var original = imported.Layers[0].Children[0];
        var second = ConfigureFileHelper.CopyObject(original);
        second.NodeId = Guid.NewGuid();
        imported.Layers.Add(new LayerSettings { Kind = LayoutKind.Grid, Children = { second } });
        var presenter = new ScenePresenter { Scene = imported, IsEditing = false };
        Live.Content = presenter;
        await Wait(() => Descendants<ComponentBase>(presenter).Count() == 2, "ScenePresenter with multiple components");
        var components = Descendants<ComponentBase>(presenter).ToArray();
        await Wait(() => components.All(c => Field(c, "_surface") != null), "two live composition surfaces");
        CheckLayout(components[0], presenter);
        CheckOverlap(components[0], components[1]);
        var a = Field(components[0], "_actor")!;
        var b = Field(components[1], "_actor")!;
        original.Settings!.GetType().GetProperty("ScalePercent")!.SetValue(original.Settings, 60d);
        await Wait(() => (double)Value(a, "ScalePercent")! == 60, "isolated instance scale");
        Require((double)Value(b, "ScalePercent")! == 75, "changing one instance leaves its sibling unchanged");
        var mode = Value(a, "Mode")!.GetType();
        lock (a) a.GetType().GetMethod("SetMode")!.Invoke(a, [Enum.Parse(mode, "Walk")]);
        Require(Value(a, "Mode")!.ToString() == "Walk" && Value(b, "Mode")!.ToString() == "Sit",
            "independent right-click overrides");
        await Wait(() => (float)Value(a, "Center")! > .505f, "walking on the full-width stage");
        var start = new System.Numerics.Vector2((float)components[0].ActualWidth / 2, 80);
        lock (a)
        {
            a.GetType().GetMethod("BeginDrag")!.Invoke(a, [start]);
            a.GetType().GetMethod("MoveDrag")!.Invoke(a, [start - new System.Numerics.Vector2(80, 40)]);
        }
        await Task.Delay(160);
        components[0].GetType().GetMethod("ReleaseGrip", NonPublic)!.Invoke(components[0], [true]);
        Require((bool)Value(a, "IsLanding")! && !(bool)Value(b, "IsLanding")!, "release starts an independent landing");
        await Wait(() => !(bool)Value(a, "IsLanding")!, "spring settles on render thread");
        var settled = (float)Value(a, "Center")!;
        await Wait(() => Math.Abs((float)Value(a, "Center")! - settled) > .004f, "walking resumes after landing");
        Require(Value(a, "Current")!.ToString() == "Walk", "resume walking after spring landing");

        var context = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            components[0].GetType().GetMethod("Reload", NonPublic)!.Invoke(components[0], null);
        }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
        Require(await ((IComponentLoadState)components[0]).LoadCompletion.WaitAsync(TimeSpan.FromSeconds(4)),
            "load without a synchronization context");
        Require(Value(Field(components[0], "_actor")!, "Mode")!.ToString() == "Sit", "restored mode");

        bool dismissed = false;
        var controller = new LockScreenDismissalController(Live, presenter,
            onCompleteDismissalAsync: () => { dismissed = true; return Task.CompletedTask; });
        controller.Attach(Dispatcher);
        var worker = (Thread)Field(Field(Field(components[0], "_surface")!, "_renderer")!, "_thread")!;
        controller.RequestDismissal();
        await Wait(() => dismissed, "host dismissal animation");
        Require(components.All(c => Field(c, "_surface") == null && Field(c, "_actor") == null),
            "host dismissal removes both swap chains and clocks");
        await Wait(() => !worker.IsAlive, "render thread exit");
        Require(!worker.IsAlive, "render thread exits after the last surface is released");
    }

    private static async Task VerifyRecordings(Assembly plugin, object options, Guid id, SceneBlobUriConverter converter)
    {
        var audio = plugin.GetType("OhMyLockScreen.ArkSpine.Audio.VoicePlayer", true)!;
        var file = await ApplicationData.Current.TemporaryFolder.CreateFileAsync("silence.wav", CreationCollisionOption.ReplaceExisting);
        using (var data = await file.OpenStreamForWriteAsync())
        using (var writer = new BinaryWriter(data))
        {
            writer.Write("RIFF"u8); writer.Write(1636); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(8000);
            writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(1600); writer.Write(new byte[1600]);
        }
        foreach (bool embed in new[] { false, true })
        {
            var task = (Task)audio.GetMethod("ImportAsync")!.Invoke(null,
                [file, "001_orbit_blue#1", embed ? "JP" : "CN", embed, id, CancellationToken.None])!;
            await task;
            var recording = Value(task, "Result");
            string? path = (string?)audio.GetMethod("Resolve")!.Invoke(null, [recording, converter]);
            Require(File.Exists(path), "recording, inScene=" + embed);
            options.GetType().GetProperty("Language")!.SetValue(options, embed ? "JP" : "CN");
            options.GetType().GetMethod("SetRecording", NonPublic)!.Invoke(options, [recording]);
        }
    }

    private static async Task Screenshot(FrameworkElement element, string name)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var pixels = await bitmap.GetPixelsAsync();
        var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
        using var output = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
        await encoder.FlushAsync();
    }

    // This package has no network capability. All data below is original and confined to probe storage.
    private static void Seed()
    {
        var cache = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, Id, "v1");
        Directory.CreateDirectory(Path.Combine(cache, "models"));
        SeedStressModel(cache);
        var items = new Dictionary<string, object>();
        string[] names = ["小轨", "薄荷", "星屿", "苏木", "遥光", "拾月", "风铃", "晴空", "白露", "水蓝", "启明"];
        string[] aliases = ["Orbit", "Mint", "Island", "Wood", "Glow", "Luna", "Chime", "Sky", "Dew", "Aqua", "Dawn"];
        for (int i = 0; i < names.Length; i++)
        for (int j = 0; j < (i % 3 == 0 ? 2 : 1); j++)
        {
            string key = $"{i+1:000}_{aliases[i].ToLowerInvariant()}" + (j == 0 ? "" : "_blue#1");
            items.Add(key, new
            {
                name = names[i], appellation = aliases[i], type = "Operator",
                style = j == 0 ? "BuildingDefault" : "BuildingSkin", skinGroupName = "晴空漫游",
                sortTags = new[] { $"Rarity_{6 - i / 3}" },
                assetList = new Dictionary<string, string> { [".atlas"]="rig.atlas", [".skel"]="rig.skel", [".png"]="rig.png" }
            });
            if (i != 0 || j == 0) continue;
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            using var zip = ZipFile.Open(Path.Combine(cache, "models", hash + ".data"), ZipArchiveMode.Create);
            foreach (var (name, payload) in new[] { ("atlas", TestRig.Atlas), ("rig", TestRig.Json), ("image", TestRig.Png) })
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(payload);
            }
        }
        const string portrait = "dyn_illust_001_orbit";
        items.Add(portrait, new
        {
            name = "小轨", appellation = "Orbit", type = "DynIllust", skinGroupId = "DEFAULT",
            assetList = new Dictionary<string, object> { [".atlas"]="rig.atlas", [".skel"]="rig", [".png"]=new[] { "rig.png", "sky.png" } }
        });
        string target = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(portrait)));
        using (var zip = ZipFile.Open(Path.Combine(cache, "models", target + ".data"), ZipArchiveMode.Create))
        {
            foreach (var (name, bytes) in new[] { ("atlas", TestRig.LayeredAtlas), ("rig", TestRig.LayeredJson),
                ("rig.png", TestRig.Png), ("sky.png", TestRig.Hills()) })
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(bytes);
            }
        }
        File.WriteAllText(Path.Join(cache, "models.json"), JsonSerializer.Serialize(new { data = items }));
    }
}
