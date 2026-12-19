using Microsoft.UI.Xaml;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;

namespace PhotoRecull.App;

public partial class App : Application
{
    public static MainWindow MainWindow { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
#if DEBUG
        if (DebugScreenshot.RequestedTheme() is { } theme)
            RequestedTheme = theme;
#endif
        UnhandledException += (_, e) => CrashNotice.Record(e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // A run cut off last time (crash, power loss) is finished from what it recorded.
        int interruptedRuns = AppServices.Database.FinishInterruptedRuns();
        MainWindow = new MainWindow();
        MainWindow.ShowStartPage(interruptedRuns > 0
            ? AppText.Strings.Get("Toast_RunInterrupted")
            : null);
        MainWindow.Activate();
#if DEBUG
        DebugScreenshot.CrashIfRequested();
#endif
    }

    // Called on a background thread when a second launch hands over to this one.
    public static void BringMainWindowToFront() =>
        MainWindow?.DispatcherQueue.TryEnqueue(() => MainWindow.BringToFront());
}
