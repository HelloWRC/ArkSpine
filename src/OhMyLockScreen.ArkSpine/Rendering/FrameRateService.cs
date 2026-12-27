using System.Diagnostics;
using ArkSpine.Core.Playback;
using Windows.Storage;
using Windows.System.Power;

namespace OhMyLockScreen.ArkSpine.Rendering;

/// <summary>One power subscription per host. UI threads only read the published snapshot on each frame.</summary>
internal sealed class FrameRateService : IDisposable
{
    private const string AcKey = Plugin.Id + ".FrameRate.PluggedIn";
    private const string BatteryKey = Plugin.Id + ".FrameRate.OnBattery";
    private readonly ApplicationData _data = ApplicationData.Current;
    private readonly object _sync = new();
    private volatile FrameRates _rates = FrameRates.Defaults;
    private volatile bool _pluggedIn = true;

    public FrameRateService()
    {
        // Hosts without notification support can still refresh on activation.
        TrySystemCall(() => _data.DataChanged += OnDataChanged);
        TrySystemCall(() => PowerManager.PowerSupplyStatusChanged += OnPowerChanged);
        Refresh();
    }

    public FrameRates Rates => _rates;
    public FrameRate Active => _rates.ForSupply(_pluggedIn);

    public void Refresh()
    {
        ReadPreferences();
        ReadPower();
    }

    public void SetRate(bool pluggedIn, FrameRate rate)
    {
        if (!Enum.IsDefined(rate)) throw new ArgumentOutOfRangeException(nameof(rate));
        var key = pluggedIn ? AcKey : BatteryKey;
        _data.LocalSettings.Values[key] = (int)rate;
        ReadPreferences();
        // Notify other app instances, including an open desktop preview.
        TrySystemCall(_data.SignalDataChanged);
    }

    private static void TrySystemCall(Action action)
    {
        try { action(); }
        catch (Exception error) { Debug.WriteLine(error); }
    }

    private void ReadPreferences() => TrySystemCall(() =>
    {
        lock (_sync)
        {
            var values = _data.LocalSettings.Values;
            values.TryGetValue(AcKey, out var ac);
            values.TryGetValue(BatteryKey, out var battery);
            _rates = FrameRates.FromStorage(ac, battery);
        }
    });

    private void ReadPower()
    {
        try { UpdateSupply(PowerManager.PowerSupplyStatus); }
        catch (Exception error) { Debug.WriteLine(error); }
    }

    // A connected supply can be inadequate, and a full battery may not be charging.
    private void UpdateSupply(PowerSupplyStatus supply) => _pluggedIn = supply != PowerSupplyStatus.NotPresent;
    private void OnPowerChanged(object? sender, object args) => ReadPower();
    private void OnDataChanged(ApplicationData sender, object args) => ReadPreferences();

    public void Dispose()
    {
        TrySystemCall(() => PowerManager.PowerSupplyStatusChanged -= OnPowerChanged);
        TrySystemCall(() => _data.DataChanged -= OnDataChanged);
    }
}
