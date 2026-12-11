using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;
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
    }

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
            Stepper.CurrentStepIndex = (int)ViewModel.Step;
        // The header can keep its size while what's in it grows: a new pick's date range
        // as the title, Discard and Change range shown, another step's label.
        if (e.PropertyName is nameof(CleanupFlowViewModel.Step) or nameof(CleanupFlowViewModel.Title)
            or nameof(CleanupFlowViewModel.CanDiscard) or nameof(CleanupFlowViewModel.IsReviewStep))
            DispatcherQueue.TryEnqueue(PlaceStepper);
        if (e.PropertyName == nameof(CleanupFlowViewModel.Review))
        {
            ReviewTabs.SelectedItem = TimelineTab;
            if (ViewModel.Review is { } review)
            {
                review.PropertyChanged += OnReviewPropertyChanged;
                review.BurstToggled += OnBurstToggled;
            }
            // A note closed in an earlier review comes back with new results.
            GapInfoBar.IsOpen = ViewModel.Review?.GapMessage is not null;
        }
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

    // Opening or stacking a burst rebuilds its day's rows, which takes away the button
    // that was clicked, and the timeline jumped to the top. It stays where it was, and
    // focus goes to the burst's new button (its Stack button, or its stacked cell).
    private void OnBurstToggled(object? sender, ReviewStackViewModel burst)
    {
        var offset = ReviewTimelineScroller.VerticalOffset;
        DispatcherQueue.TryEnqueue(() =>
        {
            ReviewTimelineScroller.UpdateLayout();
            ButtonFor(burst, ReviewTimelineScroller)?.Focus(FocusState.Programmatic);
            ReviewTimelineScroller.ChangeView(null, offset, null, disableAnimation: true);
        });
    }

    private static ButtonBase? ButtonFor(ReviewStackViewModel burst, DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ButtonBase { Tag: ReviewStackViewModel tagged } button && tagged == burst)
                return button;
            if (ButtonFor(burst, child) is { } found)
                return found;
        }
        return null;
    }

    private Control? _focusedBeforePreview;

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
            _focusedBeforePreview ??= FocusManager.GetFocusedElement(XamlRoot) as Control;
            DispatcherQueue.TryEnqueue(() => ClosePreviewButton.Focus(FocusState.Programmatic));
        }
        else
        {
            var restore = _focusedBeforePreview;
            _focusedBeforePreview = null;
            DispatcherQueue.TryEnqueue(() => restore?.Focus(FocusState.Programmatic));
        }
    }

    // ---------------------------------------------------------------- Review

    private void OnReviewTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var review = ViewModel?.Review;
        if (review is null)
            return;
        switch (sender.Items.IndexOf(sender.SelectedItem))
        {
            case 0: review.ShowTimelineCommand.Execute(null); break;
            case 1: review.ShowSkippedCommand.Execute(null); break;
        }
    }

    // Only one confirmation at a time: WinUI allows one open ContentDialog, and a
    // second click while the first is opening would otherwise throw.
    private bool _isConfirming;

    // A free trial that's used up asks to buy first (StoreLicense); nothing moves until then.
    private async void OnStageClick(object sender, RoutedEventArgs e) =>
        await ConfirmOnceAsync(async () =>
        {
            if (await ViewModel.MayActAsync(id => PurchaseDialog.AllowActAsync(XamlRoot, id)))
                await StageAsync();
        });

    private async void OnDeleteClick(object sender, RoutedEventArgs e) =>
        await ConfirmOnceAsync(async () =>
        {
            if (await ViewModel.MayActAsync(id => PurchaseDialog.AllowActAsync(XamlRoot, id)))
                await DeleteAsync();
        });

    // A retry stages or deletes too, so it's asked about like Stage and Delete: always
    // allowed in the free cleanup or a bought copy, not after a refund in another cleanup.
    private async void OnRetryFailedClick(object sender, RoutedEventArgs e) =>
        await ConfirmOnceAsync(async () =>
        {
            if (await ViewModel.MayActAsync(id => PurchaseDialog.AllowActAsync(XamlRoot, id)))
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
        var choice = await new DeleteDialog(XamlRoot, ViewModel, ViewModel.Review?.KeptByUserCount ?? 0, nasRecycleBins).ChooseAsync();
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
