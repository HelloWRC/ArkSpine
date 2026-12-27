using System.Numerics;
using ArkSpine.Core.Playback;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace OhMyLockScreen.ArkSpine;

// EditorPresenter does not receive pointer events. Like the brush editor, keep
// one non-modal canvas in the current view and let only its handles take input.
internal sealed class PortraitEditor(FrameworkElement owner, Action closed) : IDisposable
{
    private readonly Canvas _canvas = new();
    private readonly Button[] _handles = new Button[5];
    private readonly Polygon _outline = new() { IsHitTestVisible = false, StrokeThickness = 2 };
    private Popup? _popup;
    private FrameworkElement _target = null!;
    private FrameworkElement _root = null!;
    private OperatorSettings _settings = null!;
    private Extents _rest;
    private bool _region, _updating, _disposed;
    private int _drag = -1;
    private uint _pointer;
    private Vector2 _start;
    private PortraitFrame _initial = new();
    private Rect? _clip;
    private (Point Origin, Point Corner) _transform;
    private readonly Vector2[] _locations = new Vector2[5];
    private static readonly string[] Labels = ["左上", "右上", "右下", "左下", "中心"];
    private Vector2 View => new((float)_target.ActualWidth, (float)_target.ActualHeight);
    internal bool Active => _popup?.IsOpen == true;

    internal bool Attach(FrameworkElement target, Portrait player, OperatorSettings settings, bool region)
    {
        if (_disposed || _popup != null || target.XamlRoot == null || target.XamlRoot != owner.XamlRoot ||
            target.XamlRoot.Content is not FrameworkElement root || !target.IsLoaded) return false;
        _root = root;
        _target = target;
        _rest = player.Model.Standing;
        _settings = settings;
        _region = region;
        _popup = new Popup { XamlRoot = target.XamlRoot, Child = _canvas, IsLightDismissEnabled = false };
        var accent = new SolidColorBrush(new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent));
        _outline.Stroke = accent;
        if (region) _outline.StrokeDashArray = new DoubleCollection { 4, 3 };
        _canvas.Children.Add(_outline);
        for (int i = 0; i < _handles.Length; i++)
        {
            var button = _handles[i] = new Button
            {
                Tag = i, ManipulationMode = ManipulationModes.None, MinWidth = 0, MinHeight = 0, Width = 30, Height = 30, Padding = new Thickness(0),
                BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent),
                Content = new Border
                {
                    Width = i == 4 ? 19 : 14, Height = i == 4 ? 19 : 14,
                    CornerRadius = new CornerRadius(i == 4 ? 10 : 2), Background = accent,
                    BorderBrush = new SolidColorBrush(Colors.White), BorderThickness = new Thickness(2)
                }
            };
            var label = i == 4 ? region ? "移动互动区域" : "移动立绘" :
                (region ? "调整互动区域" : "缩放立绘") + " · " + Labels[i];
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
            button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Press), true);
            button.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Move), true);
            button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Release), true);
            button.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(Release), true);
            button.PointerCaptureLost += Release;
            button.KeyDown += Key;
            _canvas.Children.Add(button);
        }
        _target.LayoutUpdated += Layout;
        _target.Unloaded += Unloaded;
        Update();
        return Active;
    }

    private void Layout(object? sender, object args) => Update();
    private void Unloaded(object sender, RoutedEventArgs args) => Dispose();

    // Panning and zooming the host can change only the render transform.
    internal void FollowTransform()
    {
        if (!Active || _disposed) return;
        var visual = _target.TransformToVisual(_root);
        if (_transform != (visual.TransformPoint(default), visual.TransformPoint(new Point(View.X, View.Y))))
            Update();
    }

    internal void Update()
    {
        if (_disposed || _updating || _popup == null) return;
        _updating = true;
        try
        {
            if (!_target.IsLoaded || !OwnerVisible() || View.X <= 0 || View.Y <= 0)
            {
                Dispose();
                return;
            }
            var transform = _target.TransformToVisual(_root);
            _transform = (transform.TransformPoint(default), transform.TransformPoint(new Point(View.X, View.Y)));
            var bounds = new Rect(0, 0, _root.ActualWidth, _root.ActualHeight);
            for (DependencyObject? node = _target; node != null && node != _root; node = VisualTreeHelper.GetParent(node))
            {
                if (node is not FrameworkElement element) continue;
                if (element.Visibility != Visibility.Visible) { Dispose(); return; }
                Rect? clip = element is ScrollContentPresenter ? new Rect(0, 0, element.ActualWidth, element.ActualHeight) : element.Clip?.Bounds;
                if (clip.HasValue) bounds.Intersect(element.TransformToVisual(_root).TransformBounds(clip.Value));
            }
            var viewBounds = transform.TransformBounds(new Rect(0, 0, View.X, View.Y));
            bounds.Intersect(viewBounds);
            if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1 || transform.Inverse == null)
            {
                Dispose();
                return;
            }
            if (_clip != bounds)
            {
                _canvas.Clip = new RectangleGeometry { Rect = bounds };
                _clip = bounds;
            }
            if (_canvas.Width != _root.ActualWidth) _canvas.Width = _root.ActualWidth;
            if (_canvas.Height != _root.ActualHeight) _canvas.Height = _root.ActualHeight;
            var frame = _settings.Frame;
            var mapping = frame.Map(_rest, View);
            var lo = _region ? new Vector2(frame.Left, frame.Top) : Vector2.Zero;
            var hi = _region ? new Vector2(frame.Right, frame.Bottom) : Vector2.One;
            var points = new PointCollection();
            bool moved = !Active;
            for (int i = 0; i < 5; i++)
            {
                var uv = i == 4 ? (lo + hi) / 2 :
                    new Vector2(i is 0 or 3 ? lo.X : hi.X, i < 2 ? lo.Y : hi.Y);
                var local = Vector2.Clamp(mapping.ToView(uv), Vector2.Zero, View);
                var point = transform.TransformPoint(new Point(local.X, local.Y));
                double dx = Math.Min(15, bounds.Width / 2), dy = Math.Min(15, bounds.Height / 2);
                var x = bounds.Width <= 30 ? bounds.Left + dx : Math.Clamp(point.X, bounds.Left + dx, bounds.Right - dx);
                var y = bounds.Height <= 30 ? bounds.Top + dy : Math.Clamp(point.Y, bounds.Top + dy, bounds.Bottom - dy);
                if (i != 4) points.Add(new Point(x, y));
                var next = new Vector2((float)x, (float)y);
                if (Active && _locations[i] == next) continue;
                moved = true;
                _locations[i] = next;
                Canvas.SetLeft(_handles[i], x - 15);
                Canvas.SetTop(_handles[i], y - 15);
            }
            if (moved) _outline.Points = points;
            if (!Active) _popup.IsOpen = true;
        }
        finally { _updating = false; }
    }

    private bool OwnerVisible() => owner.IsLoaded && owner.XamlRoot == _target.XamlRoot;

    private Vector2 Local(PointerRoutedEventArgs e)
    {
        var point = _target.TransformToVisual(_root).Inverse.TransformPoint(e.GetCurrentPoint(_canvas).Position);
        return new((float)point.X, (float)point.Y);
    }

    private void Press(object sender, PointerRoutedEventArgs e)
    {
        var handle = (Button)sender;
        if (_disposed || _drag >= 0 || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        handle.Focus(FocusState.Pointer);
        if (handle.PointerCaptures?.Any(p => p.PointerId == e.Pointer.PointerId) != true &&
            !handle.CapturePointer(e.Pointer)) return;
        _pointer = e.Pointer.PointerId;
        _drag = (int)handle.Tag;
        _start = Local(e);
        _initial = _settings.Frame;
    }

    private void Move(object sender, PointerRoutedEventArgs e)
    {
        if (_disposed || _drag < 0 || e.Pointer.PointerId != _pointer) return;
        e.Handled = true;
        Adjust(_initial, _drag, Local(e) - _start);
    }

    private void Release(object sender, PointerRoutedEventArgs e)
    {
        if (_drag < 0 || e.Pointer.PointerId != _pointer) return;
        _drag = -1;
        ((Button)sender).ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void Key(object sender, KeyRoutedEventArgs e)
    {
        if (_disposed) return;
        if (e.Key == VirtualKey.Escape) { e.Handled = true; Dispose(); return; }
        var delta = e.Key switch
        {
            VirtualKey.Left => -Vector2.UnitX, VirtualKey.Right => Vector2.UnitX,
            VirtualKey.Up => -Vector2.UnitY, VirtualKey.Down => Vector2.UnitY, _ => Vector2.Zero
        };
        if (delta == Vector2.Zero) return;
        Adjust(_settings.Frame, (int)((Button)sender).Tag, delta);
        e.Handled = true;
    }

    private void Adjust(PortraitFrame frame, int handle, Vector2 delta)
    {
        _settings.Framing = frame.Adjust(_rest, View, _region, handle, delta);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_popup != null)
        {
            _target.LayoutUpdated -= Layout;
            _target.Unloaded -= Unloaded;
            if (_drag >= 0) _handles[_drag].ReleasePointerCaptures();
            _popup.IsOpen = false;
            _popup.Child = null;
            _popup = null;
        }
        // Release the inspector even if the component is kept alive in a scene cache.
        var notify = closed;
        closed = static () => { };
        owner = null!;
        notify();
    }
}
