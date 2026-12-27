using ArkSpine.Core.Catalog;
using ArkSpine.Core.Playback;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Attributes.Serialization;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.ArkSpine;

public sealed record ModelChoice(string Key, string OperatorKey, string Name, string Outfit, Behavior[] Actions);
public sealed record VoiceBinding(string Key, string Language, string Id, string Format, bool InScene);

[AutoJsonTypeName(Plugin.Id + ".settings")]
[Bindable]
public sealed partial class OperatorSettings : ObservableObject, IComponentSettings
{
    [ObservableProperty] private ModelChoice? _selection;
    [ObservableProperty] private bool _interactionEnabled = true;
    public PortraitFrame? Framing
    {
        get;
        set => SetProperty(ref field, value?.Validated());
    }

    private static readonly PortraitFrame DefaultFrame = new();
    internal PortraitFrame Frame => Framing ?? DefaultFrame;
    internal event Action<PortraitEditor?, bool>? EditRequested;
    internal void Edit(PortraitEditor? editor, bool region) => EditRequested?.Invoke(editor, region);

    [ObservableProperty] private bool _automatic = true;
    [ObservableProperty] private Behavior _fixedAction = Behavior.Idle;
    [ObservableProperty] private bool _allowWalk = true;
    [ObservableProperty] private bool _allowSit = true;
    [ObservableProperty] private bool _allowSleep = true;
    [ObservableProperty] private bool _allowSpecial = true;
    [ObservableProperty] private bool _voiceEnabled = true;
    [ObservableProperty] private string _language = "CN";
    [ObservableProperty] private VoiceBinding[] _recordings = [];

    public double ScalePercent
    {
        get;
        set => SetProperty(ref field, Actor.ClampScale(value));
    } = Actor.DefaultScalePercent;

    public double Activity
    {
        get;
        set => SetProperty(ref field, double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 50);
    } = 50;

    public double Volume
    {
        get;
        set => SetProperty(ref field, double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 65);
    } = 65;

    internal BehaviorOptions Playback => new(Automatic ? Behavior.Automatic : FixedAction, (int)Activity,
        AllowWalk, AllowSit, AllowSleep, AllowSpecial);

    // Drawer preparation precedes Selection. Keep this transient state out of scene history.
    internal event Action? PreparationChanged;
    internal bool PreparingModel
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            PreparationChanged?.Invoke();
        }
    }

    internal VoiceBinding? Recording => Recordings?.FirstOrDefault(r => r != null && r.Key == Selection?.Key &&
        r.Language == Language);

    internal void SetRecording(VoiceBinding? replacement)
    {
        var kept = (Recordings ?? []).Where(r => r != null && (r.Key != Selection?.Key || r.Language != Language));
        Recordings = replacement == null ? kept.ToArray() : [.. kept, replacement];
    }

    private WeakReference<ModelData>? _loaded;
    private string? _loadedKey;
    internal ModelData? TryGetPrepared(string key) =>
        key == _loadedKey && _loaded != null && _loaded.TryGetTarget(out var data) ? data : null;

    internal void Select(Costume item, ModelData data)
    {
        var actions = Actions.Fixed.Where(data.Animations.Has).ToArray();
        _loadedKey = item.Key;
        _loaded = new(data);
        if (!actions.Contains(FixedAction)) FixedAction = Behavior.Idle;
        Selection = new(item.Key, item.OperatorKey, item.Name, item.Outfit, actions);
    }
}

internal static class Actions
{
    public static readonly Behavior[] Fixed = [Behavior.Idle, Behavior.Walk, Behavior.Sit, Behavior.Sleep, Behavior.Special];

    public static string Label(Behavior value) => value switch
    {
        Behavior.Automatic => "自动活动", Behavior.Idle => "待机", Behavior.Walk => "游走",
        Behavior.Sit => "坐下", Behavior.Sleep => "睡眠", Behavior.Special => "特殊动作",
        _ => "互动"
    };
}
