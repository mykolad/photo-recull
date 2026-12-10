using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;
using PhotoRecull.Core.Localization;
using FocusManager = Microsoft.UI.Xaml.Input.FocusManager;
using VirtualKey = Windows.System.VirtualKey;

namespace PhotoRecull.App.Views;

public sealed partial class CleanupFlowPage : Page
{
    public CleanupFlowPage()
    {
        InitializeComponent();
        UseRegionalDateFormat(RangeFromPicker);
        UseRegionalDateFormat(RangeToPicker);
        // The flow needs the width, so the pane collapses to icons while it's open.
        Loaded += (_, _) => ShellPage.Current?.CollapseNavigationPane();
        KeyDown += OnPreviewKeyDown;
    }

    public CleanupFlowViewModel ViewModel { get; private set; } = null!;

    // The date, its calendar and the first day of the week as Windows' regional format has them
    // (CurrentCulture, with the user's own short date), like every other number in the app.
    private static void UseRegionalDateFormat(CalendarDatePicker picker)
    {
        var regionalFormat = CultureInfo.CurrentCulture;
        picker.CalendarIdentifier = WindowsCalendar.IdentifierOf(regionalFormat.DateTimeFormat.Calendar);
        picker.DateFormat = WindowsDatePattern.ShortDate(regionalFormat);
        picker.FirstDayOfWeek = (Windows.Globalization.DayOfWeek)regionalFormat.DateTimeFormat.FirstDayOfWeek;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ViewModel = new CleanupFlowViewModel((CleanupFlowRequest)e.Parameter);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.RangeChanged += (_, _) => ShowRangeComparison();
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
        if (e.PropertyName == nameof(CleanupFlowViewModel.Review))
        {
            ReviewTabs.SelectedItem = TimelineTab;
            if (ViewModel.Review is { } review)
            {
                review.PropertyChanged += OnReviewPropertyChanged;
                review.BurstToggled += OnBurstToggled;
            }
        }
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

    private void ShowRangeComparison()
    {
        if (ViewModel is { EarliestPickedDay: { } earliest, LatestPickedDay: { } latest })
            ComparisonBars.Show(earliest, latest, ViewModel.DraftRange());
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
        ViewModel.BeginConfirm();
        var dialog = new StageDialog(XamlRoot, ViewModel);
        if (await dialog.ConfirmAsync())
            await ViewModel.StageAsync(dialog.StageFolders);
        else
            ViewModel.CancelConfirm();
    }

    private async Task DeleteAsync()
    {
        ViewModel.BeginConfirm();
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
            default:
                ViewModel.CancelConfirm();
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
