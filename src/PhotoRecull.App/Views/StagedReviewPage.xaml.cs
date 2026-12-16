using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

public sealed partial class StagedReviewPage : Page
{
    public StagedReviewPage()
    {
        InitializeComponent();
        DangerAccent.ApplyTo(DeleteAllButton.Resources);
        KeyDown += (_, e) => PreviewOverlay.HandleKey(e);
    }

    public StagedReviewViewModel ViewModel { get; private set; } = null!;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = new StagedReviewViewModel((Guid)e.Parameter);
        ViewModel.AllHandled += (_, _) =>
        {
            ShellPage.Current?.ShowLibrary();
            ShellPage.Current?.ShowToast($"{NowFinishedMessage()} {ViewModel.ResultMessage}");
        };
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(StagedReviewViewModel.IsActing))
                ShellPage.Current?.SetNavigationLocked(ViewModel.IsActing);
        };
        Bindings.Update();
        await ViewModel.LoadAsync();
#if DEBUG
        if (Services.DebugScreenshot.RequestedCleanupStep() is { Step: "staged-moveback" })
            await ViewModel.MoveAllBackCommand.ExecuteAsync(null);
        if (Services.DebugScreenshot.RequestedCleanupStep() is { Step: "staged-preview" })
            ViewModel.Days.FirstOrDefault()?.Tiles.FirstOrDefault()?.OpenPreviewCommand.Execute(null);
#endif
    }

    private string NowFinishedMessage() => ViewModel.KeptEverything
        ? AppText.Strings.Format("Result_NowKeptEverything", ViewModel.Title)
        : AppText.Strings.Format("Result_NowDone", ViewModel.Title);

    // The photo Preview was opened from was moved back, or is drawn again.
    private void OnPreviewFocusLost(object? sender, object? openedFrom)
    {
        if (!MoveAllBackButton.Focus(FocusState.Programmatic))
            (FocusManager.FindFirstFocusableElement(this) as Control)?.Focus(FocusState.Programmatic);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => ViewModel.Close();

    private void OnBackToLibraryClick(object sender, RoutedEventArgs e) => ShellPage.Current?.ShowLibrary();

    // WinUI allows one open ContentDialog; a quick second click would otherwise throw.
    private bool _isConfirming;

    private async void OnDeleteAllClick(object sender, RoutedEventArgs e)
    {
        if (_isConfirming)
            return;
        _isConfirming = true;
        try
        {
            // The free trial's one cleanup, or a bought copy; after a refund, another
            // cleanup's staged photos ask to buy first (StoreLicense).
            if (!await ViewModel.MayDeleteAsync(id => PurchaseDialog.AllowActAsync(XamlRoot, id,
                new PurchaseFor(ViewModel.Title, ViewModel.Photos.Sum(p => p.Photo.SizeBytes)))))
                return;
            var thumbnails = ViewModel.Days.SelectMany(d => d.Tiles).Select(t => t.Photo.StagedPath).ToList();
            var dialog = new DeleteDialog(XamlRoot, ViewModel.Photos.Count, thumbnails, keptByUserCount: 0,
                nasRecycleBins: new Dictionary<Core.Settings.TargetSettings, string?>(), offersReviewFolder: false, ViewModel.PhotosPerTarget());
            if (await dialog.ChooseAsync() == DeleteChoice.Delete)
                await ViewModel.DeleteAllAsync();
        }
        finally
        {
            _isConfirming = false;
        }
    }

    private void OnOpenFolderClick(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs args) =>
        _ = ViewModel.OpenFolderCommand.ExecuteAsync(null);

    // Each tile as wide and as tall (4:3) as in Review, at the window's width.
    private const double TileMinWidth = 150, TileSpacing = 10, SideMargins = 80;

    private void OnTimelineSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = TimelineScroller.ActualWidth - SideMargins;
        if (width <= 0)
            return;
        int columns = Math.Clamp((int)((width + TileSpacing) / (TileMinWidth + TileSpacing)), 1, 6);
        double columnWidth = (width - (columns - 1) * TileSpacing) / columns;
        ViewModel.Layout.ColumnWidth = columnWidth;
        ViewModel.Layout.Columns = columns;
        ViewModel.Layout.ImageHeight = Math.Round(columnWidth * 3 / 4);
    }

    // Move back shows while the pointer is over a photo or focus is in it. Touch and pen
    // have no hover, so once one is seen, Move back shows on every photo.
    private void OnTilePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StagedTileViewModel tile } element)
            return;
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
        {
            tile.Layout.ShowsKeepAlways = true;
            return;
        }
        tile.IsPointerOver = true;
        ZoomPhoto(element, zoomIn: true);
    }

    private void OnTilePointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StagedTileViewModel tile } element)
            return;
        tile.IsPointerOver = false;
        ZoomPhoto(element, zoomIn: false);
    }

    private void OnTileGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StagedTileViewModel tile })
            tile.IsFocusWithin = true;
    }

    // Focus moving from the photo to its Move back button stays within the tile.
    private void OnTileLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StagedTileViewModel tile } element)
            return;
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (focused is not null && focused != element)
            focused = VisualTreeHelper.GetParent(focused);
        tile.IsFocusWithin = focused is not null;
    }

    private static void ZoomPhoto(FrameworkElement tile, bool zoomIn)
    {
        if (FindImage(tile) is not { } image)
            return;
        if (zoomIn && (!Services.SystemLook.AnimationsEnabled || Services.SystemLook.IsHighContrast))
            return;
        image.CenterPoint = new System.Numerics.Vector3((float)image.ActualWidth / 2, (float)image.ActualHeight / 2, 0);
        image.Scale = zoomIn ? new System.Numerics.Vector3(1.04f) : System.Numerics.Vector3.One;
    }

    private static Image? FindImage(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Image image)
                return image;
            if (FindImage(child) is { } nested)
                return nested;
        }
        return null;
    }
}
