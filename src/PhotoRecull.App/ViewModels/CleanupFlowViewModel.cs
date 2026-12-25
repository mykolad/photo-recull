using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Dispatching;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.ViewModels;

public enum CleanupFlowStep
{
    // Picking, then the scan, which runs on the Pick page and opens Review when it ends.
    Pick,
    Review,
    Done,
}

public sealed record PickTip(string Title, string Text);

public sealed partial class CleanupFlowViewModel : ObservableObject
{
    private readonly DispatcherQueue _uiThread = DispatcherQueue.GetForCurrentThread();
    private readonly AppSettings _settings = AppServices.Database.LoadSettings();
    // Read each time: the app can stay open past midnight.
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
    private Cleanup? _cleanup;
    private List<DateTimeOffset> _pickedTimestamps = [];
    private CancellationTokenSource? _pickCancellation;
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _takeoutCancellation;
    private GoogleTakeout? _takeout;
    private IReadOnlyList<string>? _takeoutPaths;
    private readonly bool _startWithTakeout;
    private string? _pickerUri;

    public CleanupFlowViewModel(CleanupFlowRequest request)
    {
        Targets = request.Targets;
        _startWithTakeout = request.UseTakeout;
        _cleanup = request.ExistingCleanupId is { } id
            ? AppServices.Database.LoadCleanups().FirstOrDefault(c => c.Id == id)
            : null;
        SignInBrowserName = SignInBrowserChoice.DisplayNameFor(_settings.SignInBrowser);
        TargetsLine = string.Join(", ", Targets.Select(t => t.Name));
        IsSavedPickVisible = _cleanup is not null && AppServices.Database.LoadPick(_cleanup.Id) is not null;
    }

    public IReadOnlyList<TargetSettings> Targets { get; }

    public string TargetsLine { get; }

    public string SignInBrowserName { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPickStep), nameof(IsReviewStep), nameof(IsDoneStep), nameof(CanDiscard))]
    public partial CleanupFlowStep Step { get; set; }

    // Picking again, or marking the cleanup done: its thumbnails aren't scrolled to any more.
    partial void OnStepChanged(CleanupFlowStep value)
    {
        if (value != CleanupFlowStep.Review)
            _ = Review?.StopPreparingThumbnailsAsync();
    }

    public bool IsPickStep => Step == CleanupFlowStep.Pick;
    public bool IsReviewStep => Step == CleanupFlowStep.Review;
    public bool IsDoneStep => Step == CleanupFlowStep.Done;

    public string Title => _cleanup is null ? AppText.Strings.Get("Library_NewCleanup") : DateRangeLabel.Format(_cleanup.From, _cleanup.To);

    public string RangeDaysLine => _cleanup is null
        ? AppText.Strings.Get("Flow_RangeSetAfterPick")
        : AppText.Strings.Plural("Library_Days", _cleanup.To.DayNumber - _cleanup.From.DayNumber + 1);

    public event EventHandler? BackToLibraryRequested;

    public event EventHandler? TitleChanged;

    // ---------------------------------------------------------------- Pick

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaitingForPickerVisible))]
    public partial bool IsSavedPickVisible { get; set; }

    // Once a pick is saved the page shows it and the scan, in place of the picker.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaitingForPickerVisible), nameof(IsScanRunning))]
    public partial bool IsScanStarted { get; set; }

    public bool IsWaitingForPickerVisible => !IsSavedPickVisible && !IsScanStarted;

    [ObservableProperty]
    public partial int SavedPickChoiceIndex { get; set; }

    public string SavedPickTitle => _cleanup is null ? "" : AppText.Strings.Plural("Flow_SavedPickTitle", _cleanup.PickedCount, DateRangeLabel.FormatDay(DateOnly.FromDateTime(_cleanup.PickedAt.LocalDateTime)));

    public string SavedPickDetail => _cleanup is { EarliestPickedDay: { } earliest, LatestPickedDay: { } latest }
        ? AppText.Strings.Format("Flow_SavedPickDetail", DateRangeLabel.Format(earliest, latest))
        : AppText.Strings.Get("Flow_OnlyCaptureTimesStored");

    public string UseSavedPickDescription => AppText.Strings.Get("Flow_UseSavedPickExplained");

    public string PickAgainDescription => IsPickFromTakeout
        ? AppText.Strings.Get("Flow_ReadTakeoutAgainExplained")
        : AppText.Strings.Format("Flow_PickAgainExplained", SignInBrowserName);

    public bool IsPickFromTakeout => _cleanup?.TakeoutPaths is { Count: > 0 };

    public string WaitingCaption => AppText.Strings.Format("Flow_WaitingForPicker", SignInBrowserName);

    // A new cleanup starts where the last one ended: the picker has no date filter, so
    // the page says where to scroll to.
    private static DateOnly? PreviousCleanupEnd => CleanupNeighbors.For(AllCleanups(), null).PreviousCleanupEnd;

    public string WaitingHeadline => _cleanup is not null
        ? AppText.Strings.Format("Flow_SelectEveryKeptPhotoFrom", DateRangeLabel.Format(_cleanup.From, _cleanup.To))
        : PreviousCleanupEnd is { } end
            ? AppText.Strings.Format("Flow_SelectFromOnward", DateRangeLabel.FormatDay(end.AddDays(1)))
            : AppText.Strings.Get("Flow_SelectEveryKeptPhoto");

    // Three short tips beside the wait: where to start, what to select, where to stop.
    public IReadOnlyList<PickTip> PickTips =>
    [
        new(StartTipTitle, StartTipText),
        new(AppText.Strings.Get("Flow_TipSelectKept"), AppText.Strings.Get("Flow_TipSelectKeptText")),
        new(StopTipTitle, StopTipText),
    ];

    private string StartTipTitle => _cleanup is not null
        ? AppText.Strings.Format("Flow_TipStartAt", DateRangeLabel.FormatDay(_cleanup.From))
        : PreviousCleanupEnd is { } end
            ? AppText.Strings.Format("Flow_TipStartAt", DateRangeLabel.FormatDay(end.AddDays(1)))
            : AppText.Strings.Get("Flow_TipStartAnywhere");

    private string StartTipText => _cleanup is not null
        ? AppText.Strings.Format("Flow_TipStartAtRange", DateRangeLabel.Format(_cleanup.From, _cleanup.To))
        : PreviousCleanupEnd is { } end
            ? AppText.Strings.Format("Flow_TipStartAfterLast", DateRangeLabel.FormatDay(end))
            : AppText.Strings.Get("Flow_TipStartAnywhereText");

    private string StopTipTitle => _cleanup is not null
        ? AppText.Strings.Format("Flow_TipStopAt", DateRangeLabel.FormatDay(_cleanup.To))
        : AppText.Strings.Get("Flow_TipStopAnywhere");

    private string StopTipText => _cleanup is not null
        ? AppText.Strings.Get("Flow_TipStopAtText")
        : AppText.Strings.Get("Flow_TipStopAnywhereText");

    [ObservableProperty]
    public partial string? PickError { get; set; }

    // The pick error's button tries the same source again: the export, or the picker, which
    // signs in first when needed. A sign-in problem says so on the button, or, when signing in again
    // can't fix it, the button reports it instead.
    private GoogleSignInProblem? _pickErrorSignInProblem;
    private GoogleSignInProblem? _signInProblemBeingShown;

    public string PickErrorActionText => _pickErrorSignInProblem switch
    {
        GoogleSignInProblem.SignInAgain => AppText.Strings.Get("Flow_SignInAgain"),
        GoogleSignInProblem.AppCantSignIn => AppText.Strings.Get("Settings_ReportProblem"),
        _ => IsChoosingTakeout ? AppText.Strings.Get("Takeout_Retry") : AppText.Strings.Get("Flow_OpenPickerAgain"),
    };

    private void ShowSignInProblem(GoogleSignInProblem problem)
    {
        _signInProblemBeingShown = problem;
        PickError = GoogleSignInText.For(problem);
        _signInProblemBeingShown = null;
    }

    // Any other error, or none, gives the button back its usual action.
    partial void OnPickErrorChanged(string? value)
    {
        _pickErrorSignInProblem = _signInProblemBeingShown;
        OnPropertyChanged(nameof(PickErrorActionText));
    }

    [RelayCommand(CanExecute = nameof(CanPickAgain))]
    private async Task PickErrorActionAsync()
    {
        if (_pickErrorSignInProblem == GoogleSignInProblem.AppCantSignIn && ShellPage.Current?.XamlRoot is { } xamlRoot)
            await ReportProblemDialog.ShowAsync(xamlRoot);
        else if (IsChoosingTakeout && _takeoutPaths is { } paths)
            await ReadTakeoutAtAsync(paths);
        else
            await PickInGooglePhotosAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDiscard))]
    public partial bool IsPicking { get; set; }

    // Reading a Google Takeout export in place of the Photos Picker: like a pick, it
    // saves the cleanup when it finishes.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDiscard), nameof(IsBrowserWaitVisible), nameof(IsTakeoutChoiceVisible))]
    public partial bool IsReadingTakeout { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TakeoutPercent), nameof(IsTakeoutSizeUnknown), nameof(TakeoutProgressText))]
    public partial TakeoutProgress? TakeoutProgress { get; set; }

    public double TakeoutPercent => (TakeoutProgress?.Fraction ?? 0) * 100;

    public bool IsTakeoutSizeUnknown => TakeoutProgress is not { Zips: > 0 };

    public string TakeoutProgressText => TakeoutProgress switch
    {
        { Zips: > 0 } progress => AppText.Strings.Plural("Flow_TakeoutZipsRead", progress.Zips, progress.ZipsRead),
        { FilesLookedAt: > 0 } progress => AppText.Strings.Plural("Flow_TakeoutFilesLookedAt", progress.FilesLookedAt),
        _ => "",
    };

    // A new cleanup started with "Use a Google Takeout export": the browser's picker isn't
    // opened, and choosing the export comes first.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrowserWaitVisible), nameof(TakeoutHeading), nameof(IsTakeoutChoiceCancelVisible), nameof(PickErrorActionText))]
    public partial bool IsChoosingTakeout { get; set; }

    public string TakeoutHeading => IsTakeoutReportVisible ? AppText.Strings.Get("Flow_OrAnotherTakeout")
        : IsChoosingTakeout ? AppText.Strings.Get("Flow_ChooseYourTakeout") : AppText.Strings.Get("Flow_OrUseTakeout");

    // The export was read: what it held, until it's used, read again or cancelled.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTakeoutReportVisible), nameof(HasTakeoutProblems), nameof(IsTakeoutReadWhole), nameof(IsBrowserWaitVisible), nameof(TakeoutHeading), nameof(IsTakeoutChoiceCancelVisible))]
    public partial TakeoutReportViewModel? TakeoutReport { get; set; }

    public bool IsTakeoutReportVisible => TakeoutReport is not null;

    public bool HasTakeoutProblems => TakeoutReport is { HasProblems: true };

    public bool IsTakeoutReadWhole => TakeoutReport is { HasProblems: false };

    public bool IsBrowserWaitVisible => !IsReadingTakeout && !IsChoosingTakeout && !IsTakeoutReportVisible;

    public bool IsTakeoutChoiceVisible => !IsReadingTakeout;

    // The report has its own Cancel.
    public bool IsTakeoutChoiceCancelVisible => IsChoosingTakeout && !IsTakeoutReportVisible;

    public string TakeoutHelp =>
        AppText.Strings.Get("Flow_TakeoutHelp");

    [ObservableProperty]
    public partial string? ReauthenticatingMessage { get; set; }

    // A cleanup that was scanned before ("Continue review") is scanned again with
    // its saved pick, since files may have changed, and opens straight in Review.
    public void Start()
    {
        if (_cleanup is { State: CleanupState.ReadyToAct } cleanup && AppServices.Database.LoadPick(cleanup.Id) is { } savedPick)
        {
            _pickedTimestamps = savedPick.Timestamps;
            _ = ScanThenReviewAsync(cleanup.From, cleanup.To);
            return;
        }
        if (IsSavedPickVisible)
            return;
        if (_startWithTakeout && _settings.TakeoutFolder is { } folder)
            _ = ReadTakeoutAtAsync([folder]);
        else if (_startWithTakeout)
            IsChoosingTakeout = true;
        else
            _ = PickInBrowserAsync();
    }

    // A scan that finds nothing in the range stays on the Pick page and says so: there's
    // nothing to review.
    private async Task ScanThenReviewAsync(DateOnly from, DateOnly to)
    {
        await ScanTargetsAsync(from, to);
        if (!IsScanComplete)
            return;
        if (_scans.Select(s => s.For(PhotoFilter.All)).Sum(r => r.MatchablePhotosInRange + r.Match.Skipped.Count) == 0)
            NoPhotosInRangeMessage = AppText.Strings.Format("Flow_NoPhotosInRange", TargetsLine, Title);
        else
            ShowReview();
    }

    [RelayCommand]
    private async Task ContinueFromSavedPickAsync()
    {
        if (SavedPickChoiceIndex == 1)
        {
            await PickAgainAsync();
            return;
        }
        if (_cleanup is null || AppServices.Database.LoadPick(_cleanup.Id) is not { } savedPick)
        {
            IsSavedPickVisible = false;
            PickError = AppText.Strings.Get("Flow_SavedPickUnreadable");
            return;
        }
        _pickedTimestamps = savedPick.Timestamps;
        await ScanThenReviewAsync(_cleanup.From, _cleanup.To);
    }

    [RelayCommand]
    private void CancelPick()
    {
        // Too late while the pick is being saved (SavePickAsync).
        if (IsActing)
            return;
        _pickCancellation?.Cancel();
        _takeoutCancellation?.Cancel();
        IsReadingTakeout = false;
        TakeoutReport = null;
        if (_cleanup is not null && AppServices.Database.LoadPick(_cleanup.Id) is not null)
        {
            IsSavedPickVisible = true;
            ShellPage.Current?.ShowToast(AppText.Strings.Get("Toast_PickCancelledSavedKept"));
        }
        else
        {
            ShellPage.Current?.ShowToast(AppText.Strings.Get("Toast_PickCancelled"));
            BackToLibraryRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private void ReopenBrowser()
    {
        if (_pickerUri is not null)
            BrowserLauncher.Open(_pickerUri, _settings.SignInBrowser);
    }

    // From the same source as the pick it replaces.
    [RelayCommand(CanExecute = nameof(CanPickAgain))]
    private async Task PickAgainAsync()
    {
        if (_cleanup?.TakeoutPaths is not { Count: > 0 } paths)
        {
            await PickInGooglePhotosAsync();
            return;
        }
        BackToPickStep();
        await ReadTakeoutAtAsync(paths);
    }

    [RelayCommand(CanExecute = nameof(CanPickAgain))]
    private async Task PickInGooglePhotosAsync()
    {
        BackToPickStep();
        await PickInBrowserAsync();
    }

    private void BackToPickStep()
    {
        _scanCancellation?.Cancel();
        Step = CleanupFlowStep.Pick;
        IsSavedPickVisible = false;
        IsScanStarted = false;
    }

    private bool CanPickAgain() => !IsActing;

    private bool CanLeave() => !IsActing;

    private async Task PickInBrowserAsync()
    {
        // Back to the Photos Picker: an export being chosen or read no longer counts.
        _takeoutCancellation?.Cancel();
        IsReadingTakeout = false;
        IsChoosingTakeout = false;
        TakeoutReport = null;
        _pickCancellation?.Cancel();
        var cancellation = _pickCancellation = new CancellationTokenSource();
        PickError = null;
        ReauthenticatingMessage = null;
        // The range may have changed since the page was first shown (Change range).
        OnPropertyChanged(nameof(WaitingHeadline));
        OnPropertyChanged(nameof(PickTips));
        IsPicking = true;

        try
        {
            var picker = await AppServices.Google.CreatePickerClientAsync(_settings.SignInBrowser, _settings.DeveloperCredentialsPath);
            using var http = await picker.AuthorizeAsync(
                onReauthenticatingAfterExpiredToken: () => _uiThread.TryEnqueue(() =>
                    ReauthenticatingMessage = AppText.Strings.Format("Flow_Reauthenticating", SignInBrowserName)),
                cancellationToken: cancellation.Token);
            ReauthenticatingMessage = null;
            // The first pick after signing out signs in again.
            ShellPage.Current?.RefreshConnectedServices();

            var progress = new Progress<PickerProgress>(p =>
            {
                if (p is PickerProgress.OpenedInBrowser opened)
                    _pickerUri = opened.PickerUri;
            });
            var timestamps = await picker.PickTimestampsAsync(http, progress, cancellation.Token);
            // A cancel can land after the picker's last response but before this
            // continuation runs; it must not still replace the saved pick.
            if (cancellation.IsCancellationRequested)
                return;
            if (timestamps.Count == 0)
            {
                PickError = AppText.Strings.Get("Flow_NothingPicked");
                return;
            }
            await SavePickAsync(timestamps, takeoutPaths: null);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (SignInTimeoutException ex)
        {
            PickError = ex.Message;
        }
        catch (GoogleSignInException ex)
        {
            ShowSignInProblem(ex.Problem);
            // A sign-in Google turned down was cleared: the pane says so too.
            ShellPage.Current?.RefreshConnectedServices();
        }
        catch (TimeoutException)
        {
            PickError = AppText.Strings.Get("Flow_PickerTimedOut");
        }
        catch (Exception ex)
        {
            PickError = AppText.Strings.Format("Flow_CantReadPick", ex.Message);
        }
        finally
        {
            if (_pickCancellation == cancellation)
                IsPicking = false;
        }
    }

    // ---------------------------------------------------------------- Google Takeout

    [RelayCommand]
    private Task UseTakeoutZipsAsync() => ChooseAndReadTakeoutAsync(() => Pickers.PickFilesAsync(".zip"));

    [RelayCommand]
    private Task UseTakeoutFolderAsync() => ChooseAndReadTakeoutAsync(ChooseTakeoutFolderAsync);

    private static async Task<IReadOnlyList<string>> ChooseTakeoutFolderAsync()
    {
        if (await Pickers.PickFolderAsync() is { } folder)
            return [folder];
        return [];
    }

    private Task ReadTakeoutAtAsync(IReadOnlyList<string> paths) => ChooseAndReadTakeoutAsync(() => Task.FromResult(paths));

    // From the moment the file dialog opens, the export is the source: the browser's picker
    // is no longer waited for, so it can't save a pick behind the dialog, and a Cancel or
    // leaving the page while the dialog is open makes whatever it returns stale.
    private async Task ChooseAndReadTakeoutAsync(Func<Task<IReadOnlyList<string>>> choose)
    {
        if (IsActing)
            return;
        bool cameFromSavedPick = IsSavedPickVisible;
        _pickCancellation?.Cancel();
        _takeoutCancellation?.Cancel();
        var cancellation = _takeoutCancellation = new CancellationTokenSource();
        IsSavedPickVisible = false;
        IsChoosingTakeout = true;
        PickError = null;
        ReauthenticatingMessage = null;

        var paths = await choose();
        if (cancellation.IsCancellationRequested)
            return;
        if (paths.Count == 0)
        {
            // Dismissed: back to the saved pick it was opened from, or to choosing an export.
            if (cameFromSavedPick)
            {
                IsChoosingTakeout = false;
                IsSavedPickVisible = true;
            }
            return;
        }
        _takeoutPaths = paths;
        _takeout = new GoogleTakeout(paths);
        await ReadTakeoutAsync(_takeout, cancellation);
    }

    // Shows what the export held before it's used. What couldn't be read is only left out
    // when the user says so: its photos would look deleted from Google Photos. The first
    // read reads everything, a retry only what had a problem.
    private async Task ReadTakeoutAsync(GoogleTakeout takeout, CancellationTokenSource cancellation)
    {
        TakeoutReport = null;
        TakeoutProgress = null;
        IsReadingTakeout = true;
        try
        {
            var progress = new Progress<TakeoutProgress>(p =>
            {
                if (!cancellation.IsCancellationRequested)
                    TakeoutProgress = p;
            });
            var read = await Task.Run(() => takeout.Read(progress, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested)
                return;
            if (read.Timestamps.Count == 0 && read.Problems.Count == 0)
                PickError = AppText.Strings.Get("Flow_TakeoutEmpty");
            else
                TakeoutReport = new TakeoutReportViewModel(read);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (FileNotFoundException ex)
        {
            if (!cancellation.IsCancellationRequested)
                PickError = AppText.Strings.Format("Flow_CantReadTakeout", ex.Message);
        }
        finally
        {
            if (_takeoutCancellation == cancellation)
                IsReadingTakeout = false;
        }
    }

    [RelayCommand]
    private async Task RetryTakeoutAsync()
    {
        if (IsActing || _takeout is null || _takeoutCancellation is not { IsCancellationRequested: false } cancellation)
            return;
        await ReadTakeoutAsync(_takeout, cancellation);
    }

    // Every photo in the export counts as kept, as if it had been picked, so the export's
    // capture times are saved as the cleanup's pick, all of them: the range can still
    // change, and a photo whose time zone is guessed is matched against any of them.
    [RelayCommand]
    private async Task UseTakeoutAsync()
    {
        if (IsActing || TakeoutReport is not { Read: var read })
            return;
        if (read.Timestamps.Count == 0)
        {
            TakeoutReport = null;
            PickError = AppText.Strings.Get("Flow_TakeoutEmpty");
            return;
        }
        if (!await SavePickAsync(read.Timestamps, _takeoutPaths, read.LastWholeDay(TimeZoneInfo.Local)))
            return;
        TakeoutReport = null;
        var toast = AppText.Strings.Plural("Toast_TakeoutRead", read.Timestamps.Count);
        if (read.Problems.Count > 0)
            toast += " " + AppText.Strings.Plural("Toast_TakeoutSkipped", read.Problems.Count);
        ShellPage.Current?.ShowToast(toast);
    }

    // The pick and the cleanup details that describe it are saved in one
    // transaction, and only then replace what this flow shows. The transaction runs
    // off the UI thread: a Google Takeout export is a whole library, a row per photo.
    // A new cleanup takes the first suggested range (whole months); Change range in
    // Review picks another. Then the scan starts, and Review opens when it ends.
    private async Task<bool> SavePickAsync(
        List<DateTimeOffset> timestamps, IReadOnlyList<string>? takeoutPaths, DateOnly? lastDayInExport = null)
    {
        var pickedDays = timestamps.Select(t => DateRangeFilter.CaptureDay(t, TimeZoneInfo.Local)).ToList();
        var earliest = pickedDays.Min();
        var latest = pickedDays.Max();
        var now = DateTimeOffset.Now;

        var pickedCleanup = _cleanup;
        if (pickedCleanup is null)
        {
            if (lastDayInExport < earliest)
            {
                PickError = AppText.Strings.Format("Flow_TakeoutHasNoWholeDay", DateRangeLabel.FormatDay(earliest));
                return false;
            }
            if (RangeSuggestions.ToStartWith(earliest, latest, AllCleanups(), Today, lastDayInExport) is not { } suggested)
            {
                PickError = AppText.Strings.Format("Flow_TakeoutDaysAlreadyCleaned", DateRangeLabel.FormatDay(lastDayInExport!.Value));
                return false;
            }
            pickedCleanup = new Cleanup(Guid.NewGuid(), suggested.From, suggested.To, CleanupState.Picked,
                timestamps.Count, now, now) { Targets = Targets.ToList() };
        }
        pickedCleanup = pickedCleanup with
        {
            State = CleanupState.Picked,
            PickedCount = timestamps.Count,
            PickedAt = now,
            TakeoutPaths = takeoutPaths,
            LastDayInExport = lastDayInExport,
            LastActivityAt = now,
            EarliestPickedDay = earliest,
            LatestPickedDay = latest,
            ToRemoveCount = null,
            ToRemoveBytes = null,
            KeptByUserCount = 0,
        };

        // Saving is the point of no return: the page is locked as during a run, so Cancel,
        // another source or leaving can't claim the pick is unchanged while it's replaced.
        IsActing = true;
        try
        {
            await Task.Run(() => AppServices.Database.SavePickWithCleanup(pickedCleanup, timestamps));
        }
        catch (SqliteException ex)
        {
            PickError = AppText.Strings.Format("Flow_CantSavePick", ex.Message);
            return false;
        }
        finally
        {
            IsActing = false;
        }
        _cleanup = pickedCleanup;
        _pickedTimestamps = timestamps;
        OnPropertyChanged(nameof(SavedPickTitle));
        OnPropertyChanged(nameof(SavedPickDetail));
        OnPropertyChanged(nameof(PickAgainDescription));
        OnPropertyChanged(nameof(IsPickFromTakeout));
        OnPropertyChanged(nameof(WaitingHeadline));
        OnPropertyChanged(nameof(PickTips));
        OnPropertyChanged(nameof(CanChangeRange));
        NotifyTitleChanged();
        _ = ScanThenReviewAsync(_cleanup.From, _cleanup.To);
        return true;
    }

    // ---------------------------------------------------------------- Change range

    public string PickedSummaryTitle => AppText.Strings.Plural("Flow_PhotosPicked", _pickedTimestamps.Count);

    public string PickedSummaryMessage => _cleanup is { EarliestPickedDay: { } earliest, LatestPickedDay: { } latest }
        ? AppText.Strings.Format("Flow_PickedDaysOnlyCaptureTimes", DateRangeLabel.Format(earliest, latest))
        : AppText.Strings.Get("Flow_OnlyCaptureTimesSaved");

    public DateOnly? EarliestPickedDay => _cleanup?.EarliestPickedDay;

    public DateOnly? LatestPickedDay => _cleanup?.LatestPickedDay;

    public DateOnly? LastComparableDay => _cleanup?.LastComparableDay;

    public (DateOnly From, DateOnly To)? CurrentRange => _cleanup is null ? null : (_cleanup.From, _cleanup.To);

    public bool CanChangeRange => _cleanup is { EarliestPickedDay: not null } && !IsActing;

    public IReadOnlyList<RangeSuggestion> SuggestedRanges() =>
        _cleanup is { EarliestPickedDay: { } earliest, LatestPickedDay: { } latest }
            ? RangeSuggestions.For(earliest, latest, CleanupNeighbors.For(AllCleanups(), _cleanup), Today, _cleanup.LastDayInExport)
            : [];

    public IReadOnlyList<Cleanup> OverlappingCleanups(DateOnly from, DateOnly to) =>
        RangeChecks.OverlappingCleanups(AllCleanups(), _cleanup?.Id, from, to);

    // Scans again with the same pick. Keeps are saved per file, so they still apply.
    public Task ChangeRangeAsync(DateOnly from, DateOnly to)
    {
        if (_cleanup is null || from > to)
            return Task.CompletedTask;
        Review = null;
        Step = CleanupFlowStep.Pick;
        return ScanThenReviewAsync(from, to);
    }

    // ---------------------------------------------------------------- Scan

    public ObservableCollection<TargetScanRowViewModel> ScanRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDiscard), nameof(IsScanRunning))]
    public partial bool IsScanComplete { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDiscard), nameof(IsScanRunning))]
    public partial string? ScanError { get; set; }

    [ObservableProperty]
    public partial string? NoPhotosInRangeMessage { get; set; }

    public bool IsScanRunning => IsScanStarted && !IsScanComplete && ScanError is null;

    private IReadOnlyList<TargetScan> _scans = [];

    // What Review shows, matched among the photos of its cameras.
    private List<TargetScanResult> ScanResults => _scans.Select(s => s.For(_cleanup!.Cameras, _cleanup.Media)).ToList();

    private async Task ScanTargetsAsync(DateOnly from, DateOnly to)
    {
        if (_cleanup is null)
            return;

        // Until this scan succeeds, results from an earlier scan (maybe of other
        // dates) no longer describe the cleanup.
        _cleanup = _cleanup with
        {
            From = from,
            To = to,
            State = CleanupState.Picked,
            ToRemoveCount = null,
            ToRemoveBytes = null,
            LastActivityAt = DateTimeOffset.Now,
        };
        SaveCleanup();
        NotifyTitleChanged();

        _scanCancellation?.Cancel();
        var cancellation = _scanCancellation = new CancellationTokenSource();
        PrepareScanRows();

        // A folder that isn't there (a network drive offline, OneDrive not running, a USB
        // drive unplugged) is named, rather than failing with the system's message.
        var unreachable = await Task.Run(() => Targets.FirstOrDefault(t => !Directory.Exists(t.FolderPath)));
        if (cancellation.IsCancellationRequested)
            return;
        if (unreachable is not null)
        {
            ScanError = AppText.Strings.Format("Flow_CantReachFolder", unreachable.FolderPath);
            return;
        }

        try
        {
            var picked = _pickedTimestamps;
            var cameras = _cleanup.Cameras;
            _scans = await Task.WhenAll(ScanRows.Select(row =>
            {
                var progress = new ThrottledProgress<ScanProgress>(
                    new Progress<ScanProgress>(row.ShowProgress), TimeSpan.FromMilliseconds(100));
                return Task.Run(() =>
                {
                    var scan = CleanupScanner.ScanAndMatch(SyncTargets.Create(row.Target), picked,
                        from, to, TimeZoneInfo.Local, progress, cancellation.Token);
                    _uiThread.TryEnqueue(() => row.ShowResult(scan.For(cameras)));
                    return scan;
                }, cancellation.Token);
            }));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            ScanError = AppText.Strings.Format("Scan_Failed", ex.Message);
            return;
        }

        // Cancellation is only checked while files are read, so a cancel after the
        // last file can still let the scans finish; don't record that as done.
        if (cancellation.IsCancellationRequested)
            return;

        _cleanup = _cleanup with
        {
            State = CleanupState.ReadyToAct,
            LastActivityAt = DateTimeOffset.Now,
        };
        SaveWhatWouldBeRemoved();
        SaveWhatLibraryShows();
        IsScanComplete = true;
    }

    private void SaveWhatWouldBeRemoved()
    {
        _cleanup = _cleanup! with
        {
            ToRemoveCount = ScanResults.Sum(r => r.Match.Unmatched.Count),
            ToRemoveBytes = ScanResults.Sum(r => r.Match.Unmatched.Sum(p => p.SizeBytes)),
        };
        SaveCleanup();
    }

    // Its covers and photos by day, of what's there: the same whether photos, videos or both are chosen.
    private void SaveWhatLibraryShows()
    {
        var photosAndVideos = _scans.Select(s => s.For(_cleanup!.Cameras)).ToList();
        AppServices.Database.SaveCoverPaths(_cleanup!.Id, CoverPhotos.Pick(OnePerPhoto(photosAndVideos.SelectMany(r => r.Match.Matched.Select(p => (Photo: p, r.Target))))));
        // Matched and candidates: the photos in range the scan read, no folder read again.
        AppServices.Database.SaveDayCounts(_cleanup.Id, DayCounts.Of(
            photosAndVideos.Select(r => r.Match.Matched.Concat(r.Match.Unmatched)), _cleanup.From, _cleanup.To, TimeZoneInfo.Local));
    }

    [RelayCommand]
    private void ShowCameras(string name) => ShowOnly(cleanup => cleanup with { Cameras = Enum.Parse<PhotoFilter>(name) });

    [RelayCommand]
    private void ShowMedia(string name) => ShowOnly(cleanup => cleanup with { Media = Enum.Parse<MediaFilter>(name) });

    // Everything was scanned, so another choice needs no folder read again.
    private void ShowOnly(Func<Cleanup, Cleanup> choose)
    {
        if (_cleanup is not { State: CleanupState.ReadyToAct } || Review is not { IsActionRunning: false } shown)
            return;
        var chosen = choose(_cleanup);
        if (chosen == _cleanup)
            return;
        bool areCamerasSame = chosen.Cameras == _cleanup.Cameras;
        _cleanup = chosen;
        SaveWhatWouldBeRemoved();
        if (!areCamerasSame)
            SaveWhatLibraryShows();
        ShowReview();
        Review.ShowFilter(shown.Filter);
    }

    // From each choice's own match, as Review shows it: copies of one photo can say different
    // cameras, such as an edited one that lost them.
    private PhotosPerCameras FindPhotosPerCameras() =>
        new(cameras => CopiesOfEachPhoto(_scans.Select(s => s.For(cameras))
            .SelectMany(r => r.Match.Unmatched.Concat(r.Match.Matched).Select(p => (Photo: p, r.Target)))));

    // The picked card with a row per backup folder, before the first file is read.
    public void PrepareScanRows()
    {
        ScanRows.Clear();
        foreach (var target in Targets)
            ScanRows.Add(new TargetScanRowViewModel(target));
        IsSavedPickVisible = false;
        IsScanStarted = true;
        IsScanComplete = false;
        ScanError = null;
        NoPhotosInRangeMessage = null;
        OnPropertyChanged(nameof(PickedSummaryTitle));
        OnPropertyChanged(nameof(PickedSummaryMessage));
        OnPropertyChanged(nameof(CanDiscard));
    }

#if DEBUG
    // The Done screen as if the review's photos were moved or deleted, the last one
    // still busy and being retried; no file is touched.
    public void ShowDoneForCapture(CleanupAction action, bool withBusyFile)
    {
        var photos = Review!.CandidatesToActOn.Select(c => (c.Target, c.Photo)).ToList();
        StartDone(Review.PhotosToActOn);
        var busy = withBusyFile ? photos[^1] : default;
        _lastFailures = withBusyFile ? [(busy.Target, new FileFailure(busy.Photo, "busy", IsBusy: true))] : [];
        ShowResult(action, photos.GroupBy(p => p.Target).Select(g =>
        {
            var done = g.Where(p => !withBusyFile || p.Photo != busy.Photo).ToList();
            return (g.Key, new FileActionResult(done.Count, _lastFailures.Where(f => f.Target == g.Key).Select(f => f.Failure).ToList(),
                done.Sum(p => p.Photo.SizeBytes)));
        }).ToList());
        IsRetryingBusy = withBusyFile;
    }

    // The picked card as a scan of the saved pick starts; no file is read, so it stays.
    public void ShowScanStartingForCapture()
    {
        if (_cleanup is not null && AppServices.Database.LoadPick(_cleanup.Id) is { } savedPick)
            _pickedTimestamps = savedPick.Timestamps;
        PrepareScanRows();
    }
#endif

    [RelayCommand]
    private Task RetryScanAsync() =>
        _cleanup is null ? Task.CompletedTask : ScanThenReviewAsync(_cleanup.From, _cleanup.To);

    // ---------------------------------------------------------------- Review, Done

    [ObservableProperty]
    public partial ReviewViewModel? Review { get; set; }

    partial void OnReviewChanged(ReviewViewModel? oldValue, ReviewViewModel? newValue)
    {
        _ = oldValue?.StopPreparingThumbnailsAsync();
        newValue?.PrepareThumbnails();
    }

    private void ShowReview()
    {
        if (_cleanup is null)
            return;
        Review = new ReviewViewModel(_cleanup, ScanResults, FindPhotosPerCameras(), Targets, TargetsLine,
            hasAnyMatch: _scans.Any(s => s.For(_cleanup.Cameras).Match.Matched.Count > 0));
        Review.ToRemoveChanged += (_, _) => SaveWhatReviewRemoves();
        SaveWhatReviewRemoves();
        Step = CleanupFlowStep.Review;
    }

    // What Library's card shows: the photos Review would remove, with the ones kept by
    // hand (now or in an earlier visit) taken out, and the space that frees.
    private void SaveWhatReviewRemoves()
    {
        if (_cleanup is not { State: CleanupState.ReadyToAct } || Review is null)
            return;
        int photos = Review.PhotosToRemove;
        long bytes = Review.CandidatesToActOn.Sum(c => c.Photo.SizeBytes);
        if (_cleanup.ToRemoveCount == photos && _cleanup.ToRemoveBytes == bytes)
            return;
        _cleanup = _cleanup with { ToRemoveCount = photos, ToRemoveBytes = bytes };
        SaveCleanup();
    }

    public string? DefaultStageFolderFor(TargetSettings target) =>
        SyncTargets.DefaultStageFolders(Targets, _cleanup!.From, _cleanup.To).GetValueOrDefault(target);

    public IReadOnlyList<(TargetSettings Target, int Count, long Bytes)> CandidatesPerTarget() =>
        Review?.CandidatesToActOn
            .GroupBy(c => c.Target)
            .Select(g => (g.Key, g.Count(), g.Sum(c => c.Photo.SizeBytes)))
            .ToList() ?? [];

    private CleanupAction _lastAction;
    private Dictionary<TargetSettings, string> _lastStageFolders = [];
    private List<(TargetSettings Target, FileFailure Failure)> _lastFailures = [];

    public Task StageAsync(IReadOnlyDictionary<TargetSettings, string> stageFolders) =>
        ActOnAsync(CleanupAction.Staged, stageFolders,
            Review!.CandidatesToActOn.Select(t => (t.Target, t.Photo)).ToList());

    public Task DeleteAsync() =>
        ActOnAsync(CleanupAction.Deleted, new Dictionary<TargetSettings, string>(),
            Review!.CandidatesToActOn.Select(t => (t.Target, t.Photo)).ToList());

    [RelayCommand]
    private Task RetryFailedAsync() =>
        ActOnAsync(_lastAction, _lastStageFolders, FailedPhotos(), continuesLastRun: true);

    private List<(TargetSettings Target, PhotoFile Photo)> FailedPhotos() =>
        _lastFailures.Select(f => (f.Target, f.Failure.Photo)).ToList();

    // A file OneDrive is syncing is usually free again within seconds, so busy
    // files are tried again on their own before any failure is shown.
    private static readonly TimeSpan[] BusyRetryWaits = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];

    // The review stays locked until the result shows, and through the retries of
    // busy files, so no second run can start on the same photos.
    private async Task ActOnAsync(
        CleanupAction action, IReadOnlyDictionary<TargetSettings, string> stageFolders,
        List<(TargetSettings Target, PhotoFile Photo)> photos, bool continuesLastRun = false)
    {
        IsActing = true;
        AppServices.IsRunInProgress = true;
        try
        {
            if (!continuesLastRun)
                StartDone(Review!.PhotosToActOn);
            if (Review is { } review)
                await review.StopPreparingThumbnailsAsync();
            await ActAndShowResultAsync(action, stageFolders, photos);
            // Only when every failure is a busy file: any other failure leaves the
            // cleanup to retry by hand, and the busy ones with it.
            foreach (var wait in BusyRetryWaits)
            {
                if (_lastFailures.Count == 0 || !_lastFailures.All(f => f.Failure.IsBusy))
                    break;
                IsRetryingBusy = true;
                await Task.Delay(wait);
                await ActAndShowResultAsync(action, stageFolders, FailedPhotos());
            }
        }
        finally
        {
            IsRetryingBusy = false;
            AppServices.IsRunInProgress = false;
            IsActing = false;
        }
    }

    private async Task ActAndShowResultAsync(
        CleanupAction action, IReadOnlyDictionary<TargetSettings, string> stageFolders,
        List<(TargetSettings Target, PhotoFile Photo)> photos)
    {
        // Each retry is a run of its own in History, with its own photos.
        if (action == CleanupAction.Deleted)
            await ThumbnailCache.KeepSomeAsync(photos, p => p.Target, p => p.Photo.Path);
        var ranAt = DateTimeOffset.Now;
        var ownerWindow = App.MainWindow.Handle;
        var photoOfCopy = ActPhotosByPath(photos);
        var recorded = new List<(long RunId, ActPhoto? Photo, bool Succeeded)>();
        // Each target's run is saved before its first file and each photo as it's
        // done, so a crash or power loss still leaves a record (finished at the
        // next start) of what moved or was deleted.
        var perTarget = await Task.Run(() => photos
            .GroupBy(p => p.Target)
            .Select(g =>
            {
                var targetPhotos = g.Select(p => p.Photo).ToList();
                var started = new CleanupRun(_cleanup!.Id, ranAt, action, g.Key,
                    action == CleanupAction.Staged ? stageFolders[g.Key] : null, 0, 0, 0)
                {
                    WentToRecycleBin = action == CleanupAction.Deleted ? DeletesGoToRecycleBin(g.Key) : null,
                };
                long runId = AppServices.Database.StartRun(started);
                void Record(RunFile file)
                {
                    var withPhoto = file with { Photo = photoOfCopy.TryGetValue(file.Path, out var photo) ? photo : null };
                    AppServices.Database.RecordRunFile(runId, withPhoto);
                    lock (recorded)
                        recorded.Add((runId, withPhoto.Photo, withPhoto.Succeeded));
                }
                var result = action == CleanupAction.Staged
                    ? FileActions.MoveToStageFolder(targetPhotos, stageFolders[g.Key], g.Key.FolderPath, Record)
                    : DeleteFrom(g.Key, targetPhotos, Record, ownerWindow);
                return (Target: g.Key, Result: result, Run: started with
                {
                    Id = runId,
                    SucceededCount = result.SucceededCount,
                    FailedCount = result.Failures.Count,
                    FreedBytes = action == CleanupAction.Deleted ? result.SucceededBytes : 0,
                });
            })
            .ToList());

        var photosCompletedPerRun = PhotosCompleted.PerRun(recorded);
        var runs = perTarget.Select(r => r.Run with { PhotosCompleted = photosCompletedPerRun?.GetValueOrDefault(r.Run.Id) }).ToList();
        int succeeded = runs.Sum(r => r.SucceededCount);
        int photosCompleted = runs.Sum(r => r.PhotosCompleted ?? r.SucceededCount);

        int failed = runs.Sum(r => r.FailedCount);
        // Photos staged earlier and still waiting keep it Staged after the rest are
        // deleted. Checked in the background: a stage folder can be on a NAS.
        bool earlierPhotosStillStaged = action == CleanupAction.Deleted && failed == 0
            && await Task.Run(() => !StagedPhotos.Load(AppServices.Database, _cleanup!.Id).IsVerifiedEmpty);
        // A Live Photo whose video went before its photo failed frees space
        // without completing a photo; that space still counts.
        if (succeeded > 0 || runs.Sum(r => r.FreedBytes) > 0)
        {
            // Only a complete run moves the cleanup on: with failures left it stays
            // Ready to act, so Library can reopen it and the rest can be retried.
            _cleanup = _cleanup! with
            {
                State = failed > 0 ? CleanupState.ReadyToAct
                    : action == CleanupAction.Staged || earlierPhotosStillStaged
                        ? CleanupState.Staged
                        : CleanupState.Done,
                // Photos, as Review counts them: one with a copy left on any backup is still to remove.
                ToRemoveCount = failed > 0 ? Math.Max(0, photoOfCopy.Values.Select(p => p.Number).Distinct().Count() - photosCompleted) : _cleanup.ToRemoveCount,
                StagedCount = action == CleanupAction.Staged ? _cleanup.StagedCount + succeeded : _cleanup.StagedCount,
                RemovedCount = action == CleanupAction.Deleted ? _cleanup.RemovedCount + photosCompleted : _cleanup.RemovedCount,
                FreedBytes = _cleanup.FreedBytes + runs.Sum(r => r.FreedBytes),
                KeptByUserCount = Review?.KeptByUserCount ?? _cleanup.KeptByUserCount,
                LastActivityAt = ranAt,
            };
        }
        // With failures left, what's left to free isn't known, even when nothing completed:
        // a Live Photo's video can have gone before its photo failed.
        _cleanup = _cleanup! with { HasEverRun = true, ToRemoveBytes = failed > 0 ? null : _cleanup.ToRemoveBytes };
        AppServices.Database.CompleteRunsWithCleanup(_cleanup, runs);

        _lastAction = action;
        _lastStageFolders = stageFolders.ToDictionary();
        _lastFailures = perTarget.SelectMany(r => r.Result.Failures.Select(f => (r.Target, f))).ToList();
        ShowResult(action, perTarget.Select(r => (r.Target, r.Result)).ToList());
    }

    // Each file as a copy of a photo Done shows, numbered within this act, with how many
    // of that photo's copies it acts on: a photo on two backups is two files, one photo.
    private Dictionary<string, ActPhoto> ActPhotosByPath(List<(TargetSettings Target, PhotoFile Photo)> photos)
    {
        var numberOfCopy = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int number = 0; number < DonePhotos.Count; number++)
            foreach (var copy in DonePhotos[number].Copies)
                numberOfCopy.TryAdd(copy.Path, number);
        var numbered = photos.Where(p => numberOfCopy.ContainsKey(p.Photo.Path)).ToList();
        var copiesOf = numbered.GroupBy(p => numberOfCopy[p.Photo.Path]).ToDictionary(g => g.Key, g => g.Count());
        var photoOfCopy = new Dictionary<string, ActPhoto>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, photo) in numbered)
            photoOfCopy.TryAdd(photo.Path, new ActPhoto(numberOfCopy[photo.Path], copiesOf[numberOfCopy[photo.Path]]));
        return photoOfCopy;
    }

    private static FileActionResult DeleteFrom(
        TargetSettings target, List<PhotoFile> photos, Action<RunFile> onPhotoDone, IntPtr ownerWindow) =>
        DeletesGoToRecycleBin(target)
            ? FileActions.MoveToRecycleBin(photos, onPhotoDone, ownerWindow)
            : FileActions.DeletePermanently(photos, onPhotoDone);

    public static bool DeletesGoToRecycleBin(TargetSettings target) => FileActions.HasRecycleBin(target.FolderPath);

    // A network folder's photos are deleted past the Windows Recycle Bin; they
    // can only be restored if the NAS keeps its own recycle bin for the share.
    // The NAS is asked off the UI thread, and given up on after a few seconds:
    // one that dropped off the network would otherwise freeze the app until the
    // SMB request times out.
    public static async Task<IReadOnlyDictionary<TargetSettings, string?>> NasRecycleBinFoldersAsync(
        IReadOnlyCollection<TargetSettings> targets)
    {
        var probe = Task.Run(() => targets.ToDictionary(t => t, t => new FolderTarget(t.Name, t.FolderPath).NasRecycleBinFolder()));
        return await Task.WhenAny(probe, Task.Delay(TimeSpan.FromSeconds(3))) == probe
            ? await probe
            : targets.ToDictionary(t => t, _ => (string?)null);
    }

    // Before the Delete dialog opens: the review is locked as during a run, so
    // nothing can be staged, deleted or left while the NAS answers.
    public async Task<IReadOnlyDictionary<TargetSettings, string?>> CheckNasRecycleBinsBeforeDeleteAsync()
    {
        IsActing = true;
        try
        {
            return await NasRecycleBinFoldersAsync(CandidatesPerTarget().Select(t => t.Target).ToList());
        }
        finally
        {
            IsActing = false;
        }
    }

    // Before Stage or Delete: the review is locked as during a run while the Store
    // license is read and any purchase prompt is open, so the flow can't be left or
    // changed behind it.
    public async Task<bool> MayActAsync(Func<Guid?, Task<bool>> allowAct)
    {
        IsActing = true;
        try
        {
            return await allowAct(_cleanup?.Id);
        }
        finally
        {
            IsActing = false;
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PickAgainCommand), nameof(PickInGooglePhotosCommand), nameof(PickErrorActionCommand), nameof(BackToLibraryCommand), nameof(ViewHistoryCommand), nameof(ReviewAndDeleteCommand))]
    public partial bool IsActing { get; set; }

    // Leaving mid-run would let the same cleanup be reopened and scanned or acted
    // on again while files are still moving, with two screens saving its state.
    partial void OnIsActingChanged(bool value)
    {
        if (Review is not null)
            Review.IsActionRunning = value;
        ShellPage.Current?.SetNavigationLocked(value);
        OnPropertyChanged(nameof(CanDiscard));
        OnPropertyChanged(nameof(CanChangeRange));
    }

    // ---------------------------------------------------------------- Done

    // What moved or was deleted so far, per target, across retries of the same run.
    private Dictionary<TargetSettings, FileActionResult> _resultSoFar = [];

    // Every photo the run acts on, shown on the Done screen; ones still failing are faded.
    public ObservableCollection<DonePhotoViewModel> DonePhotos { get; } = [];

    public ObservableCollection<ResultFailureRow> ResultFailures { get; } = [];

    // Null after Mark as done: nothing was moved or deleted.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStagedResult), nameof(IsDeletedResult), nameof(IsNothingResult), nameof(HasResultTitle), nameof(EndsWithLibraryButtons))]
    public partial CleanupAction? ResultAction { get; set; }

    public bool IsStagedResult => ResultAction == CleanupAction.Staged;
    public bool IsDeletedResult => ResultAction == CleanupAction.Deleted;
    public bool IsNothingResult => ResultAction is null;

    // After deleting, the freed size stands in for the title.
    public bool HasResultTitle => !IsDeletedResult;

    // After moving, the review folder is the way on; otherwise Library or History.
    public bool EndsWithLibraryButtons => !IsStagedResult;

    [ObservableProperty]
    public partial string ResultTitle { get; set; } = "";

    [ObservableProperty]
    public partial string ResultMessage { get; set; } = "";

    // Shown with the failures once retrying is over.
    [ObservableProperty]
    public partial string ResultFailureMessage { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsFailures))]
    public partial bool ResultHasFailures { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsFailures))]
    public partial bool IsRetryingBusy { get; set; }

    public bool ShowsFailures => ResultHasFailures && !IsRetryingBusy;

    [ObservableProperty]
    public partial string BusyText { get; set; } = "";

    // Counted up on the Done screen after deleting.
    [ObservableProperty]
    public partial long FreedBytes { get; set; }

    // A photo matched on several backups is one photo, as in Review.
    private static IEnumerable<PhotoFile> OnePerPhoto(IEnumerable<(PhotoFile Photo, ISyncTarget Target)> matched) =>
        CopiesOfEachPhoto(matched).Select(copies => copies[0]);

    private static IReadOnlyList<IReadOnlyList<PhotoFile>> CopiesOfEachPhoto(IEnumerable<(PhotoFile Photo, ISyncTarget Target)> photos) =>
        TargetCopies.Group(photos.ToList(), p => p.Photo, p => p.Target).Select(copies => copies.Select(c => c.Photo).ToList()).ToList();

    [ObservableProperty]
    public partial string FreedOnText { get; set; } = "";

    // One per photo, as Review tiles them: a photo on two backups is acted on twice.
    private void StartDone(IReadOnlyList<PhotoToActOn> photos)
    {
        _resultSoFar = [];
        DonePhotos.Clear();
        foreach (var photo in photos)
            DonePhotos.Add(new DonePhotoViewModel(photo));
    }

    private void ShowResult(CleanupAction action, List<(TargetSettings Target, FileActionResult Result)> perTarget)
    {
        foreach (var (target, result) in perTarget)
            _resultSoFar[target] = _resultSoFar.TryGetValue(target, out var before)
                ? new FileActionResult(before.SucceededCount + result.SucceededCount, result.Failures, before.SucceededBytes + result.SucceededBytes)
                : result;
        long bytes = _resultSoFar.Values.Sum(r => r.SucceededBytes);
        int failed = _lastFailures.Count;
        var failedPaths = _lastFailures.Select(f => f.Failure.Photo.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var photo in DonePhotos)
            photo.HasFailed = photo.Copies.Any(c => failedPaths.Contains(c.Path));
        // Photos, not files: Result_SomeFailed below counts the files, listed by backup.
        int succeeded = DonePhotos.Count(p => !p.HasFailed);
        int failedPhotos = DonePhotos.Count(p => p.HasFailed);
        var targetNames = string.Join(", ", _resultSoFar.Keys.Select(t => t.Name));

        var media = _cleanup?.Media;
        bool areVideos = media == MediaFilter.Videos;
        ResultAction = action;
        // Announced even when unchanged (all failed, or empty files): the page counts up
        // and fades the deleted photos on it.
        long freed = action == CleanupAction.Deleted ? bytes : 0;
        if (freed == FreedBytes)
            OnPropertyChanged(nameof(FreedBytes));
        else
            FreedBytes = freed;
        FreedOnText = AppText.Strings.Format("Done_FreedOn", targetNames);
        ResultTitle = action == CleanupAction.Staged
            ? areVideos ? AppText.Strings.Plural("Done_VideosMovedTitle", succeeded) : AppText.Strings.Plural("Done_MovedTitle", succeeded)
            : "";
        ResultMessage = action == CleanupAction.Staged
            ? AppText.Strings.Plural("Done_MovedMessage", succeeded, targetNames, FileSizeText.Format(bytes))
            : media == MediaFilter.Videos
                ? $"{AppText.Strings.Plural("Done_VideosRemoved", succeeded)} {AppText.Strings.Get("Done_PhotosLeftAlone")}"
            : media == MediaFilter.Photos
                ? $"{AppText.Strings.Plural("Done_Removed", succeeded)} {AppText.Strings.Get("Done_VideosLeftAlone")}"
            : failed > 0
                ? AppText.Strings.Plural("Done_Removed", succeeded)
                : AppText.Strings.Plural("Done_RemovedMessage", succeeded, targetNames, Title);
        ResultFailureMessage = failed > 0 ? AppText.Strings.Plural("Result_SomeFailed", failed, Title) : "";
        ResultHasFailures = failed > 0;
        BusyText = failed > 0
            ? areVideos ? AppText.Strings.Plural("Done_VideosBusy", failedPhotos, _lastFailures[0].Failure.Photo.FileName)
                : AppText.Strings.Plural("Done_Busy", failedPhotos, _lastFailures[0].Failure.Photo.FileName)
            : "";

        ResultFailures.Clear();
        foreach (var (target, failure) in _lastFailures)
            ResultFailures.Add(new ResultFailureRow(failure.Photo.FileName, target.Name, failure.Reason));

        NotifyTitleChanged();
        ReviewAndDeleteCommand.NotifyCanExecuteChanged();
        _ = ShowTrialCardIfFreeAsync();
        ShowYearSoFar(action);
        Step = CleanupFlowStep.Done;
    }

    // After a delete: this year's space freed, as on Library, with this cleanup's bar
    // standing out.
    [ObservableProperty]
    public partial bool ShowsYearSoFar { get; set; }

    public FreedInYear? YearSoFar { get; private set; }

    public FreedBar? ThisCleanupsBar { get; private set; }

    public string YearSoFarEyebrow => YearSoFar is null ? "" : AppText.Strings.Format("Done_YearSoFar", YearSoFar.Year).ToUpper(Core.Localization.DisplayLanguage.Culture);

    public string YearSoFarTotal => YearSoFar is null ? "" : AppText.Strings.Format("History_Freed", FileSizeText.Format(YearSoFar.Bytes));

    public string YearSoFarLine => YearSoFar is null ? ""
        : $"{AppText.Strings.Plural("Library_FreedPhotos", YearSoFar.PhotosRemoved)} {AppText.Strings.Plural("Library_FreedInCleanups", YearSoFar.Cleanups)}";

    private void ShowYearSoFar(CleanupAction action)
    {
        var freed = action == CleanupAction.Deleted && _cleanup is not null
            ? LibraryOverview.Freed(AppServices.Database.LoadFreedByDeletes(), AppServices.Database.LoadCleanups(), DateTime.Now.Year)
            : null;
        YearSoFar = freed is { Bytes: > 0 } ? freed : null;
        // Past a dozen cleanups the bars are the months the deletes ran in.
        var today = DateOnly.FromDateTime(DateTime.Now);
        ThisCleanupsBar = YearSoFar?.Bars.FirstOrDefault(b => b.IsMonth
            ? b.From <= today && today <= b.To
            : b.CleanupId == _cleanup!.Id);
        OnPropertyChanged(nameof(YearSoFarEyebrow));
        OnPropertyChanged(nameof(YearSoFarTotal));
        OnPropertyChanged(nameof(YearSoFarLine));
        ShowsYearSoFar = YearSoFar is not null;
        // A retry after a partial delete changes the bars while the card stays shown.
        OnPropertyChanged(nameof(ShowsYearSoFar));
    }

    // The trial's one cleanup, on a copy not bought: Done says it was free, and what
    // the ones after it cost.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsTrialCard))]
    public partial string? TrialCardText { get; set; }

    [ObservableProperty]
    public partial string TrialBuyText { get; set; } = AppText.Strings.Get("Purchase_Buy");

    public bool ShowsTrialCard => TrialCardText is not null;

    private async Task ShowTrialCardIfFreeAsync()
    {
        await StoreLicense.RefreshAsync();
        if (StoreLicense.IsPurchased || _cleanup is null || StoreLicense.FreeCleanup()?.Id != _cleanup.Id)
        {
            TrialCardText = null;
            return;
        }
        string? price = await StoreLicense.PriceAsync();
        // Bought meanwhile (a retry shows Done again while the price is read).
        if (StoreLicense.IsPurchased)
        {
            TrialCardText = null;
            return;
        }
        TrialBuyText = price is null ? AppText.Strings.Get("Purchase_Buy") : AppText.Strings.Format("Purchase_BuyForPrice", price);
        TrialCardText = price is null
            ? AppText.Strings.Format("Done_TrialNoPrice", Title)
            : AppText.Strings.Format("Done_Trial", Title, price);
    }

    [RelayCommand]
    private async Task BuyAsync()
    {
        if (await PurchaseDialog.PurchaseAsync())
            TrialCardText = null;
    }

    // Called once the Done screen shows, so the deleted photos fade as the size counts up.
    public void FadeDeletedPhotos()
    {
        if (!IsDeletedResult)
            return;
        foreach (var photo in DonePhotos)
            photo.IsGone = !photo.HasFailed;
    }

    // Only once every photo is in the review folder: emptying it there marks the cleanup
    // Done, which would leave the photos that failed to move behind.
    private bool CanReviewStaged() => !IsActing && _cleanup is { State: CleanupState.Staged };

    [RelayCommand(CanExecute = nameof(CanReviewStaged))]
    private void ReviewAndDelete()
    {
        if (_cleanup is not null)
            ShellPage.Current?.OpenStagedReview(_cleanup.Id);
    }

    [RelayCommand(CanExecute = nameof(CanLeave))]
    private void ViewHistory() => ShellPage.Current?.ShowHistory();

    // A scan with nothing to remove, or a review where every candidate was kept,
    // still finishes the cleanup; nothing is moved or deleted.
    [RelayCommand]
    private async Task MarkAsDoneAsync()
    {
        if (_cleanup is not { Id: var id, HasEverRun: var hasEverRun })
            return;
        // Photos moved before, say when the rest couldn't be, still wait to be deleted. A
        // review folder on a network can be slow to answer.
        StagedInventory? staged;
        IsActing = true;
        try
        {
            staged = hasEverRun ? await Task.Run(() => StagedPhotos.Load(AppServices.Database, id)) : null;
        }
        finally
        {
            IsActing = false;
        }
        bool mayBeStaged = staged is { IsVerifiedEmpty: false };
        _cleanup = _cleanup with
        {
            State = mayBeStaged ? CleanupState.Staged : CleanupState.Done,
            StagedCount = mayBeStaged ? _cleanup.StagedCount : 0,
            ToRemoveCount = 0,
            ToRemoveBytes = 0,
            KeptByUserCount = Review?.KeptByUserCount ?? _cleanup.KeptByUserCount,
            LastActivityAt = DateTimeOffset.Now,
        };
        SaveCleanup();
        ResultAction = null;
        ResultTitle = AppText.Strings.Get("Result_NothingToRemove");
        ResultMessage = !mayBeStaged ? AppText.Strings.Format("Result_MarkedDone", Title)
            : staged!.Photos.Count > 0 ? AppText.Strings.Format("Result_StillInReviewFolder", Title)
            : AppText.Strings.Format("Result_CantCheckReviewFolder", string.Join(", ", staged.UnreachableFolders), Title);
        ResultHasFailures = false;
        FreedBytes = 0;
        DonePhotos.Clear();
        ResultFailures.Clear();
        _lastFailures = [];
        NotifyTitleChanged();
        Step = CleanupFlowStep.Done;
    }

    [RelayCommand(CanExecute = nameof(CanLeave))]
    private void BackToLibrary()
    {
        CancelRunningWork();
        BackToLibraryRequested?.Invoke(this, EventArgs.Empty);
    }

    // Not while a pick or a scan is running: either would save the cleanup again
    // when it finishes. Not once files were moved or deleted (see CanBeDiscarded).
    public bool CanDiscard => _cleanup is { CanBeDiscarded: true } && !IsActing
        && (Step == CleanupFlowStep.Review
            || (Step == CleanupFlowStep.Pick && !IsPicking && !IsReadingTakeout && !IsScanRunning));

    public bool Discard()
    {
        CancelRunningWork();
        return AppServices.Database.DiscardCleanup(_cleanup!.Id);
    }

    public void CancelRunningWork()
    {
        _pickCancellation?.Cancel();
        _takeoutCancellation?.Cancel();
        _scanCancellation?.Cancel();
        _ = Review?.StopPreparingThumbnailsAsync();
    }

    // ---------------------------------------------------------------- helpers

    private void NotifyTitleChanged()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(RangeDaysLine));
        OnPropertyChanged(nameof(CanDiscard));
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SaveCleanup() => AppServices.Database.SaveCleanup(_cleanup!);

    private static List<Cleanup> AllCleanups() => AppServices.Database.LoadCleanups();

}
