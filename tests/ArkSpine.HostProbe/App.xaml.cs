using OhMyLockScreen.Shared.Helpers.Serialization;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.UI.Xaml;

namespace OhMyLockScreen;

public sealed partial class App : Application
{
    internal static string? CurrentSentryUid => null;
    internal static bool TryNormalizeSentryUid(string? input, out string value)
    {
        value = "";
        return false;
    }

    internal static void Log(string line) => File.AppendAllText(
        Path.Combine(ApplicationData.Current.LocalFolder.Path, "report.txt"), $"{DateTime.Now:T} {line}\n");

    public App()
    {
        UnhandledException += (_, e) => Log("FAIL " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("FAIL " + e.ExceptionObject);
        Log("Starting isolated package test");
        UwpConfiguration.Initialize();
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Window.Current.Content = new ProbePage();
        Window.Current.Activate();
    }
}
