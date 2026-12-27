using System.ComponentModel;
using System.Diagnostics;
using ArkSpine.Core.Playback;
using OhMyLockScreen.ArkSpine.Audio;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.Storage.Pickers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.ArkSpine;

public abstract class OperatorSettingsControlBase : ControlWithSettingsBase<OperatorSettings>;

public sealed class PortraitSettingsControl : OperatorSettingsControl;

public partial class OperatorSettingsControl : OperatorSettingsControlBase, ISceneBlobContextTarget
{
    private static readonly string[] Languages = ["CN", "JP", "EN", "KR", "CUSTOM"];
    private OperatorSettings? _observed;
    private Behavior[] _actions = [];
    private ModelDrawer? _drawer;
    private VoicePlayer? _preview;
    private CancellationTokenSource? _importing;
    private CancellationTokenSource? _picture;
    private ModelChoice? _pictured;
    private bool _updating;

    private bool IsPortrait => this is PortraitSettingsControl;
    private PortraitEditor? _editor;

    public OperatorSettingsControl()
    {
        InitializeComponent();
        if (!IsPortrait) return;
        ScaleSection.Visibility = ActionSection.Visibility = Visibility.Collapsed;
        PortraitSection.Visibility = Visibility.Visible;
    }

    private void OnPreset(object sender, RoutedEventArgs args)
    {
        Settings.Framing = Settings.Frame.Reset(ReferenceEquals(sender, Cover));
    }

    private void EndEditing()
    {
        _editor?.Dispose();
        _editor = null;
        EditFrame.IsChecked = EditRegion.IsChecked = false;
        EditHint.Visibility = Visibility.Collapsed;
    }

    private void OnEditMode(object sender, RoutedEventArgs args)
    {
        bool region = ReferenceEquals(sender, EditRegion);
        var button = region ? EditRegion : EditFrame;
        bool enable = button.IsChecked == true;
        EndEditing();
        if (!enable) return;
        var edit = new PortraitEditor(this, () =>
        {
            _editor = null;
            button.IsChecked = false;
            EditHint.Visibility = Visibility.Collapsed;
        });
        Settings.Edit(edit, region);
        if (!edit.Active)
        {
            edit.Dispose();
            EditHint.Text = "请在画布中显示立绘，等待加载完成后再编辑。";
        }
        else
        {
            _editor = edit;
            button.IsChecked = true;
            EditHint.Text = region ? "拖动中心移动互动框，拖动四角调整范围。" : "拖动中心移动立绘，拖动四角等比缩放。";
        }
        EditHint.Visibility = Visibility.Visible;
    }

    public SceneBlobUriConverter? BlobUriConverter
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _importing?.Cancel();
            if (_observed != null) Refresh();
        }
    }

    private Visibility VisibleWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private Visibility HiddenWhen(bool value) => VisibleWhen(!value);
    private int LanguageIndex(string value) => Math.Max(0, Array.IndexOf(Languages, value));
    private void SetLanguage(int index)
    {
        if ((uint)index < Languages.Length) Settings.Language = Languages[index];
    }
    private string ScaleLabel(double value) => $"干员缩放　{value:0}%";
    private void OnResetScale(object sender, RoutedEventArgs args) => Settings.ScalePercent = Actor.DefaultScalePercent;
    private string ActivityLabel(double value) => $"活跃度　{value:0}";
    private string VolumeLabel(double value) => $"音量　{value:0}%";

    protected override void OnSettingsChanged()
    {
        if (_observed != null) BindSettings();
    }

    private void OnLoaded(object sender, RoutedEventArgs args) => BindSettings();

    private void BindSettings()
    {
        Unbind();
        _observed = Settings;
        _observed.PropertyChanged += OnChanged;
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded) Unbind();
    }

    private void Unbind()
    {
        EndEditing();
        _picture?.Cancel();
        _pictured = null;
        _importing?.Cancel();
        _drawer?.Close();
        _preview?.Dispose();
        _preview = null;
        if (_observed != null) _observed.PropertyChanged -= OnChanged;
        _observed = null;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!ReferenceEquals(_observed, sender)) return;
        if (args.PropertyName is nameof(OperatorSettings.Selection) or nameof(OperatorSettings.Language)
            or nameof(OperatorSettings.Recordings) or nameof(OperatorSettings.VoiceEnabled) or null or "")
        {
            _preview?.Stop();
            if (args.PropertyName != nameof(OperatorSettings.Recordings)) _importing?.Cancel();
            SetStatus(null);
            Embed.IsChecked = false;
            Refresh();
        }
        if (args.PropertyName == nameof(OperatorSettings.InteractionEnabled)) Refresh();
        if (args.PropertyName == nameof(OperatorSettings.FixedAction)) RefreshActions();
    }

    private void Refresh()
    {
        var model = Settings.Selection;
        if (_pictured != model || model == null)
        {
            EndEditing();
            ShowPicture(model);
        }
        if (IsPortrait)
        {
            EditFrame.IsEnabled = Cover.IsEnabled = Contain.IsEnabled = ResetFrame.IsEnabled = model != null;
            EditRegion.IsEnabled = model != null && Settings.InteractionEnabled;
            if (!EditRegion.IsEnabled && EditRegion.IsChecked == true) EndEditing();
        }
        OperatorName.Text = model?.Name ?? (IsPortrait ? "选择动态立绘" : "选择干员");
        Outfit.Text = model?.Outfit ?? "";
        Outfit.Visibility = VisibleWhen(model != null);
        ToolTipService.SetToolTip(Choose, model == null ? OperatorName.Text : $"更换干员或时装 · {model.Name} · {model.Outfit}");
        RefreshActions();
        Listen.IsEnabled = Import.IsEnabled = model != null && _importing == null;
        Embed.IsEnabled = Import.IsEnabled && BlobUriConverter != null;
        var recording = Settings.Recording;
        Remove.Visibility = VisibleWhen(recording != null);
        RecordingLabel.Text = recording == null ? "选择音频…" :
            recording.InScene ? "替换场景音频…" : "替换本机音频…";
        if (recording != null && !File.Exists(VoicePlayer.Resolve(recording, BlobUriConverter)))
            SetStatus("补充音频不可用，将自动查找在线语音。");
    }

    private async void ShowPicture(ModelChoice? choice)
    {
        _picture?.Cancel();
        _pictured = choice;
        DefaultIcon.Visibility = Visibility.Visible;
        Avatar.Source = null;
        Avatar.Visibility = Visibility.Collapsed;
        if (choice == null) return;
        using var request = _picture = new CancellationTokenSource();
        try
        {
            var bitmap = await Rendering.CostumePreview.GetAsync(Settings, choice.Key, request.Token);
            if (bitmap == null || request.IsCancellationRequested) return;
            Avatar.Source = bitmap;
            Avatar.Visibility = Visibility.Visible;
            DefaultIcon.Visibility = Visibility.Collapsed;
        }
        finally { if (_picture == request) _picture = null; }
    }

    private void RefreshActions()
    {
        _updating = true;
        try
        {
            var available = Settings.Selection?.Actions;
            _actions = Actions.Fixed.Where(a => a == Behavior.Idle || available == null || available.Contains(a)).ToArray();
            FixedAction.ItemsSource = _actions.Select(Actions.Label).ToArray();
            FixedAction.SelectedIndex = Math.Max(0, Array.IndexOf(_actions, Settings.FixedAction));
            Walk.IsEnabled = _actions.Contains(Behavior.Walk);
            Sit.IsEnabled = _actions.Contains(Behavior.Sit);
            Sleep.IsEnabled = _actions.Contains(Behavior.Sleep);
            Special.IsEnabled = _actions.Contains(Behavior.Special);
        }
        finally { _updating = false; }
    }

    private void OnActionChanged(object sender, SelectionChangedEventArgs args)
    {
        var index = FixedAction.SelectedIndex;
        if (!_updating && _observed != null && (uint)index < _actions.Length) Settings.FixedAction = _actions[index];
    }

    private void OnChoose(object sender, RoutedEventArgs args)
    {
        _preview?.Stop();
        for (DependencyObject? node = this; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not DrawerHost host) continue;
            if (_drawer != null) return;
            _drawer = (ModelDrawer)((DataTemplate)Resources["DrawerTemplate"]).LoadContent();
            EndEditing();
            _drawer.Open(host, Settings, () => _drawer = null, IsPortrait);
            Problem.Visibility = Visibility.Collapsed;
            return;
        }
        Problem.Text = "请在场景编辑器中选择干员。";
        Problem.Visibility = Visibility.Visible;
    }

    private async void OnImport(object sender, RoutedEventArgs args)
    {
        if (_importing != null || Settings.Selection is not { } model) return;
        _preview?.Stop();
        SetStatus(null);
        using var operation = _importing = new CancellationTokenSource();
        var token = operation.Token;
        var settings = Settings;
        var language = settings.Language;
        bool embed = Embed.IsChecked == true && BlobUriConverter != null;
        Guid scene = BlobUriConverter?.SceneId ?? Guid.Empty;
        Refresh();
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            foreach (string type in new[] { ".wav", ".ogg", ".mp3", ".m4a" }) picker.FileTypeFilter.Add(type);
            var file = await picker.PickSingleFileAsync();
            if (file == null || token.IsCancellationRequested) return;
            var recording = await VoicePlayer.ImportAsync(file, model.Key, language, embed, scene, token);
            if (!token.IsCancellationRequested) settings.SetRecording(recording);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            SetStatus(error is InvalidDataException ? error.Message : "音频导入失败，请检查文件后重试。");
        }
        finally
        {
            _importing = null;
            if (_observed != null) Refresh();
        }
    }

    private void OnRemove(object sender, RoutedEventArgs args) => Settings.SetRecording(null);

    private async void OnListen(object sender, RoutedEventArgs args)
    {
        if (_preview == null)
        {
            _preview = new VoicePlayer(Dispatcher);
            _preview.Status += SetStatus;
        }
        SetStatus("正在准备语音…");
        await _preview.PlayAsync(Settings, BlobUriConverter);
        if (_observed != null && Settings.Volume <= 0) SetStatus("音量为零。");
    }

    private void SetStatus(string? text)
    {
        VoiceStatus.Text = text ?? "";
        VoiceStatus.Visibility = VisibleWhen(!string.IsNullOrEmpty(text));
    }
}
