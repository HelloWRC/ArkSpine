using System.ComponentModel;
using System.Diagnostics;
using ArkSpine.Core.Playback;
using FluentIcons.Common;
using OhMyLockScreen.ArkSpine.Audio;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Attributes.Scene;
using Windows.ApplicationModel;
using Windows.Foundation;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Surface = OhMyLockScreen.ArkSpine.Rendering.CompositionTarget;

namespace OhMyLockScreen.ArkSpine;

public abstract class OperatorComponentBase : ComponentBase<OperatorSettings>;

[ComponentInfo(Plugin.Id + ".portrait", "干员动态立绘", Icon.Image, "选择动态立绘，在画布中调整取景和互动区域。")]
public sealed class PortraitComponent : OperatorComponent;

[ComponentInfo(Plugin.Id + ".operator", "干员基建小人", Icon.Person, "选择干员和时装，设置自动活动与互动语音。")]
[ComponentDefaultFeatures(typeof(OperatorDefaults))]
public partial class OperatorComponent : OperatorComponentBase, IComponentLoadState
{
    private readonly List<(UIElement Owner, long Token)> _visibility = [];
    private readonly Stopwatch _clock = new();
    private readonly FramePacer _pacer = new();
    private Rendering.FrameRateService? _frameRates;
    private Rendering.ViewRendering? _rendering;
    private TaskCompletionSource<bool> _load = Completion();
    private CancellationTokenSource? _request;
    private Window? _window;
    private CoreDispatcher? _dispatcher;
    private ISceneVideoHost? _host;
    private OperatorSettings? _observed;
    private VoicePlayer? _voice;
    private ISpinePlayer? _actor;
    private bool IsPortrait => this is PortraitComponent;
    private PortraitEditor? _editor;
    private Surface? _surface;
    private Surface? _starting;
    private string? _error;
    private bool _suspended, _software;
    private bool Capturing => _host?.SkipVideoPlayback == true;
    private bool VisibleHere => _window is { Visible: true } && !_suspended && _host?.IsDismissing != true &&
                                _visibility.All(item => item.Owner.Visibility == Visibility.Visible);
    private bool CanDraw => Stage.ActualWidth > 0 && Stage.ActualHeight > 0;
    private static TaskCompletionSource<bool> Completion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task<bool> IComponentLoadState.LoadCompletion => _load.Task;

    public OperatorComponent()
    {
        InitializeComponent();
        _hold.Tick += OnHold;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = availableSize.Width, height = availableSize.Height;
        if (!double.IsFinite(height)) height = IsPortrait ? 480 : OperatorDefaults.Height;
        if (!double.IsFinite(width)) width = height * (IsPortrait ? 1 : 2.4);
        var size = new Size(width, height);
        base.MeasureOverride(size);
        return size;
    }

    protected override void OnSettingsChanged()
    {
        if (_window == null) return;
        Observe(Settings);
        Reload();
    }

    protected override void OnIsEditingChanged()
    {
        if (IsEditing) StopInput();
        else { CloseEditor(); CheckVoice(); }
        UpdatePlaceholder();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_window != null)
        {
            WatchAncestors();
            RefreshPlayback();
            return;
        }
        _dispatcher = Dispatcher;
        _window = Window.Current;
        _window.VisibilityChanged += OnVisibility;
        _window.Closed += OnClosed;
        Application.Current.Suspending += OnSuspend;
        Application.Current.Resuming += OnResume;
        WatchAncestors();
        Observe(Settings);
        Reload();
    }

    private void WatchAncestors()
    {
        UnwatchAncestors();
        for (DependencyObject? node = this; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement element)
                _visibility.Add((element, element.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => RefreshPlayback())));
            if (_host == null && node is ISceneVideoHost host)
            {
                _host = host;
                host.DismissalStarted += OnDismiss;
            }
        }
    }

    private void UnwatchAncestors()
    {
        foreach (var (element, token) in _visibility)
            element.UnregisterPropertyChangedCallback(VisibilityProperty, token);
        _visibility.Clear();
        if (_host != null) _host.DismissalStarted -= OnDismiss;
        _host = null;
    }

    private void Observe(OperatorSettings? settings)
    {
        if (_observed != null)
        {
            _observed.PropertyChanged -= OnChanged;
            _observed.EditRequested -= OnEdit;
            _observed.PreparationChanged -= OnPreparationChanged;
        }
        _observed = settings;
        if (_observed != null)
        {
            _observed.PropertyChanged += OnChanged;
            if (IsPortrait) _observed.EditRequested += OnEdit;
            _observed.PreparationChanged += OnPreparationChanged;
        }
    }

    private void CloseEditor()
    {
        _editor?.Dispose();
        _editor = null;
    }

    private void OnEdit(PortraitEditor? editor, bool region)
    {
        if (_dispatcher?.HasThreadAccess != true || !IsEditing || Capturing) return;
        CloseEditor();
        if (editor != null && _actor is Portrait portrait && editor.Attach(Stage, portrait, Settings, region))
            _editor = editor;
    }

    private void OnPreparationChanged() => OnView(UpdatePlaceholder);

    private void OnChanged(object? sender, PropertyChangedEventArgs args) => OnView(() =>
    {
        if (!ReferenceEquals(sender, _observed)) return;
        switch (args.PropertyName)
        {
            case null or "" or nameof(OperatorSettings.Selection):
                Reload();
                break;
            case nameof(OperatorSettings.ScalePercent):
            case nameof(OperatorSettings.Framing):
                if (_actor is Portrait portrait)
                {
                    lock (portrait) portrait.Frame = Settings.Frame;
                    _editor?.Update();
                }
                else if (_actor is Actor actor)
                {
                    lock (actor) actor.ScalePercent = Settings.ScalePercent;
                }
                else break;
                if (Capturing)
                {
                    ResetFirstFrame();
                    RefreshPlayback();
                }
                break;
            case nameof(OperatorSettings.InteractionEnabled):
                if (!Settings.InteractionEnabled) StopInput();
                CheckVoice();
                break;
            case nameof(OperatorSettings.VoiceEnabled) or nameof(OperatorSettings.Language)
                or nameof(OperatorSettings.Recordings) or nameof(OperatorSettings.Volume):
                _voice?.Stop();
                CheckVoice();
                break;
            default:
                if (_actor is Actor player)
                {
                    lock (player) player.Configure(Settings.Playback);
                }
                break;
        }
    });

    private async void Reload()
    {
        CloseEditor();
        ViewThread.Cancel(ref _request);
        _load.TrySetResult(false);
        var completion = _load = Completion();
        StopInput();
        _error = null;
        if (Settings.Selection is not { } choice)
        {
            StopRendering();
            _actor = null;
            Thumbnail.Source = null;
            UpdatePlaceholder();
            completion.TrySetResult(false);
            return;
        }

        var view = Dispatcher;
        using var request = _request = new CancellationTokenSource();
        var token = request.Token;
        UpdatePlaceholder();
        try
        {
            if (IsPortrait != global::ArkSpine.Core.Catalog.Costume.IsPortraitKey(choice.Key))
                throw new InvalidDataException("模型与组件类型不匹配。");
            var data = Settings.TryGetPrepared(choice.Key) ??
                await Plugin.Assets.ModelAsync(choice.Key, token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            bool ran = await ViewThread.RunAsync(view, () =>
            {
                if (token.IsCancellationRequested || _window == null || _request != request) return;
                ISpinePlayer actor = IsPortrait ? new Portrait(data, Settings.Frame) :
                    new Actor(data, Settings.Playback) { ScalePercent = Settings.ScalePercent };
                // Leave the previous visual in place until its replacement is ready.
                StopClock();
                ResetFirstFrame();
                _actor = actor;
                _request = null;
                RefreshPlayback();
                UpdatePlaceholder();
            }).ConfigureAwait(false);
            if (!ran) completion.TrySetResult(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Debug.WriteLine(ex);
            completion.TrySetResult(false);
            OnView(() =>
            {
                if (_load != completion || _window == null) return;
                _error = "无法显示干员，请重新选择装扮。";
                UpdatePlaceholder();
            });
        }
        finally { Interlocked.CompareExchange(ref _request, null, request); }
    }

    private void UpdatePlaceholder()
    {
        if (Placeholder == null || LoadingProgressRing == null) return;
        bool pending = ((_request != null || _starting != null) && _error == null) ||
                       (IsEditing && _observed?.PreparingModel == true);
        bool loading = pending && _surface == null && !Capturing && CanDraw && VisibleHere;
        LoadingProgressRing.IsActive = loading;
        LoadingProgressRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = _error ?? (IsPortrait ? "请选择动态立绘" : "请选择干员");
        Placeholder.Visibility = IsEditing && _actor == null && !pending ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetFirstFrame()
    {
        _starting?.Dispose();
        _starting = null;
        Thumbnail.Source = null;
    }

    private void RefreshPlayback()
    {
        if (_window == null) return;
        if (_actor == null)
        {
            UpdatePlaceholder();
            return;
        }
        if (!CanDraw || _suspended || (!Capturing && !VisibleHere))
        {
            StopInput();
            StopRendering();
            UpdatePlaceholder();
            return;
        }
        if (_starting != null || (Capturing ? Thumbnail.Source != null : _rendering != null)) return;
        try
        {
            if (Capturing) StopRendering();
            _starting = new Surface(_actor, OnRenderFailed);
            _starting.Start(Stage.ActualWidth, Stage.ActualHeight, XamlRoot?.RasterizationScale ?? 1,
                _software, Capturing, OnFirstFrame);
        }
        catch (Exception error) { HandleGraphicsFailure(error); }
    }

    private void OnFirstFrame(Surface target, Rendering.Snapshot? snapshot) => OnView(() =>
    {
        if (_starting != target) return;
        try
        {
            if (snapshot != null)
            {
                Thumbnail.Source = snapshot.ToBitmap();
                target.Dispose();
            }
            else
            {
                target.Attach(SurfaceHost);
                _surface?.Dispose();
                _surface = target;
                CheckVoice();
                _frameRates = IAppHost.GetRequiredService<Rendering.FrameRateService>();
                _pacer.Reset();
                _clock.Restart();
                _rendering = new Rendering.ViewRendering(OnRendering);
            }
            _starting = null;
            if (_request == null) _load.TrySetResult(true);
            UpdatePlaceholder();
        }
        catch (Exception error) { HandleGraphicsFailure(error); }
    });

    private void OnRenderFailed(Surface target, Exception error) => OnView(() =>
    {
        if (target == _starting || target == _surface && _rendering != null)
            HandleGraphicsFailure(error);
    });

    private void OnRendering(object? sender, object args)
    {
        if (_actor == null || _surface == null || _frameRates == null || !CanDraw ||
            !_pacer.TryAdvance(_clock.Elapsed, _frameRates.Active, out float dt)) return;
        try
        {
            _editor?.FollowTransform();
            _surface.RequestFrame(dt, Stage.ActualWidth, Stage.ActualHeight, XamlRoot?.RasterizationScale ?? 1);
        }
        catch (Exception error) { HandleGraphicsFailure(error); }
    }

    private void HandleGraphicsFailure(Exception error)
    {
        Debug.WriteLine(error);
        StopRendering();
        if (!_software && !Capturing)
        {
            _software = true;
            RefreshPlayback();
            return;
        }
        StopInput();
        CloseEditor();
        _actor = null;
        _load.TrySetResult(false);
        _error = "无法绘制模型。";
        UpdatePlaceholder();
    }

    private void StopClock()
    {
        if (_rendering != null)
        {
            _rendering.Dispose();
            _rendering = null;
            _clock.Reset();
        }
    }

    private void StopRendering()
    {
        StopClock();
        _starting?.Dispose();
        _starting = null;
        if (_surface == null) return;
        Surface.Detach(SurfaceHost);
        _surface.Dispose();
        _surface = null;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Capturing) ResetFirstFrame();
        RefreshPlayback();
    }

    private async void OnView(Action action)
    {
        var view = _dispatcher;
        if (view == null) return;
        try
        {
            await ViewThread.RunAsync(view, () => { if (_dispatcher == view) action(); });
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    }

    private void OnVisibility(object sender, VisibilityChangedEventArgs args)
    {
        if (args.Visible) _frameRates?.Refresh();
        RefreshPlayback();
    }
    private async void OnSuspend(object sender, SuspendingEventArgs args)
    {
        var view = _dispatcher;
        if (view == null) return;
        var deferral = args.SuspendingOperation.GetDeferral();
        Task cleanup = Task.CompletedTask;
        try
        {
            await ViewThread.RunAsync(view, () =>
            {
                if (_dispatcher != view) return;
                _suspended = true;
                RefreshPlayback();
                cleanup = Rendering.RenderThread.Current.DrainAsync();
            });
            await cleanup.ConfigureAwait(false);
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally { deferral.Complete(); }
    }
    private void OnResume(object? sender, object args) => OnView(() =>
    {
        _suspended = false;
        _frameRates?.Refresh();
        RefreshPlayback();
    });
    private void OnDismiss(object? sender, EventArgs args) => Deactivate();
    private void OnClosed(object sender, CoreWindowEventArgs args) => Deactivate();

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded) Deactivate();
    }

    private void Deactivate()
    {
        if (_window == null) return;
        CloseEditor();
        _window.VisibilityChanged -= OnVisibility;
        _window.Closed -= OnClosed;
        _window = null;
        _dispatcher = null;
        Application.Current.Suspending -= OnSuspend;
        Application.Current.Resuming -= OnResume;
        UnwatchAncestors();
        Observe(null);
        ViewThread.Cancel(ref _request);
        _load.TrySetResult(false);
        StopInput();
        StopRendering();
        _frameRates = null;
        _suspended = false;
        _actor = null;
        Thumbnail.Source = null;
        UpdatePlaceholder();
    }
}
