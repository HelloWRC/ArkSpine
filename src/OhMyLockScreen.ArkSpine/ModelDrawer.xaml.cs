using System.Diagnostics;
using ArkSpine.Core.Catalog;
using ArkSpine.Core.Playback;
using ArkSpine.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;

namespace OhMyLockScreen.ArkSpine;

public sealed class DrawerRow : ObservableObject
{
    internal OperatorGroup Group { get; init; } = null!;
    internal Costume? Costume { get; init; }
    internal bool Cached { get; init; }
    internal bool Selected { get; init; }

    public string Heading => Costume?.Outfit ?? Group.Name;
    public string Detail => Costume == null ? Group.Alias : Selected ? "当前装扮" : Cached ? "已下载" : "下载并使用";
    public string Stars => Costume == null && Group.Rarity > 0 ? $"{Group.Rarity}★" : "";
    public string Trailing => Costume != null ? "" : Selected ? "当前干员" : $"{Group.Outfits.Length} 款";
    public string AccessibleName => $"{Heading} {Detail} {Trailing}";
    public Visibility GroupVisibility => Costume == null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CostumeVisibility => Costume != null && Preview == null ? Visibility.Visible : Visibility.Collapsed;
    public WriteableBitmap? Preview
    {
        get;
        internal set
        {
            if (SetProperty(ref field, value)) OnPropertyChanged(nameof(CostumeVisibility));
        }
    }
    public Visibility DownloadVisibility => Costume != null && !Cached && !Selected ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CheckVisibility => Costume != null && Selected ? Visibility.Visible : Visibility.Collapsed;
}

public sealed partial class ModelDrawer : UserControl
{
    private DrawerHost? _host;
    private OperatorSettings _settings = null!;
    private Action? _closed;
    private CancellationTokenSource? _work;
    private CancellationTokenSource? _previews;
    private CatalogResult<ModelCatalog>? _catalog;
    private HashSet<string> _downloaded = [];
    private OperatorGroup? _group;
    private Costume? _retry;
    private long _openToken;
    private bool _portraits;

    public ModelDrawer() => InitializeComponent();

    internal void Open(DrawerHost host, OperatorSettings settings, Action closed, bool portraits = false)
    {
        _portraits = portraits;
        Title.Text = portraits ? "选择动态立绘" : "选择干员";
        _host = host;
        _settings = settings;
        _closed = closed;
        host.SizeChanged += Resize;
        host.DrawerClosed += OnClosed;
        host.DrawerContent = this;
        Width = host.ActualDrawerWidth = Math.Min(440, host.ActualWidth);
        host.IsDrawerOpen = true;
        _openToken = host.RegisterPropertyChangedCallback(DrawerHost.IsDrawerOpenProperty, (_, _) =>
        {
            if (!host.IsDrawerOpen) Cancel();
        });
        LoadCatalog(false);
    }

    private void Resize(object sender, SizeChangedEventArgs args)
    {
        if (_host != null) Width = _host.ActualDrawerWidth = Math.Min(440, args.NewSize.Width);
    }

    internal void Close()
    {
        Cancel();
        if (_host != null) _host.IsDrawerOpen = false;
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (_host == null) return;
        Cancel();
        _host.SizeChanged -= Resize;
        _host.DrawerClosed -= OnClosed;
        _host.UnregisterPropertyChangedCallback(DrawerHost.IsDrawerOpenProperty, _openToken);
        if (ReferenceEquals(_host.DrawerContent, this)) _host.DrawerContent = null;
        _host = null;
        _closed?.Invoke();
        _closed = null;
    }

    private void Cancel()
    {
        _previews?.Cancel();
        _previews = null;
        _work?.Cancel();
        _work = null;
        _settings.PreparingModel = false;
        _retry = null;
        ShowMessage(null);
        Refresh.IsEnabled = true;
    }

    private CancellationTokenSource Begin(string message)
    {
        Cancel();
        var operation = _work = new CancellationTokenSource();
        Refresh.IsEnabled = false;
        ShowMessage(message, true);
        return operation;
    }

    private async void LoadCatalog(bool refresh)
    {
        using var operation = Begin("正在读取干员列表…");
        var token = operation.Token;
        try
        {
            var catalog = await Plugin.Assets.ModelsAsync(refresh, token, _portraits);
            var downloaded = await Task.Run(() => catalog.Catalog.Entries.Keys.Where(Plugin.Assets.IsCached).ToHashSet(), token);
            if (token.IsCancellationRequested) return;
            _catalog = catalog;
            _downloaded = downloaded;
            ShowMessage(null);
            Filter();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!token.IsCancellationRequested) ShowMessage("无法获取干员列表，请检查网络后重试。");
        }
        finally { Finish(operation); }
    }

    private void Filter()
    {
        if (_catalog == null || _group != null) return;
        var query = Search.Text.Trim();
        int stars = Rarity.SelectedIndex > 0 ? 7 - Rarity.SelectedIndex : 0;
        bool downloaded = Offline.IsChecked == true;
        var rows = _catalog.Catalog.Operators.Where(g =>
            (stars == 0 || g.Rarity == stars) && g.Matches(query) &&
            (!downloaded || g.Outfits.Any(o => _downloaded.Contains(o.Key))))
            .Select(g => new DrawerRow { Group = g, Selected = g.Outfits.Any(o => o.Key == _settings.Selection?.Key) })
            .OrderByDescending(r => r.Selected).ThenByDescending(r => r.Group.Rarity)
            .ThenBy(r => r.Group.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        Rows.ItemsSource = rows;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Summary.Text = $"{rows.Length} 名干员" + (_catalog.Stale ? " · 正在使用离线列表" : "");
    }

    private void ShowGroup(OperatorGroup group)
    {
        _group = group;
        Filters.Visibility = Refresh.Visibility = Visibility.Collapsed;
        Back.Visibility = Visibility.Visible;
        Title.Text = group.Name;
        var items = group.Outfits.Where(c => Offline.IsChecked != true || _downloaded.Contains(c.Key))
            .Select(c => new DrawerRow
            {
                Group = group, Costume = c, Selected = c.Key == _settings.Selection?.Key, Cached = _downloaded.Contains(c.Key)
            }).ToArray();
        Rows.ItemsSource = items;
        Summary.Text = $"{items.Length} 款装扮";
        if (items.Length > 0) Rows.ScrollIntoView(items[0]);
        ShowCachedPreviews(items);
    }

    private async void ShowCachedPreviews(DrawerRow[] items)
    {
        _previews?.Cancel();
        using var run = _previews = new CancellationTokenSource();
        try
        {
            foreach (var item in items.Where(item => item.Cached))
            {
                var image = await Rendering.CostumePreview.GetAsync(_settings, item.Costume!.Key, run.Token);
                if (run.IsCancellationRequested) return;
                item.Preview = image;
            }
        }
        finally { if (_previews == run) _previews = null; }
    }

    private void OnItem(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is not DrawerRow item) return;
        if (item.Costume == null)
        {
            Cancel();
            ShowGroup(item.Group);
        }
        else Apply(item.Costume);
    }

    private async void Apply(Costume choice)
    {
        using var operation = Begin($"正在准备{choice.Label}…");
        _settings.PreparingModel = true;
        var token = operation.Token;
        try
        {
            var progress = new Progress<FetchProgress>(p =>
            {
                if (_work != operation) return;
                Progress.IsIndeterminate = p.Percent == null;
                Progress.Value = p.Percent ?? 0;
                Message.Text = $"正在下载{choice.Name}的装扮（{p.Step + 1}/{p.Steps}）";
            });
            var data = await Plugin.Assets.ModelAsync(choice.Key, token, progress);
            if (token.IsCancellationRequested || _host?.IsDrawerOpen != true) return;
            _settings.Select(choice, data);
            Close();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            if (token.IsCancellationRequested) return;
            _retry = choice;
            ShowMessage(ex is HttpRequestException or TimeoutException ? "下载失败，请检查网络后重试。" : "无法加载这套装扮，请重试或选择其他装扮。");
        }
        finally { Finish(operation); }
    }

    private void Finish(CancellationTokenSource operation)
    {
        if (operation != _work) return;
        _work = null;
        _settings.PreparingModel = false;
        Refresh.IsEnabled = true;
    }

    private void ShowMessage(string? text, bool busy = false)
    {
        Feedback.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.Value = 0;
        Progress.IsIndeterminate = busy;
        Message.Text = text ?? "";
        Command.Content = busy ? "取消" : "重试";
    }

    private void OnCommand(object sender, RoutedEventArgs args)
    {
        if (_work != null) Cancel();
        else if (_retry != null) Apply(_retry);
        else LoadCatalog(true);
    }

    private void OnBack(object sender, RoutedEventArgs args)
    {
        Cancel();
        var old = _group;
        _group = null;
        Filters.Visibility = Refresh.Visibility = Visibility.Visible;
        Back.Visibility = Visibility.Collapsed;
        Title.Text = _portraits ? "选择动态立绘" : "选择干员";
        Filter();
        if (Rows.ItemsSource is DrawerRow[] rows && rows.FirstOrDefault(r => r.Group == old) is { } row)
            Rows.ScrollIntoView(row);
    }

    private void OnClose(object sender, RoutedEventArgs args) => Close();
    private void OnRefresh(object sender, RoutedEventArgs args) => LoadCatalog(true);
    private void OnSearch(object sender, TextChangedEventArgs args) => Filter();
    private void OnFilter(object sender, SelectionChangedEventArgs args) => Filter();
    private void OnOffline(object sender, RoutedEventArgs args) => Filter();
}
