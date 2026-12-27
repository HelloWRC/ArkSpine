using System.Numerics;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Shared.Abstractions.Controls.Scene;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Models.Scene;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace OhMyLockScreen;

public sealed partial class ProbePage
{
    private async Task TestPortrait(IComponentsService service, ComponentSettings model, ComponentSettings operatorNode)
    {
        var inspector = service.CreateSettingsControl(model)!;
        var presenter = new ComponentPresenter { Settings = model, IsEditing = true, IsHitTestVisible = false };
        var host = new TestSceneHost();
        host.Children.Add(presenter);
        Live.Content = host;
        Inspector.Content = inspector;
        await Wait(() => presenter.Content is ComponentBase { IsLoaded: true } && inspector.IsLoaded, "portrait loaded");
        var component = (ComponentBase)presenter.Content;
        Require(Get<StackPanel>(inspector, "PortraitSection").Visibility == Visibility.Visible &&
            Get<Grid>(inspector, "ScaleSection").Visibility == Visibility.Collapsed &&
            Get<TextBlock>(component, "Status").Text.Contains("立绘"), "portrait inspector and placeholder");
        Invoke(Get<Button>(inspector, "Choose"));
        await Wait(() => Drawer.DrawerContent is UserControl { IsLoaded: true }, "portrait drawer");
        var drawer = (UserControl)Drawer.DrawerContent!;
        var rows = Get<ListView>(drawer, "Rows");
        await Wait(() => rows.Items.Count == 1, "portrait-only catalog");
        var row = rows.Items[0];
        drawer.GetType().GetMethod("ShowGroup", NonPublic)!.Invoke(drawer,
            [row.GetType().GetProperty("Group", NonPublic)!.GetValue(row)]);
        await Wait(() => rows.Items.Count == 1 && Value(rows.Items[0], "Preview") != null, "portrait thumbnail");
        drawer.GetType().GetMethod("Apply", NonPublic)!.Invoke(drawer,
            [rows.Items[0].GetType().GetProperty("Costume", NonPublic)!.GetValue(rows.Items[0])]);
        await Wait(() => !Drawer.IsDrawerOpen && Value(model.Settings!, "Selection") != null, "apply portrait");
        Require(await ((IComponentLoadState)component).LoadCompletion.WaitAsync(TimeSpan.FromSeconds(5)), "portrait first frame");
        var settings = model.Settings!;
        var actor = component.GetType().BaseType!.GetField("_actor", NonPublic)!.GetValue(component)!;
        Require((int)Value(Value(actor, "Mesh")!, "Count")! == 12, "portrait includes both original layers");
        Invoke(Get<Button>(inspector, "Cover"));
        await Wait(() => Value(settings, "Framing") is { } f && (bool)Value(f,"Cover")!, "cover preset");
        Require((bool)Value(Value(ConfigureFileHelper.CopyObject(model).Settings!, "Framing")!, "Cover")!, "portrait framing round trip");
        Invoke(Get<Button>(inspector, "ResetFrame"));
        await Wait(() => !(bool)Value(Value(settings, "Framing")!, "Cover")!, "reset framing");
        var type = inspector.GetType().BaseType!;
        object? Editor() => type.GetField("_editor", NonPublic)!.GetValue(inspector);
        void Open(string name)
        {
            var toggle = Get<ToggleButton>(inspector, name);
            toggle.IsChecked = true;
            type.GetMethod("OnEditMode", NonPublic)!.Invoke(inspector, [toggle, new RoutedEventArgs()]);
        }
        Open("EditFrame");
        await Wait(() => Editor() != null, "overlay on a non-hit-testable presenter");
        var first = Editor()!;
        var popup = (Popup)Field(first, "_popup")!;
        Require(popup.IsOpen && popup.XamlRoot == component.XamlRoot && popup.Child is Canvas { Children.Count: 6 }, "five handles on the active view");
        Open("EditRegion");
        Require(!popup.IsOpen && Editor() != null, "editing modes are exclusive");
        var editor = Editor()!;
        var handles = (Button[])Field(editor, "_handles")!;
        await Wait(() => handles[4].ActualWidth > 0, "handles arranged");
        var center = Canvas.GetLeft(handles[4]);
        presenter.RenderTransform = new TranslateTransform { X = 15 };

        await Wait(() => Math.Abs(Canvas.GetLeft(handles[4]) - center - 15) < 1, "handles track transform");
        var rotation = new CompositeTransform { CenterX = presenter.ActualWidth / 2, CenterY = presenter.ActualHeight / 2,
            Rotation = 15, ScaleX = .75, ScaleY = .75 };
        presenter.RenderTransform = rotation;
        var firstCorner = new Windows.Foundation.Point(presenter.ActualWidth * .25,
            (presenter.ActualHeight - presenter.ActualWidth * 1.03) / 2 + presenter.ActualWidth * 1.03 * .15);
        var expected = presenter.TransformToVisual(component.XamlRoot.Content).TransformPoint(firstCorner);
        await Wait(() => Math.Abs(Canvas.GetLeft(handles[0]) + 15 - expected.X) < 2, "rotated corner");
        Require(Math.Abs(Canvas.GetTop(handles[0]) + 15 - expected.Y) < 2, "portrait handles follow rotation, scale and pan");
        presenter.RenderTransform = null;
        await Wait(() => Math.Abs(Canvas.GetLeft(handles[4]) - center) < 1, "restore transform");
        var frame = Value(settings, "Framing")!;
        editor.GetType().GetMethod("Adjust", NonPublic)!.Invoke(editor, [frame, 4, new Vector2(25,0)]);
        await Wait(() => Math.Abs(Canvas.GetLeft(handles[4]) - center - 25) < 1, "region move");
        Invoke(Get<Button>(inspector, "ResetFrame"));
        await Task.Delay(80);
        Require((float)Value(Value(ConfigureFileHelper.CopyObject(model).Settings!, "Framing")!, "Left")! > .25f,
            "region offset retained across framing reset and scene copy");
        await Screenshot(Card, "portrait-settings.png");
        await Screenshot((FrameworkElement)((Popup)Field(editor, "_popup")!).Child, "portrait-overlay.png");
        presenter.IsEditing = false;
        await Wait(() => Editor() == null, "leaving edit mode hides overlay");
        presenter.IsHitTestVisible = true;
        var stage = Get<Grid>(component, "Stage");
        object? Hit()
        {
            var pt = stage.TransformToVisual(null).TransformPoint(new(stage.ActualWidth / 2, stage.ActualHeight / 2));
            return component.GetType().BaseType!.GetMethod("HitOperator", NonPublic)!.Invoke(component, [pt, null]);
        }
        await Wait(() => ReferenceEquals(Hit(), component), "runtime portrait hit");
        Get<CheckBox>(inspector, "Interaction").IsChecked = false;
        await Wait(() => Hit() == null, "disabled portrait passes input");
        Require(Hit() == null, "portrait interaction toggle");
        var rear = new ComponentPresenter { Settings = ConfigureFileHelper.CopyObject(operatorNode) };
        host.Children.Insert(0, rear);
        await Wait(() => rear.Content is ComponentBase op && Field(op, "_surface") != null, "rear operator load");
        // Put the rear toy's visible body at the portrait's center.
        var rearStage = Get<Grid>((ComponentBase)rear.Content, "Stage");
        var offset = rearStage.TransformToVisual(stage).TransformPoint(new(rearStage.ActualWidth / 2, 130));
        rear.RenderTransform = new TranslateTransform { X = stage.ActualWidth / 2 - offset.X, Y = stage.ActualHeight / 2 - offset.Y };
        await Wait(() => ReferenceEquals(Hit(), rear.Content), "pass through portrait to operator");
        Get<CheckBox>(inspector, "Interaction").IsChecked = true;
        await Wait(() => ReferenceEquals(Hit(), component), "portrait above operator");
        Require(ReferenceEquals(Hit(), component), "mixed layers select topmost interactive component");
        var thumbnail = new TestSceneHost { SkipVideoPlayback = true };
        var capture = new ComponentPresenter { Settings = ConfigureFileHelper.CopyObject(model) };
        thumbnail.Children.Add(capture);
        Live.Content = thumbnail;
        await Wait(() => capture.Content is ComponentBase view && Get<Image>(view,"Thumbnail").Source != null, "portrait cache thumbnail");
        await Screenshot(Preview, "portrait-thumbnail.png");
        Require(await ((IComponentLoadState)capture.Content).LoadCompletion, "portrait snapshot from cache");
    }
}
