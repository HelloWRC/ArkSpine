using System.Numerics;
using ArkSpine.Core.Playback;
using OhMyLockScreen.ArkSpine.Audio;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen.ArkSpine;

public partial class OperatorComponent
{
    private readonly DispatcherTimer _hold = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private Pointer? _capture;
    private Vector2 _down;
    private MenuFlyout? _menu;
    private CancellationTokenSource? _checkingVoice;
    private bool _hasVoice;
    private bool _moved;
    private bool Interactive => !IsEditing && _rendering != null && _actor != null && !Capturing &&
        (!IsPortrait || (_request == null && _error == null && Settings.InteractionEnabled &&
            (_actor is Portrait { CanInteract: true } || _hasVoice)));

    // Only a voice-only portrait needs a lookup before it can accept a press.
    private async void CheckVoice()
    {
        ViewThread.Cancel(ref _checkingVoice);
        _hasVoice = false;
        if (_actor is not Portrait { CanInteract: false } || !Settings.InteractionEnabled ||
            !Settings.VoiceEnabled || Settings.Volume <= 0 || Capturing || IsEditing ||
            Settings.Selection is not { } choice) return;
        if (Settings.Recording is { } recording && File.Exists(VoicePlayer.Resolve(recording, BlobUriConverter)))
        {
            _hasVoice = true;
            return;
        }
        var language = Settings.Language;
        var view = Dispatcher;
        using var check = _checkingVoice = new CancellationTokenSource();
        try
        {
            var catalog = await Plugin.Assets.VoicesAsync(false, check.Token).ConfigureAwait(false);
            bool available = catalog.Catalog.Find(choice.Key, choice.OperatorKey, language) != null;
            await ViewThread.RunAsync(view, () =>
            {
                if (_checkingVoice == check && !check.IsCancellationRequested) _hasVoice = available;
            });
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        finally { Interlocked.CompareExchange(ref _checkingVoice, null, check); }
    }

    private static Vector2 PointOf(Point p) => new((float)p.X, (float)p.Y);

    private OperatorComponent? HitOperator(Point hostPoint, out Point position)
    {
        position = default;
        if (IsEditing || Capturing) return null;

        // A transparent Stage still receives the routed event. Bubbling skips siblings,
        // so test the operators in visual order, in each one's own stage coordinates.
        var root = _host as UIElement ?? XamlRoot.Content;
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(hostPoint, root))
        {
            if (element is not OperatorComponent candidate || candidate._host != _host || !candidate.Interactive)
                continue;
            if (candidate.Stage.TransformToVisual(null).Inverse is not { } inverse) continue;
            position = inverse.TransformPoint(hostPoint);
            var player = candidate._actor!;
            lock (player)
                if (player.HitTest(PointOf(position))) return candidate;
        }
        return null;
    }

    private void OnPress(object sender, PointerRoutedEventArgs args)
    {
        var current = args.GetCurrentPoint(null);
        bool pressed = args.Pointer.PointerDeviceType switch
        {
            PointerDeviceType.Mouse => current.Properties.IsLeftButtonPressed,
            PointerDeviceType.Touch => current.IsInContact,
            _ => false
        };
        if (!pressed) return;
        var target = HitOperator(current.Position, out var position);
        if (target == null) return;
        // Consume hits before the host starts dismissal, even for a second finger.
        args.Handled = true;
        if (target._capture != null || !target.Stage.CapturePointer(args.Pointer)) return;
        target._down = PointOf(position);
        target._capture = args.Pointer;
        target._moved = false;
        if (!target.IsPortrait) target._hold.Start();
    }

    private void OnHold(object? sender, object args)
    {
        _hold.Stop();
        if (_capture != null && Interactive && _actor is Actor actor)
            lock (actor) actor.BeginDrag(_down);
    }

    private void OnMove(object sender, PointerRoutedEventArgs args)
    {
        if (_capture?.PointerId != args.Pointer.PointerId || _actor == null) return;
        args.Handled = true;
        var position = PointOf(args.GetCurrentPoint(Stage).Position);
        // Allow a little more motion under a fingertip during a tap.
        float threshold = args.Pointer.PointerDeviceType == PointerDeviceType.Touch ? 8 : 4;
        if (_actor is not Actor actor)
        {
            _moved |= Vector2.DistanceSquared(position, _down) >= threshold * threshold;
            return;
        }
        if (!actor.IsHeld && Vector2.DistanceSquared(position, _down) >= threshold * threshold)
        {
            _hold.Stop();
            lock (actor) actor.BeginDrag(_down);
        }
        lock (actor) actor.MoveDrag(position);
    }

    private void OnRelease(object sender, PointerRoutedEventArgs args)
    {
        if (_capture?.PointerId != args.Pointer.PointerId) return;
        args.Handled = true;
        var point = PointOf(args.GetCurrentPoint(Stage).Position);
        bool clicked = false;
        if (_actor is { } player)
        {
            bool canClick = Interactive && !_moved;
            lock (player)
            {
                clicked = canClick && (player is Actor { IsHeld: false } ||
                    player is Portrait { Reacting: false } portrait && portrait.HitTest(point));
                if (player is Actor { IsHeld: true } actor) actor.MoveDrag(point);
                if (clicked) player.Interact();
            }
        }
        ReleaseGrip(land: true);
        if (clicked)
        {
            _voice ??= new VoicePlayer(Dispatcher);
            _ = _voice.PlayAsync(Settings, BlobUriConverter);
        }
    }

    private void OnCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (_capture?.PointerId == args.Pointer.PointerId) ReleaseGrip();
    }

    private void ReleaseGrip(bool land = false)
    {
        _hold.Stop();
        var capture = _capture;
        _capture = null;
        if (_actor is Actor actor)
        {
            lock (actor)
            {
                if (land) actor.EndDrag();
                else actor.CancelDrag();
            }
        }
        if (capture != null) Stage.ReleasePointerCapture(capture);
    }

    private void StopInput()
    {
        ViewThread.Cancel(ref _checkingVoice);
        ReleaseGrip();
        _menu?.Hide();
        _menu = null;
        _voice?.Dispose();
        _voice = null;
    }

    private void OnMenu(object sender, RightTappedRoutedEventArgs args)
    {
        // A stationary touch hold can also raise RightTapped after release.
        if (args.PointerDeviceType == PointerDeviceType.Touch) return;
        var target = HitOperator(args.GetPosition(null), out var position);
        if (target?._actor is not Actor actor || target._capture != null) return;
        args.Handled = true;
        target.ShowModes(actor, position);
    }

    private void ShowModes(Actor actor, Point position)
    {
        _menu?.Hide();
        var menu = _menu = new MenuFlyout();
        foreach (var action in Actions.Fixed.Prepend(Behavior.Automatic))
        {
            if (action != Behavior.Automatic && !actor.Model.Animations.Has(action)) continue;
            var choice = new ToggleMenuFlyoutItem
            {
                Text = action == Behavior.Special ? "固定播放特殊动作" : Actions.Label(action),
                IsChecked = actor.Mode == action
            };
            choice.Click += (_, _) => { lock (actor) actor.SetMode(action); };
            menu.Items.Add(choice);
        }
        if (actor.Model.Animations.Has(Behavior.Special) || actor.TemporaryMode != null)
            menu.Items.Add(new MenuFlyoutSeparator());
        if (actor.Model.Animations.Has(Behavior.Special))
        {
            var once = new MenuFlyoutItem { Text = "播放一次特殊动作" };
            once.Click += (_, _) => { lock (actor) actor.PlaySpecialOnce(); };
            menu.Items.Add(once);
        }
        if (actor.TemporaryMode != null)
        {
            var reset = new MenuFlyoutItem { Text = "恢复场景设置" };
            reset.Click += (_, _) => { lock (actor) actor.SetMode(null); };
            menu.Items.Add(reset);
        }
        menu.Closed += (_, _) => { if (ReferenceEquals(_menu, menu)) _menu = null; };
        menu.ShowAt(Stage, position);
    }
}
