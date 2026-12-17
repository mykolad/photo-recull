using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.ViewModels;
using PhotoRecull.Core;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.Views;

// TargetIndex is the target's place in the settings, or null for Google Photos.
public sealed partial class ConnectedServiceRow(string glyph, string name, string detail, string? folderPath = null, int? targetIndex = null)
    : ObservableObject
{
    public string Glyph => glyph;

    public string Name => name;

    public string? FolderPath => folderPath;

    public int? TargetIndex => targetIndex;

    public string ToolTip => folderPath ?? detail;

    public string Detail => IsNotReachable ? AppText.Strings.Get("Shell_NotReachable") : detail;

    public string AutomationName => $"{Name}, {Detail}";

    public int LatestCheck { get; set; }

    // Neither this nor IsNotReachable until the folder has been looked for.
    [ObservableProperty]
    public partial bool IsReachable { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Detail), nameof(AutomationName))]
    public partial bool IsNotReachable { get; set; }
}

public sealed partial class ShellPage : Page
{
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(5);
    private CancellationTokenSource? _toastTimer;

    public ShellPage()
    {
        InitializeComponent();
        Current = this;
        Navigation.SelectedItem = LibraryItem;
        RefreshConnectedServices();
        // Windows names its own Settings item, in Windows' language rather than the app's.
        Navigation.Loaded += (_, _) =>
        {
            if (Navigation.SettingsItem is NavigationViewItem settingsItem)
                settingsItem.Content = AppText.Strings.Get("Settings_Title");
        };
    }

    public static ShellPage? Current { get; private set; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is string toastMessage)
            ShowToast(toastMessage);
        _ = ShowCrashNoticeAsync();
#if DEBUG
        if (DebugScreenshot.RequestedCleanupStep() is { Step: "staged" or "staged-moveback" or "staged-preview" } stagedRequest)
            OpenStagedReview(stagedRequest.CleanupId);
        else if (DebugScreenshot.RequestedCleanupStep() is { } debugRequest)
            OpenCleanupFlow(new CleanupFlowRequest(debugRequest.CleanupId,
                AppServices.Database.LoadSettings().Targets));
        else if (DebugScreenshot.RequestedPage() == "settings")
            Navigation.Loaded += (_, _) => Navigation.SelectedItem = Navigation.SettingsItem;
        else if (DebugScreenshot.RequestedPage() is ['s', 'e', 't', 't', 'i', 'n', 'g', 's', ':', .. var targetNumber])
            Navigation.Loaded += (_, _) => { _settingsItemToShow = new SettingsItem(int.TryParse(targetNumber, System.Globalization.CultureInfo.InvariantCulture, out int index) ? index : null); Navigation.SelectedItem = Navigation.SettingsItem; };
        else if (DebugScreenshot.RequestedPage() == "history")
            Navigation.Loaded += (_, _) => ShowHistory();
#endif
    }

    private async Task ShowCrashNoticeAsync() =>
        CrashInfoBar.IsOpen = await CrashNotice.LastCrash is not null;

    private async void OnReportCrashClick(object sender, RoutedEventArgs e)
    {
        CrashInfoBar.IsOpen = false;
        await ReportProblemDialog.ShowAsync(XamlRoot);
    }

    public async void ShowToast(string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        _toastTimer?.Cancel();
        var timer = _toastTimer = new CancellationTokenSource();
        Toast.Severity = severity;
        Toast.Message = message;
        Toast.IsOpen = true;
        try
        {
            await Task.Delay(ToastDuration, timer.Token);
            Toast.IsOpen = false;
        }
        catch (TaskCanceledException)
        {
        }
    }

    public void RefreshConnectedServices()
    {
        var settings = AppServices.Database.LoadSettings();
        var rows = new List<ConnectedServiceRow>
        {
            new("", "Google Photos", AppServices.Google.IsSignedIn ? AppText.Strings.Get("Settings_SignedInTitle") : AppText.Strings.Get("Shell_SignInWhenPicking")),
        };
        rows.AddRange(settings.Targets.Select((t, index) =>
            new ConnectedServiceRow(TargetGlyph(t), t.Name, FolderNameOf(t.FolderPath), t.FolderPath, index)));
        ConnectedServicesList.ItemsSource = rows;
        CheckFolders();
    }

    private static string FolderNameOf(string folderPath) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(folderPath)) is { Length: > 0 } name ? name : folderPath;

    private void OnContentFrameNavigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e) => CheckFolders();

    // Again on each page, so a NAS or drive that comes and goes is shown as it is.
    private void CheckFolders()
    {
        foreach (var row in (ConnectedServicesList.ItemsSource as List<ConnectedServiceRow> ?? []).Where(row => row.FolderPath is not null))
            _ = CheckFolderAsync(row);
    }

    // A network folder that's gone can take a while to say so.
    private static async Task CheckFolderAsync(ConnectedServiceRow row)
    {
        int check = ++row.LatestCheck;
        bool exists = await Task.Run(() => Directory.Exists(row.FolderPath));
        // A slower, earlier check mustn't replace a newer answer.
        if (check != row.LatestCheck)
            return;
        row.IsReachable = exists;
        row.IsNotReachable = !exists;
    }

    // OneDrive's cloud for a folder it syncs, a NAS for a network folder, a folder otherwise.
    public static string TargetGlyph(TargetSettings target) =>
        SyncTargets.IsInOneDrive(target.FolderPath) ? ""
        : FileActions.IsNetworkFolder(target.FolderPath) ? ""
        : "";

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected && ContentFrame.CurrentSourcePageType != typeof(SettingsPage))
        {
            ContentFrame.Navigate(typeof(SettingsPage), _settingsItemToShow);
            _settingsItemToShow = null;
            return;
        }
        var page = args.IsSettingsSelected
            ? typeof(SettingsPage)
            : (args.SelectedItem as NavigationViewItem)?.Tag switch
            {
                "History" => typeof(HistoryPage),
                _ => typeof(LibraryPage),
            };
        // An open cleanup belongs under Library, so Library becoming selected
        // (e.g. when the view first loads) mustn't close it; clicking Library to
        // leave the cleanup is handled in OnNavigationItemInvoked.
        bool isCleanupOpenUnderLibrary = page == typeof(LibraryPage)
            && ContentFrame.CurrentSourcePageType == typeof(CleanupFlowPage);
        if (ContentFrame.CurrentSourcePageType != page && !isCleanupOpenUnderLibrary)
            ContentFrame.Navigate(page);
    }

    // Selecting Library while a cleanup is open doesn't change the selection, so
    // SelectionChanged doesn't fire; handle the click itself.
    private void OnNavigationItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == LibraryItem && ContentFrame.CurrentSourcePageType != typeof(LibraryPage))
            ShowLibrary();
    }

    public void ShowLibrary()
    {
        Navigation.SelectedItem = LibraryItem;
        ContentFrame.Navigate(typeof(LibraryPage));
        Navigation.IsPaneOpen = true;
    }

    // Rebuilds Library in place, without the page transition.
    public void RefreshLibrary() =>
        ContentFrame.Navigate(typeof(LibraryPage), null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());

    public void SetNavigationLocked(bool isLocked)
    {
        _isNavigationLocked = isLocked;
        LibraryItem.IsEnabled = HistoryItem.IsEnabled = !isLocked;
        for (int i = 0; ConnectedServicesList.TryGetElement(i) is { } element; i++)
            ((Control)element).IsEnabled = !isLocked;
        if (Navigation.SettingsItem is NavigationViewItem settingsItem)
            settingsItem.IsEnabled = !isLocked;
    }

    public void ShowHistory()
    {
        Navigation.IsPaneOpen = true;
        Navigation.SelectedItem = HistoryItem;
    }

    // WinUI allows one open ContentDialog; a quick second click on New cleanup
    // would otherwise try to open another one and throw.
    private bool _isNewCleanupDialogOpen;

    public async Task StartNewCleanupAsync()
    {
        if (_isNewCleanupDialogOpen)
            return;
        _isNewCleanupDialogOpen = true;
        try
        {
            var dialog = new NewCleanupDialog { XamlRoot = XamlRoot };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                OpenCleanupFlow(new CleanupFlowRequest(ExistingCleanupId: null, dialog.SelectedTargets, dialog.UsesTakeout));
        }
        finally
        {
            _isNewCleanupDialogOpen = false;
        }
    }

    public void OpenStagedReview(Guid cleanupId)
    {
        Navigation.SelectedItem = LibraryItem;
        ContentFrame.Navigate(typeof(StagedReviewPage), cleanupId);
    }

    public void OpenCleanupFlow(CleanupFlowRequest request)
    {
        Navigation.SelectedItem = LibraryItem;
        ContentFrame.Navigate(typeof(CleanupFlowPage), request);
    }

    public void CollapseNavigationPane() => Navigation.IsPaneOpen = false;

    private bool _isNavigationLocked;

    // Set while Settings opens from a Connected link, to show that item.
    private SettingsItem? _settingsItemToShow;

    private void OnConnectedServiceClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        var item = new SettingsItem(((ConnectedServiceRow)((Control)sender).Tag).TargetIndex);
        if (ContentFrame.Content is SettingsPage openSettings)
        {
            openSettings.Show(item);
            return;
        }
        _settingsItemToShow = item;
        Navigation.SelectedItem = Navigation.SettingsItem;
    }

    private void OnConnectedServicePrepared(Microsoft.UI.Xaml.Controls.ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args) =>
        ((Control)args.Element).IsEnabled = !_isNavigationLocked;

    private void OnPaneOpening(NavigationView sender, object args) =>
        ConnectedPanel.Visibility = Microsoft.UI.Xaml.Visibility.Visible;

    private void OnPaneClosing(NavigationView sender, NavigationViewPaneClosingEventArgs args) =>
        ConnectedPanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
}
