using System.Diagnostics;
using ArkSpine.Core.Playback;
using FluentIcons.Common;
using OhMyLockScreen.ArkSpine.Rendering;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.ArkSpine;

[SettingsPageInfo(Plugin.Id + ".settingsPage", "ArkSpine", Icon.Person)]
public sealed partial class ArkSpineSettingsPage : SettingsPageBase
{
    private static readonly FrameRate[] Choices = [FrameRate.Fps30, FrameRate.Fps60, FrameRate.Display];
    private FrameRateService? _service;
    private bool _reading;

    public ArkSpineSettingsPage() => InitializeComponent();

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        _service = IAppHost.GetRequiredService<FrameRateService>();
        _service.Refresh();
        ShowRates(_service.Rates);
    }

    private void ShowRates(FrameRates rates)
    {
        _reading = true;
        try
        {
            PluggedIn.SelectedIndex = Array.IndexOf(Choices, rates.PluggedIn);
            OnBattery.SelectedIndex = Array.IndexOf(Choices, rates.OnBattery);
        }
        finally { _reading = false; }
    }

    private void OnRateChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_reading || _service == null || sender is not ComboBox box ||
            (uint)box.SelectedIndex >= Choices.Length) return;
        try
        {
            _service.SetRate(box == PluggedIn, Choices[box.SelectedIndex]);
            SaveError.IsOpen = false;
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            ShowRates(_service.Rates);
            SaveError.IsOpen = true;
        }
    }
}
