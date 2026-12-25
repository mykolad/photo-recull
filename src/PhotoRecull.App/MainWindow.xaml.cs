using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using Windows.Graphics;

namespace PhotoRecull.App;

public sealed partial class MainWindow : Window
{
    private const int DesignWidth = 1280;
    private const int DesignHeight = 800;
    private const int MinimumWidth = 960;
    private const int MinimumHeight = 600;

    public MainWindow()
    {
        InitializeComponent();
        // The content only: the title bar stays where Windows draws the window's buttons.
        if (AppLanguage.IsRightToLeft)
            RootFrame.FlowDirection = CrashInfoBar.FlowDirection = FlowDirection.RightToLeft;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        SizeToDesignSize();
        AppWindow.Closing += OnClosing;
        Closed += (_, _) => CrashNotice.EndSession();
        CrashNotice.WatchForEndOfWindowsSession(Handle);
        _ = ShowCrashNoticeAsync();

#if DEBUG
        DebugScreenshot.CaptureIfRequested(this, RootGrid);
#endif
    }

    public IntPtr Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private bool _isCloseConfirmed;
    private bool _isClosing;
    private bool _wasBroughtBack;
    private static readonly TimeSpan LongestBackupWait = TimeSpan.FromSeconds(15);

    // Closing mid-run is the usual way a run gets cut off; the run log covers the
    // rest (crashes, power loss), but asking first avoids most of it.
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!AppServices.IsRunInProgress || _isCloseConfirmed)
        {
            if (AppServices.Backup.IsOn)
            {
                args.Cancel = true;
                await CloseOnceBackedUpAsync();
            }
            return;
        }
        args.Cancel = true;
        var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = AppText.Strings.Get("CloseDuringRun_Title"),
            Content = AppText.Strings.Get("CloseDuringRun_Text"),
            PrimaryButtonText = AppText.Strings.Get("CloseDuringRun_Close"),
            CloseButtonText = AppText.Strings.Get("CloseDuringRun_KeepGoing"),
            DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Close,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        try
        {
            if (await dialog.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary)
                return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Another dialog (a confirmation) is already open; it has to be answered first.
            return;
        }
        _isCloseConfirmed = true;
        Close();
    }

    // The window goes at once; the library's last changes are saved behind it.
    private async Task CloseOnceBackedUpAsync()
    {
        if (_isClosing)
            return;
        _isClosing = true;
        _wasBroughtBack = false;
        AppWindow.Hide();
        await Task.WhenAny(AppServices.Backup.SaveAsync(), Task.Delay(LongestBackupWait));
        _isClosing = false;
        // Opened again meanwhile: that start handed over to this window.
        if (!_wasBroughtBack)
            Close();
    }

    private async Task ShowCrashNoticeAsync() =>
        CrashInfoBar.IsOpen = await CrashNotice.LastCrash is not null;

    private async void OnReportCrashClick(object sender, RoutedEventArgs e)
    {
        CrashInfoBar.IsOpen = false;
        await ReportProblemDialog.ShowAsync(Content.XamlRoot);
    }

    public void ShowStartPage(string? toastMessage = null)
    {
        if (AppServices.Database.LoadSettings().SetupCompletedAt is null)
            RootFrame.Loaded += SetUpOnceLoaded;
        else if (AppServices.Backup.IsOn)
            RootFrame.Loaded += ShowOnceLoaded;
        else
            ShowShell(toastMessage);

        // A dialog can only show once the window's content has loaded.
        async void ShowOnceLoaded(object sender, RoutedEventArgs e)
        {
            RootFrame.Loaded -= ShowOnceLoaded;
            await ShowShellOnceUpToDateAsync(toastMessage);
        }

        async void SetUpOnceLoaded(object sender, RoutedEventArgs e)
        {
            RootFrame.Loaded -= SetUpOnceLoaded;
            await CarryOnFromBackupOrSetUpAsync();
        }
    }

    // A library backed up before is used at once; Settings has a way to start with an empty
    // one. Setup still offers a backup that takes too long to read, or that couldn't be used.
    private async Task CarryOnFromBackupOrSetUpAsync()
    {
        CheckingBackupPanel.Visibility = Visibility.Visible;
        string? problem = null;
        // All of it is on this PC after this: the rest waits for no OneDrive or network.
        var fetch = AppServices.Backup.FetchToTakeUnaskedAsync();
        if (await Task.WhenAny(fetch, Task.Delay(LongestBackupWait)) != fetch)
        {
            _ = DisposeOnceFetchedAsync();
        }
        else if (await fetch is { } fetched)
        {
            using (fetched)
            {
                if (await AppServices.Backup.RestoreFetchedAsync(fetched))
                {
                    var restored = await LibraryBackupDialogs.FinishRestoringAsync(Content.XamlRoot, fetched.Info);
                    CheckingBackupPanel.Visibility = Visibility.Collapsed;
                    ShowShell(restored);
                    return;
                }
            }
            problem = AppServices.Backup.ProblemText;
        }
        CheckingBackupPanel.Visibility = Visibility.Collapsed;
        ShowSetup(problem);

        async Task DisposeOnceFetchedAsync() => (await fetch)?.Dispose();
    }

    public void ShowSetup(string? backupProblem = null) => RootFrame.Navigate(typeof(SetupPage), backupProblem);

    // Before anything can change the library: another PC may have a newer one. A folder that
    // doesn't answer (OneDrive offline) doesn't keep the app from starting.
    private async Task ShowShellOnceUpToDateAsync(string? toastMessage)
    {
        CheckingBackupPanel.Visibility = Visibility.Visible;
        var check = AppServices.Backup.CheckAsync();
        string? restored = null;
        if (await Task.WhenAny(check, Task.Delay(LongestBackupWait)) == check)
            restored = await LibraryBackupDialogs.BringUpToDateAsync(Content.XamlRoot, await check);
        CheckingBackupPanel.Visibility = Visibility.Collapsed;
        ShowShell(restored ?? toastMessage);
        AppServices.Backup.TellOnce();
    }

    public void ShowShell(string? toastMessage = null)
    {
        RootFrame.Navigate(typeof(ShellPage), toastMessage);
        AppServices.Backup.KeepSaved();
    }

    public void ShowRangeInTitle(string? rangeLabel)
    {
        Title = rangeLabel is null ? "PhotoRecull" : $"PhotoRecull — {rangeLabel}";
        TitleText.Text = Title;
    }

    public void BringToFront()
    {
        if (_isClosing)
        {
            _wasBroughtBack = true;
            AppWindow.Show();
        }
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    private void SizeToDesignSize()
    {
        // AppWindow sizes are in physical pixels, so scale the design size by the
        // monitor's DPI to get the intended 1280×800 at any display scaling.
        double scale = GetDpiForWindow(Handle) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(DesignWidth * scale), (int)(DesignHeight * scale)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(MinimumWidth * scale);
            presenter.PreferredMinimumHeight = (int)(MinimumHeight * scale);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
