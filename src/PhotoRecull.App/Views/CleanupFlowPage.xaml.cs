using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;
using PhotoRecull.Core.Library;
using FocusManager = Microsoft.UI.Xaml.Input.FocusManager;
using VirtualKey = Windows.System.VirtualKey;

namespace PhotoRecull.App.Views;

public sealed partial class CleanupFlowPage : Page
{
    public CleanupFlowPage()
    {
        InitializeComponent();
        // The flow needs the width, so the pane collapses to icons while it's open.
        Loaded += (_, _) => ShellPage.Current?.CollapseNavigationPane();
        KeyDown += OnPreviewKeyDown;
        FlowHeader.SizeChanged += (_, _) => PlaceStepper();
        ActualThemeChanged += (_, _) => OnLookChanged();
        // A contrast theme changes the system colors; HighContrastChanged needs a CoreWindow.
        _systemColors.ColorValuesChanged += OnSystemColorsChanged;
        Unloaded += (_, _) => _systemColors.ColorValuesChanged -= OnSystemColorsChanged;
    }

    private readonly Windows.UI.ViewManagement.UISettings _systemColors = new();

    // Raised off the UI thread.
    private void OnSystemColorsChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(OnLookChanged);

    public CleanupFlowViewModel ViewModel { get; private set; } = null!;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = new CleanupFlowViewModel((CleanupFlowRequest)e.Parameter);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.TitleChanged += (_, _) => App.MainWindow.ShowRangeInTitle(ViewModel.Title);
        ViewModel.BackToLibraryRequested += (_, _) => ShellPage.Current?.ShowLibrary();
        Bindings.Update();

        App.MainWindow.ShowRangeInTitle(ViewModel.Title);
        Stepper.CurrentStepIndex = (int)ViewModel.Step;
#if DEBUG
        if (Services.DebugScreenshot.RequestedCleanupStep() is { } debugRequest)
        {
            _ = DriveToDebugStepAsync(debugRequest.Step);
            return;
        }
#endif
        ViewModel.Start();
    }

#if DEBUG
    private async Task DriveToDebugStepAsync(string step)
    {
        await Services.DebugScreenshot.DriveFlowToStepAsync(ViewModel, step);
        // Pressing Stage, as a person would: a trial whose free cleanup is another one
        // (PHOTORECULL_SIMULATE_TRIAL=1) gets the purchase prompt.
        if (step == "purchase")
            OnStageClick(this, new RoutedEventArgs());
        if (step == "change-range")
            OnChangeRangeClick(this, new RoutedEventArgs());
        if (step == "delete-dialog")
            OnDeleteClick(this, new RoutedEventArgs());
    }
#endif

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.CancelRunningWork();
        App.MainWindow.ShowRangeInTitle(null);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanupFlowViewModel.Step))
        {
            Stepper.CurrentStepIndex = (int)ViewModel.Step;
            if (ViewModel.IsDoneStep)
                PopDoneBadge();
        }
        if (e.PropertyName == nameof(CleanupFlowViewModel.ShowsYearSoFar) && ViewModel.YearSoFar is { } yearSoFar)
            YearSoFarChart.Show(yearSoFar.Bars, ViewModel.ThisCleanupsBar);
        if (e.PropertyName == nameof(CleanupFlowViewModel.FreedBytes))
        {
            CountFreedUpTo(ViewModel.FreedBytes);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, ViewModel.FadeDeletedPhotos);
        }
        // The header can keep its size while what's in it grows: a new pick's date range
        // as the title, Discard and Change range shown, another step's label.
        if (e.PropertyName is nameof(CleanupFlowViewModel.Step) or nameof(CleanupFlowViewModel.Title)
            or nameof(CleanupFlowViewModel.CanDiscard) or nameof(CleanupFlowViewModel.IsReviewStep))
            DispatcherQueue.TryEnqueue(PlaceStepper);
        if (e.PropertyName == nameof(CleanupFlowViewModel.Review))
        {
            if (ViewModel.Review is { } review)
            {
                review.PropertyChanged += OnReviewPropertyChanged;
                UpdateTileLayout(review);
            }
            // A note closed in an earlier review comes back with new results.
            GapInfoBar.IsOpen = ViewModel.Review?.GapMessage is not null;
        }
    }

    // ---------------------------------------------------------------- Done

    private static readonly TimeSpan CountUpDuration = TimeSpan.FromSeconds(1.3);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _countUpTimer;
    private long _freedShown;

    private void PopDoneBadge()
    {
        if (!Services.SystemLook.AnimationsEnabled)
            return;
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        foreach (var property in (string[])["ScaleX", "ScaleY"])
        {
            var pop = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = 0.4,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(350),
                EasingFunction = new Microsoft.UI.Xaml.Media.Animation.BackEase { Amplitude = 0.4, EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            };
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(pop, DoneBadgeScale);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(pop, property);
            storyboard.Children.Add(pop);
        }
        storyboard.Begin();
    }

    // From what's shown to the new total (a retry of busy files adds to it), easing out.
    private void CountFreedUpTo(long freedBytes)
    {
        _countUpTimer?.Stop();
        long from = _freedShown;
        if (!Services.SystemLook.AnimationsEnabled || freedBytes <= from)
        {
            ShowFreed(freedBytes, freedBytes);
            return;
        }
        var started = DateTime.UtcNow;
        _countUpTimer = DispatcherQueue.CreateTimer();
        _countUpTimer.Interval = TimeSpan.FromMilliseconds(16);
        _countUpTimer.Tick += (timer, _) =>
        {
            double progress = Math.Min(1, (DateTime.UtcNow - started) / CountUpDuration);
            double eased = 1 - Math.Pow(1 - progress, 3);
            ShowFreed(from + (long)((freedBytes - from) * eased), freedBytes);
            if (progress >= 1)
                timer.Stop();
        };
        _countUpTimer.Start();
    }

    private void ShowFreed(long bytes, long finalBytes)
    {
        _freedShown = bytes;
        FreedCountText.Text = Core.FileSizeText.FormatCountingUp(bytes, finalBytes);
    }

    // The stepper sits beside the title while both fit, else on a row of its own under it;
    // in a narrow window only the current step keeps its label.
    private void PlaceStepper()
    {
        double width = FlowHeader.ActualWidth;
        if (width == 0)
            return;
        Stepper.ShowsOnlyCurrentLabel = width < 900;
        Stepper.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var title = (FrameworkElement)FlowHeader.Children[0];
        title.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        bool fitsBeside = title.DesiredSize.Width + Stepper.DesiredSize.Width + 16 + FlowHeader.Padding.Left + FlowHeader.Padding.Right <= width;
        Grid.SetRow(Stepper, fitsBeside ? 0 : 1);
        Grid.SetColumn(Stepper, fitsBeside ? 1 : 0);
        Stepper.HorizontalAlignment = fitsBeside ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    }

    private Control? _focusedBeforePreview;
    private ReviewTileViewModel? _previewOpenedFrom;

    // The preview acts as a modal: focus moves into it when it opens and goes back
    // to where it was (usually the photo that opened it) when it closes.
    private void OnReviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // An Undo that makes files from the gap days go again brings back a closed note, now a warning.
        if (e.PropertyName == nameof(ReviewViewModel.IsGapWarning) && sender is ReviewViewModel { IsGapWarning: true })
            GapInfoBar.IsOpen = true;
        if (e.PropertyName != nameof(ReviewViewModel.IsPreviewOpen) || sender is not ReviewViewModel review)
            return;
        if (review.IsPreviewOpen)
        {
            if (_focusedBeforePreview is null)
            {
                _focusedBeforePreview = FocusManager.GetFocusedElement(XamlRoot) as Control;
                _previewOpenedFrom = _focusedBeforePreview?.DataContext as ReviewTileViewModel;
            }
            DispatcherQueue.TryEnqueue(() => ClosePreviewButton.Focus(FocusState.Programmatic));
        }
        else
        {
            var (restore, tile) = (_focusedBeforePreview, _previewOpenedFrom);
            (_focusedBeforePreview, _previewOpenedFrom) = (null, null);
            // Low priority: after the photos are laid out again, if the filter changed.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => RestoreFocusAfterPreview(restore, tile));
        }
    }

    // Following the deciding photo can switch the filter to All, which builds the photos
    // again: the control focused before may be gone, so the photo that opened Preview is
    // found again, or else focus goes to the filters.
    private void RestoreFocusAfterPreview(Control? focusedBefore, ReviewTileViewModel? openedFrom)
    {
        if (focusedBefore is { IsLoaded: true } && (openedFrom is null || ReferenceEquals(focusedBefore.DataContext, openedFrom)))
        {
            focusedBefore.Focus(FocusState.Programmatic);
            return;
        }
        var photoButton = openedFrom is null ? null : FindChild<Button>(ReviewTimelineScroller,
            b => ReferenceEquals(b.DataContext, openedFrom) && ReferenceEquals(b.Command, openedFrom.OpenPreviewCommand));
        if (photoButton is not null)
        {
            photoButton.StartBringIntoView();
            photoButton.Focus(FocusState.Programmatic);
        }
        else if (FocusManager.FindFirstFocusableElement(ReviewFilterBar) is Control filter)
            filter.Focus(FocusState.Programmatic);
    }

    // ---------------------------------------------------------------- Review

    private void OnReviewFilterChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string name } && Enum.TryParse<ReviewFilter>(name, out var filter))
            ViewModel.Review?.ShowFilter(filter);
    }

    // The filter sits beside the headline while both fit, else on a row of its own under it.
    private void OnReviewSummarySizeChanged(object sender, SizeChangedEventArgs e) =>
        PlaceBesideOrUnder(ReviewSummary, ReviewHeadline, ReviewFilterBar, e.NewSize.Width, HorizontalAlignment.Left);

    // The buttons sit beside the text while both fit, else under it on the right.
    private void OnReviewCommandBarSizeChanged(object sender, SizeChangedEventArgs e) =>
        PlaceBesideOrUnder(ReviewCommandBar, (FrameworkElement)ReviewCommandBar.Children[0], ReviewCommandButtons, e.NewSize.Width, HorizontalAlignment.Right);

    private static void PlaceBesideOrUnder(Grid grid, FrameworkElement text, FrameworkElement side, double width, HorizontalAlignment alignmentUnder)
    {
        var unlimited = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        text.Measure(unlimited);
        side.Measure(unlimited);
        // The text may wrap, so it needs only a reasonable share of the row to sit beside.
        bool fitsBeside = Math.Min(text.DesiredSize.Width, 320) + grid.ColumnSpacing + side.DesiredSize.Width <= width;
        Grid.SetRow(side, fitsBeside ? 0 : 1);
        Grid.SetColumn(side, fitsBeside ? 1 : 0);
        side.HorizontalAlignment = fitsBeside ? HorizontalAlignment.Right : alignmentUnder;
    }

    // Photos are 4:3 at the width of a column: as many columns of at least 150 px as fit, six at most,
    // like the UniformGridLayout that places them.
    private void OnReviewTimelineSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel.Review is { } review)
            UpdateTileLayout(review);
    }

    // Each segment is inset by a burst's padding and border (XamlFunctions.BurstPadding).
    private const double TileMinWidth = 150, TileSpacing = 10, TimelineSideMargins = 80, SegmentInsets = 22;

    private void UpdateTileLayout(ReviewViewModel review)
    {
        double width = ReviewTimelineScroller.ActualWidth - TimelineSideMargins - SegmentInsets;
        if (width <= 0)
            return;
        int columns = Math.Clamp((int)((width + TileSpacing) / (TileMinWidth + TileSpacing)), 1, 6);
        double columnWidth = (width - (columns - 1) * TileSpacing) / columns;
        review.Layout.ColumnWidth = columnWidth;
        review.Layout.Columns = columns;
        review.Layout.ImageHeight = Math.Round(columnWidth * 3 / 4);
        ShowRemovedPhotosForTheme(review);
    }

    // Photos that go are dimmed in the All view; on a dark page more of them shows, so
    // they stay visible. A contrast theme doesn't dim at all: the Remove chip says it.
    private void ShowRemovedPhotosForTheme(ReviewViewModel review) =>
        review.Layout.DimmedOpacity = Services.SystemLook.IsHighContrast ? 1
            : ActualTheme == ElementTheme.Dark ? 0.5
            : 0.42;

    // A theme picked in Windows while Review or Done is open, contrast themes included.
    // Brushes from x:Bind functions are looked up once, so they're looked up again.
    private void OnLookChanged()
    {
        Bindings.Update();
        if (ViewModel?.Review is { } review)
            ShowRemovedPhotosForTheme(review);
        bool isContrastTheme = Services.SystemLook.IsHighContrast;
        foreach (var photo in ViewModel?.DonePhotos ?? [])
            photo.IsContrastTheme = isContrastTheme;
    }

    // Keep shows while the pointer is over a photo or focus is in it. Touch and pen have no
    // hover, so once one is seen, Keep shows on every photo.
    private void OnTilePointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ReviewTileViewModel tile } element)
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
        if (sender is not FrameworkElement { DataContext: ReviewTileViewModel tile } element)
            return;
        tile.IsPointerOver = false;
        ZoomPhoto(element, zoomIn: false);
    }

    private void OnTileGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ReviewTileViewModel tile })
            tile.IsFocusWithin = true;
    }

    // Focus moving from the photo to its Keep button stays within the tile.
    private void OnTileLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ReviewTileViewModel tile } element)
            return;
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        tile.IsFocusWithin = focused is not null && IsWithin(focused, element);
    }

    private static bool IsWithin(DependencyObject child, DependencyObject parent)
    {
        for (var current = child; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current == parent)
                return true;
        return false;
    }

    // A slight zoom on hover, left out when Windows' animation effects or a contrast theme are on.
    private static void ZoomPhoto(FrameworkElement tile, bool zoomIn)
    {
        if (FindChild<Image>(tile) is not { } image)
            return;
        if (zoomIn && (!Services.SystemLook.AnimationsEnabled || Services.SystemLook.IsHighContrast))
            return;
        image.CenterPoint = new System.Numerics.Vector3((float)image.ActualWidth / 2, (float)image.ActualHeight / 2, 0);
        image.Scale = zoomIn ? new System.Numerics.Vector3(1.04f) : System.Numerics.Vector3.One;
    }

    private static T? FindChild<T>(DependencyObject parent, Func<T, bool>? matches = null) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found && (matches is null || matches(found)))
                return found;
            if (FindChild(child, matches) is { } nested)
                return nested;
        }
        return null;
    }

    private PurchaseFor ThisCleanupForPurchase() =>
        new(ViewModel.Title, ViewModel.CandidatesPerTarget().Sum(t => t.Bytes));

    // Only one confirmation at a time: WinUI allows one open ContentDialog, and a
    // second click while the first is opening would otherwise throw.
    private bool _isConfirming;

    // A free trial that's used up asks to buy first (StoreLicense); nothing moves until then.
    private async void OnStageClick(object sender, RoutedEventArgs e) =>
        await ConfirmOnceAsync(async () =>
        {
            if (await ViewModel.MayActAsync(id => PurchaseDialog.AllowActAsync(XamlRoot, id, ThisCleanupForPurchase())))
                await StageAsync();
        });

    private async void OnDeleteClick(object sender, RoutedEventArgs e) =>
        await ConfirmOnceAsync(async () =>
        {
            if (await ViewModel.MayActAsync(id => PurchaseDialog.AllowActAsync(XamlRoot, id, ThisCleanupForPurchase())))
                await DeleteAsync();
        });

    // A retry stages or deletes too, so it's asked about like Stage and Delete: always
    // allowed in the free cleanup or a bought copy, not after a refund in another cleanup.
    private async void OnRetryFailedClick(object sender, RoutedEventArgs e) =>
        await ConfirmOnceAsync(async () =>
        {
            if (await ViewModel.MayActAsync(id => PurchaseDialog.AllowActAsync(XamlRoot, id, new PurchaseFor(ViewModel.Title, null))))
                await ViewModel.RetryFailedCommand.ExecuteAsync(null);
        });

    private async void OnDiscardClick(object sender, RoutedEventArgs e) => await ConfirmOnceAsync(DiscardAsync);

    private async Task DiscardAsync()
    {
        var title = ViewModel.Title;
        if (!await DiscardDialog.ConfirmAsync(XamlRoot, title) || !ViewModel.CanDiscard)
            return;
        bool discarded = ViewModel.Discard();
        ShellPage.Current?.ShowLibrary();
        if (discarded)
            ShellPage.Current?.ShowToast(AppText.Strings.Format("Toast_Discarded", title));
        else
            ShellPage.Current?.ShowToast(AppText.Strings.Format("Toast_CantDiscard", title), InfoBarSeverity.Warning);
    }

    private async Task ConfirmOnceAsync(Func<Task> confirm)
    {
        if (_isConfirming)
            return;
        _isConfirming = true;
        try
        {
            await confirm();
        }
        finally
        {
            _isConfirming = false;
        }
    }

    private async Task StageAsync()
    {
        var dialog = new StageDialog(XamlRoot, ViewModel);
        if (await dialog.ConfirmAsync())
            await ViewModel.StageAsync(dialog.StageFolders);
    }

    private async void OnChangeRangeClick(object sender, RoutedEventArgs e) =>
        await ConfirmOnceAsync(async () =>
        {
            if (!ViewModel.CanChangeRange)
                return;
            if (await new ChangeRangeDialog(XamlRoot, ViewModel).ChooseAsync() is { } range)
                await ViewModel.ChangeRangeAsync(range.From, range.To);
        });

    private async Task DeleteAsync()
    {
        var nasRecycleBins = await ViewModel.CheckNasRecycleBinsBeforeDeleteAsync();
        var choice = await DeleteDialog.ForReview(XamlRoot, ViewModel, ViewModel.Review?.KeptByUserCount ?? 0, nasRecycleBins).ChooseAsync();
        switch (choice)
        {
            case DeleteChoice.Delete:
                await ViewModel.DeleteAsync();
                break;
            case DeleteChoice.StageInstead:
                await StageAsync();
                break;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ViewModel?.Review is not { IsPreviewOpen: true } review)
            return;
        var command = e.Key switch
        {
            VirtualKey.Left => review.ShowPreviousPreviewCommand,
            VirtualKey.Right => review.ShowNextPreviewCommand,
            VirtualKey.K => review.ToggleKeepInPreviewCommand,
            VirtualKey.O => review.OpenOriginalInPreviewCommand,
            VirtualKey.F => review.ShowInFolderInPreviewCommand,
            VirtualKey.Escape => review.ClosePreviewCommand,
            _ => null,
        };
        if (command is null)
            return;
        command.Execute(null);
        e.Handled = true;
    }
}
