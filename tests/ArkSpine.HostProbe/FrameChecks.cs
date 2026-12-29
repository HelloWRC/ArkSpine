using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArkSpine.Checks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Registry;
using Windows.System.Power;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen;

public sealed partial class ProbePage
{
    private const string StressKey = "probe_motion_stress";
    private object _rates = null!;

    private void ChangeSupply(PowerSupplyStatus status) =>
        _rates.GetType().GetMethod("UpdateSupply", NonPublic)!.Invoke(_rates, [status]);

    private async Task CheckRateSettings(IHost host)
    {
        var settings = host.Services.GetRequiredService<SettingsPageRegistry>().Find(Id + ".settingsPage");
        Require(settings?.Info.Name == "ArkSpine", "registered global ArkSpine settings page");
        var surface = (Grid)((DataTemplate)Resources["SettingsSurface"]).LoadContent();
        var title = (Grid)surface.Children[0];
        var frame = (Frame)surface.Children[1];
        surface.Width = 2240;
        surface.Height = 320;
        surface.RequestedTheme = ElementTheme.Dark;
        Live.Content = surface;
        Require(frame.Navigate(settings!.PageType), "settings page navigation through the UWP Frame");
        await Wait(() => frame.Content is Page { IsLoaded: true }, "global rate settings");
        var page = (Page)frame.Content;
        var ac = Get<ComboBox>(page, "PluggedIn");
        var battery = Get<ComboBox>(page, "OnBattery");
        var cards = Descendants<CommunityToolkit.WinUI.Controls.SettingsCard>(page).ToArray();
        var panel = (StackPanel)cards[0].Parent;
        // Simulate the host's window-dependent margins inside the fixed-size test surface.
        panel.Margin = new Thickness(56, 12, 56, 16);
        void CheckAlignment()
        {
            double Left(FrameworkElement item) => item.TransformToVisual(surface).TransformPoint(default).X;
            Require(cards.Length == 2 && cards.All(card => Math.Abs(Left(card) - Left(title)) < 1 &&
                    Math.Abs(card.ActualWidth - title.ActualWidth) < 1),
                $"settings aligned at {surface.ActualWidth} DIP: title x={Left(title)}, cards x={Left(cards[0])}");
        }
        _rates = Field(page, "_service")!;
        Require(ac.SelectedIndex == 2 && battery.SelectedIndex == 0 &&
                ac.Items.Count == 3 && battery.Items.Count == 3, "power defaults: native refresh / 30 FPS");
        ChangeSupply(PowerSupplyStatus.NotPresent);
        Require(Value(_rates, "Active")!.ToString() == "Fps30", "battery selects 30 FPS");
        ChangeSupply(PowerSupplyStatus.Inadequate);
        Require(Value(_rates, "Active")!.ToString() == "Display", "connected but discharging uses AC preference");
        await Task.Delay(400);
        await Screenshot(surface, "frame-rates.png");
        CheckAlignment();
        surface.Width = 320;
        surface.Height = 370;
        title.Margin = new Thickness(16, 24, 16, 0);
        panel.ClearValue(MarginProperty);
        surface.RequestedTheme = ElementTheme.Light;
        await Task.Delay(350);
        await Screenshot(surface, "frame-rates-compact.png");
        CheckAlignment();
        ac.SelectedIndex = 1;
        battery.SelectedIndex = 2;
        Require(Value(_rates, "Active")!.ToString() == "Fps60", "60 FPS choice takes effect immediately");
        ChangeSupply(PowerSupplyStatus.NotPresent);
        Require(Value(_rates, "Active")!.ToString() == "Display", "independent battery setting");
        using (var reloaded = (IDisposable)Activator.CreateInstance(_rates.GetType())!)
        {
            var preferences = Value(reloaded, "Rates")!;
            Require(Value(preferences, "PluggedIn")!.ToString() == "Fps60" &&
                    Value(preferences, "OnBattery")!.ToString() == "Display", "both global rates survive service recreation");
        }
        ac.SelectedIndex = 2;
        battery.SelectedIndex = 0;
        ChangeSupply(PowerSupplyStatus.Adequate);
        Live.Content = null;
    }

    // Synthetic rig with 537 bones, 350 slots and 3041 timelines. Only the test toy is visible.
    private static void SeedStressModel(string cache)
    {
        var bones = new List<object> { new { name = "root" } };
        for (int i = 1; i <= 536; i++) bones.Add(new { name = $"part{i}", parent = "root" });
        var slots = new List<object>();
        var attachments = new Dictionary<string, object>();
        var slotKeys = new Dictionary<string, object>();
        var boneKeys = new Dictionary<string, object>();
        var deformKeys = new Dictionary<string, object>();
        for (int i = 0; i < 537; i++)
        {
            string name = i == 0 ? "root" : $"part{i}";
            var move = i == 0 ? 2 : i % 3;
            boneKeys[name] = new
            {
                translate = new[] { new { time = 0, y = 0 }, new { time = 1, y = move }, new { time = 2, y = 0 } },
                rotate = new[] { new { time = 0, angle = 0 }, new { time = 2, angle = 1 } },
                scale = new[] { new { time = 0, x = 1, y = 1 } },
                shear = new[] { new { time = 0, x = 0, y = 0 } }
            };
        }
        for (int i = 0; i < 350; i++)
        {
            var slot = $"s{i}";
            slots.Add(new { name = slot, bone = i == 0 ? "root" : $"part{i}", attachment = "tile" });
            object tile = i == 0 ? new { width = 100, height = 100, y = 50 } : new
            {
                type = "mesh", width = 10, height = 10,
                uvs = new[] { 0, 1, 0, 0, 1, 0, 1, 1, .5, .5 },
                vertices = new[] { -5, 38, -5, 48, 5, 48, 5, 38, 0, 43 },
                triangles = new[] { 0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4 }, hull = 4
            };
            attachments[slot] = new { tile };
            slotKeys[slot] = new
            {
                attachment = new[] { new { time = 0, name = "tile" } },
                color = new[] { new { time = 0, color = i == 0 ? "ffffffff" : "ffffff04" } }
            };
            if (i is > 0 and <= 193) deformKeys[slot] = new { tile = new[] { new { time = 0, vertices = new[] { 1, 0 } } } };
        }
        var motion = new { bones = boneKeys, slots = slotKeys, deform = new { @default = deformKeys } };
        var flipped = new Dictionary<string, object>(boneKeys)
        {
            ["root"] = new
            {
                translate = new[] { new { time = 0, y = 0 }, new { time = 2, y = 1 } },
                rotate = new[] { new { time = 0, angle = 14 } },
                scale = new[] { new { time = 0, x = -1, y = 1 } },
                shear = new[] { new { time = 0, x = 0, y = 0 } }
            }
        };
        var sleep = new { bones = flipped, slots = slotKeys, deform = new { @default = deformKeys } };
        var data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            skeleton = new { hash = "probe", spine = "3.8.99" }, bones, slots,
            skins = new[] { new { name = "default", attachments } },
            animations = new { Idle = motion, Special = motion, Sleep = sleep }
        });
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(StressKey)));
        using var zip = ZipFile.Open(Path.Combine(cache, "models", hash + ".data"), ZipArchiveMode.Create);
        foreach (var (name, payload) in new[] { ("atlas", TestRig.Atlas), ("rig", data), ("image", TestRig.Png) })
        {
            using var entry = zip.CreateEntry(name).Open();
            entry.Write(payload);
        }
    }

    private async Task CheckRenderThread(ComponentBase component)
    {
        var target = Field(component, "_surface")!;
        var renderer = Field(target, "_renderer")!;
        var entered = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action block = () =>
        {
            entered.SetResult(Thread.CurrentThread);
            resume.Task.Wait(TimeSpan.FromSeconds(3));
        };
        try
        {
            renderer.GetType().GetMethod("Post", NonPublic)!.Invoke(renderer, [block]);
            var worker = await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Require(worker != Thread.CurrentThread && worker.IsBackground && worker.Name == "ArkSpine.Render",
                "dedicated background render thread");
            var device = Field(Field(target, "_surface")!, "_graphics")!;
            Require(Field(device, "_owner") == worker, "render thread owns the D3D immediate context");
            await Task.Delay(200);
            var jobs = (Queue<Action>)Field(renderer, "_jobs")!;
            lock (jobs)
                Require(jobs.Count == 1 && jobs.Peek() == (Action)Field(target, "_render")!,
                    "UI keeps ticking while the renderer is busy, with only one pending frame");
            Live.Visibility = Visibility.Collapsed;
            Require(Field(component, "_surface") == null, "detach without waiting for a blocked draw");
            Live.Visibility = Visibility.Visible;
            Live.Visibility = Visibility.Collapsed;
            Live.Visibility = Visibility.Visible;
        }
        finally { resume.TrySetResult(); }
        await Wait(() => Field(component, "_surface") != null, "resume after queued frames were discarded");
        Require(Field(component, "_surface") != target && Field(component, "_starting") == null,
            "rapid visibility changes replace the old swap chain");
    }

    private async Task MeasureFrames(ComponentSettings node)
    {
        var measured = ConfigureFileHelper.CopyObject(node);
        var choice = Value(measured.Settings!, "Selection")!;
        choice.GetType().GetProperty("Key")!.SetValue(choice, StressKey);
        var action = measured.Settings!.GetType().GetProperty("FixedAction")!;
        action.SetValue(measured.Settings, Enum.Parse(action.PropertyType, "Special"));
        var stack = new StackPanel();
        Live.Content = stack;
        async Task<ComponentBase> AddComponent()
        {
            var settings = ConfigureFileHelper.CopyObject(measured);
            settings.NodeId = Guid.NewGuid();
            var presenter = new ComponentPresenter { Settings = settings, IsEditing = false };
            stack.Children.Add(presenter);
            await Wait(() => presenter.Content is ComponentBase { IsLoaded: true } c && Field(c, "_surface") != null,
                "load synthetic stress model");
            return (ComponentBase)presenter.Content;
        }
        var first = await AddComponent();
        ChangeSupply(PowerSupplyStatus.Adequate);
        await CheckRenderThread(first);
        var single = await MonitorFrameRates("display-single", 0, first);
        ChangeSupply(PowerSupplyStatus.NotPresent);
        var battery = await MonitorFrameRates("battery-30", 30, first);
        ChangeSupply(PowerSupplyStatus.Adequate);
        var rate = Value(_rates, "Active")!.GetType();
        var set = _rates.GetType().GetMethod("SetRate")!;
        set.Invoke(_rates, [true, Enum.Parse(rate, "Fps60")]);
        var fixed60 = await MonitorFrameRates("plugged-60", 60, first);
        Require(Math.Abs(battery[0] - Math.Min(30, single[0])) < 3 &&
                Math.Abs(fixed60[0] - Math.Min(60, single[0])) < 4, "live supply and preference changes on one surface");
        set.Invoke(_rates, [true, Enum.Parse(rate, "Display")]);
        var second = await AddComponent();
        var pair = await MonitorFrameRates("pair", 0, first, second);
        var third = await AddComponent();
        var renderer = Field(Field(first, "_surface")!, "_renderer")!;
        Require(new[] { second, third }.All(c => Field(Field(c, "_surface")!, "_renderer") == renderer),
            "three surfaces share the view's render thread");
        var triple = await MonitorFrameRates("triple", 0, first, second, third);
        Require(single[0] > 0 && pair.Min() >= single[0] * .75 && pair.Min() >= pair.Max() * .8,
            "both animated surfaces retain independent presentation budgets");
        Require(triple.Min() >= single[0] * .75 && triple.Min() >= triple.Max() * .8,
            "three animated surfaces can present without starving each other");
        await MeasureTransitions(single[0], first, second, third);
        ChangeSupply(PowerSupplyStatus.NotPresent);
        var lowPower = await MonitorFrameRates("battery-triple", 30, first, second, third);
        Require(lowPower.All(fps => Math.Abs(fps - Math.Min(30, single[0])) < 3),
            "global battery policy applies to all three existing actors");
        _rates.GetType().GetMethod("Refresh")!.Invoke(_rates, null);
        Live.Content = null;
    }

    private static async Task MeasureTransitions(double baseline, params ComponentBase[] components)
    {
        var actors = components.Select(c => Field(c, "_actor")!).ToArray();
        var setMode = actors[0].GetType().GetMethod("SetMode")!;
        var type = Value(actors[0], "Mode")!.GetType();
        var cycle = new[] { "Idle", "Sleep", "Special" }.Select(name => Enum.Parse(type, name)).ToArray();
        var monitor = MonitorFrameRates("transition-triple", 0, components);
        int reflections = 0;
        for (int i = 0; i < 9; ++i)
        {
            foreach (var actor in actors)
                lock (actor) setMode.Invoke(actor, [cycle[i % cycle.Length]]);
            await Task.Delay(100);
            if (actors.All(actor => { lock (actor) return Value(Value(actor, "Mesh")!, "Outgoing") != null; })) reflections++;
            await Task.Delay(280);
        }
        var rates = await monitor;
        Require(reflections >= 4 && rates.Min() >= .85 * baseline,
            "three simultaneous reflection and skeletal transitions retain the frame budget");
    }

    private static async Task<double[]> MonitorFrameRates(string scenario, int limit, params ComponentBase[] components)
    {
        await Task.Delay(450);
        var chains = components.Select(c => Field(Field(Field(c, "_surface")!, "_surface")!, "_chain")!).ToArray();
        var getCount = chains[0].GetType().GetProperty("LastPresentCount")!;
        int Presents(int index) => (int)getCount.GetValue(chains[index])!;
        var gaps = components.Select(_ => new List<double>(512)).ToArray();
        int callbacks = 0;
        var before = Enumerable.Range(0, components.Length).Select(Presents).ToArray();
        var last = before.ToArray();
        var previous = new double[components.Length];
        var timer = Stopwatch.StartNew();
        void ObserveFrame(object? sender, object args)
        {
            callbacks++;
            double stamp = timer.Elapsed.TotalMilliseconds;
            for (int i = 0; i < components.Length; i++)
            {
                int count = Presents(i);
                if (count == last[i]) continue;
                if (previous[i] != 0) gaps[i].Add(stamp - previous[i]);
                previous[i] = stamp;
                last[i] = count;
            }
        }
        CompositionTarget.Rendering += ObserveFrame;
        try { await Task.Delay(3100); }
        finally { CompositionTarget.Rendering -= ObserveFrame; }
        double seconds = timer.Elapsed.TotalSeconds;
        var rates = new double[components.Length];
        for (int i = 0; i < components.Length; i++)
        {
            double fps = rates[i] = (Presents(i) - before[i]) / seconds;
            var samples = gaps[i];
            samples.Sort();
            var summary = $"PERF {components[i].GetType().Assembly.GetName().Version} {scenario}[{i}] callbacks={callbacks / seconds:F1}/s presents={fps:F1}/s";
            App.Log(samples.Count == 0 ? summary : summary +
                $" p50={samples[samples.Count/2]:F1}ms p95={samples[(int)(samples.Count*.95)]:F1}ms max={samples[^1]:F1}ms over50ms={samples.Count(g => g > 50.5)}/{samples.Count}");
        }
        double target = limit == 0 ? callbacks / seconds : Math.Min(limit, callbacks / seconds);
        Require(target > 0 && rates.All(fps => fps >= target * .90 && fps <= target + 1.5),
            $"{scenario} tracks compositor cadence or chosen limit ({target:F1} FPS)");
        return rates;
    }
}
