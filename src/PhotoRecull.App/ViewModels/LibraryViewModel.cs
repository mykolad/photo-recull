using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.ViewModels;

public sealed record CoverageSegment(Guid CleanupId, DateOnly From, DateOnly To, LibraryCardStatus Status, string Tooltip);

public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly DateOnly _today = DateOnly.FromDateTime(DateTime.Today);
    private readonly List<Cleanup> _cleanups;
    private int _earliestCoverageYear;

    public LibraryViewModel()
    {
        var cleanups = _cleanups = AppServices.Database.LoadCleanups();

        // The uncovered days are the Next cleanup card's, not a card of their own.
        var covers = AppServices.Database.LoadCoverPaths();
        foreach (var entry in LibraryTimeline.CleanupsAndGapsNewestFirst(cleanups, _today).OfType<CleanupEntry>())
            Cards.Add(new LibraryCardViewModel(entry.Cleanup, covers.GetValueOrDefault(entry.Cleanup.Id) ?? [], Open));

        Next = LibraryOverview.NextCleanup(cleanups, _today);
        Freed = LibraryOverview.Freed(AppServices.Database.LoadFreedByDeletes(), cleanups, _today.Year);
        FreedBars = FreedBarsOf(Freed);

        CoverageSegments = cleanups
            .Select(c => new CoverageSegment(c.Id, c.From, c.To, LibraryCardViewModel.StatusOf(c.State),
                $"{DateRangeLabel.Format(c.From, c.To)} · {LibraryCardViewModel.StatusLabel(LibraryCardViewModel.StatusOf(c.State))}"))
            .ToList();

        var gaps = NotCleanedGaps = LibraryTimeline.FindNotCleanedGaps(cleanups, _today);
        NotCleanedNote = gaps.Count == 0
            ? (cleanups.Count == 0 ? AppText.Strings.Get("Library_Empty") : AppText.Strings.Get("Library_AllCleaned"))
            : AppText.Strings.Format("Library_NotCleanedYet", string.Join(", ", gaps.Select(g =>
                g.To == _today ? DateRangeLabel.FormatUntilToday(g.From) : DateRangeLabel.Format(g.From, g.To))));

        _earliestCoverageYear = cleanups.Count == 0 ? _today.Year : cleanups.Min(c => c.From.Year);
        CoverageYear = _today.Year;
    }

    public ObservableCollection<LibraryCardViewModel> Cards { get; } = [];

    // Staged photos deleted or moved by hand (e.g. in File Explorer from "Open folder")
    // leave a cleanup Staged until something checks its stage folders. Library checks
    // each time it opens, away from the UI thread, since a NAS can be slow or off.
    // IsOutdated says whether Library should be rebuilt: a state changed since it was
    // read, here or by the check of a Library opened earlier. Message says which
    // cleanups this check made Done, if any.
    public async Task<(bool IsOutdated, string? Message)> SettleStagedCleanupsAsync()
    {
        if (!_cleanups.Any(c => c.State == CleanupState.Staged))
            return (false, null);
        var (settled, now) = await Task.Run(() =>
            (StagedPhotos.SettleStagedCleanups(AppServices.Database), AppServices.Database.LoadCleanups()));
        var shown = _cleanups.ToDictionary(c => c.Id, c => c.State);
        bool isOutdated = now.Count != shown.Count
            || now.Any(c => !shown.TryGetValue(c.Id, out var state) || state != c.State);
        return (isOutdated, settled switch
        {
            [] => null,
            [var cleanup] => AppText.Strings.Format("Toast_CleanupNowDone", DateRangeLabel.Format(cleanup.From, cleanup.To)),
            _ => AppText.Strings.Plural("Toast_CleanupsNowDone", settled.Count),
        });
    }

    // Photos still in a review folder, measured in the background: a stage folder can be on a NAS.
    public async Task ShowReviewFolderReminderAsync()
    {
        var staged = _cleanups.Where(c => c.State == CleanupState.Staged).OrderBy(c => c.From).ToList();
        if (staged.Count == 0)
            return;
        // A folder that can't be checked (a NAS that's off) keeps the saved count and no
        // size; one that can counts what's still there, some maybe deleted by hand.
        var stillThere = await Task.Run(() =>
        {
            var everyStageRun = StagedPhotos.LoadEveryStageRun(AppServices.Database);
            var owners = new StagePathOwners(everyStageRun);
            return staged
                .Select(c => (c.Id, Inventory: StagedPhotos.StillStaged(everyStageRun.Where(r => r.Run.CleanupId == c.Id), owners)))
                .Where(c => c.Inventory.UnreachableFolders.Count == 0)
                .ToDictionary(c => c.Id, c => (c.Inventory.Photos.Count, Bytes: c.Inventory.Photos.Sum(p => p.WithSizeRead().SizeBytes)));
        });
        // Emptied by hand: Library settles it as Done next.
        staged.RemoveAll(c => stillThere.TryGetValue(c.Id, out var left) && left.Count == 0);
        if (staged.Count == 0)
            return;
        foreach (var card in Cards)
            if (stillThere.TryGetValue(card.Cleanup.Id, out var left) && left.Count > 0)
                card.ShowReviewFolder(left.Count, left.Bytes);
        int photos = staged.Sum(c => stillThere.TryGetValue(c.Id, out var left) ? left.Count : c.StagedCount);
        ReviewFolderReminderTitle = staged.Count == 1
            ? AppText.Strings.Plural("Library_ReviewFolderReminder", photos, DateRangeLabel.Format(staged[0].From, staged[0].To))
            : AppText.Strings.Plural("Library_ReviewFolderReminderMany", photos, staged.Count);
        ReviewFolderReminderMessage = staged.All(c => stillThere.ContainsKey(c.Id))
            ? AppText.Strings.Format("Library_ReviewFolderReminderMessage", FileSizeText.Format(staged.Sum(c => stillThere[c.Id].Bytes)))
            : AppText.Strings.Get("Library_ReviewFolderReminderMessageNoSize");
        _reminderCleanup = staged[0];
        HasReviewFolderReminder = true;
    }

    private Cleanup? _reminderCleanup;

    [ObservableProperty]
    public partial bool HasReviewFolderReminder { get; set; }

    [ObservableProperty]
    public partial string ReviewFolderReminderTitle { get; set; } = "";

    [ObservableProperty]
    public partial string ReviewFolderReminderMessage { get; set; } = "";

    [RelayCommand]
    private void OpenReviewFolder()
    {
        if (_reminderCleanup is { } cleanup)
            Open(cleanup);
    }

    // ---------------------------------------------------------------- Next cleanup

    private NextCleanupFacts Next { get; }

    public bool IsFirstCleanup => Next.IsFirst;
    public bool IsCaughtUp => Next.IsCaughtUp;
    public bool HasUncoveredDays => !Next.IsFirst && !Next.IsCaughtUp;
    public bool HasCadence => HasUncoveredDays && Next.UsualIntervalDays is not null;
    public bool HasNoCadence => HasUncoveredDays && Next.UsualIntervalDays is null;

    public string NextEyebrow => (Next.IsFirst ? AppText.Strings.Get("Library_FirstCleanupEyebrow") : AppText.Strings.Get("Library_NextCleanupEyebrow"))
        .ToUpper(Core.Localization.DisplayLanguage.Culture);

    public string UncoveredDaysNumber => Next.UncoveredDays.ToString("N0", Core.Localization.DisplayLanguage.Culture);

    public string UncoveredDaysLabel => AppText.Strings.Plural("Library_DaysNotCleanedUp", Next.UncoveredDays);

    public string UncoveredRange => Next.StartFrom is { } from ? DateRangeLabel.FormatUntilToday(from) : "";

    public double CadencePercent => (Next.CadenceFill ?? 0) * 100;

    public bool IsLongerThanUsual => Next.IsLongerThanUsual;

    public string CadenceText => Next.UsualIntervalWeeks switch
    {
        null => "",
        1 => Next.IsLongerThanUsual
            ? AppText.Strings.Get("Library_LongerThanUsualWeekly")
            : AppText.Strings.Get("Library_UsuallyWeekly"),
        int weeks => Next.IsLongerThanUsual
            ? AppText.Strings.Plural("Library_LongerThanUsual", weeks)
            : AppText.Strings.Plural("Library_UsuallyEvery", weeks),
    };

    public string LastEndedText => Next.LastCoveredDay is { } day
        ? AppText.Strings.Format("Library_LastEnded", DateRangeLabel.FormatDay(day))
        : "";

    public string StartHint => Next.StartFrom is { } from
        ? AppText.Strings.Format("Library_StartFromHint", DateRangeLabel.FormatDay(from))
        : AppText.Strings.Get("Library_NothingMovesUntilYouSay");

    public string StartButtonText => Next.IsFirst ? AppText.Strings.Get("Library_StartFirstCleanup") : AppText.Strings.Get("Library_StartCleanup");

    // ---------------------------------------------------------------- Freed

    private FreedInYear Freed { get; }

    public IReadOnlyList<FreedBarViewModel> FreedBars { get; }

    // Every bar on one row, however few.
    public int FreedBarColumns => Math.Max(1, FreedBars.Count);

    public bool HasFreed => Freed.Bytes > 0;
    public bool HasNothingFreed => !HasFreed;

    public string FreedEyebrow => AppText.Strings.Format("Library_FreedInYear", Freed.Year).ToUpper(Core.Localization.DisplayLanguage.Culture);

    public string FreedTotal => FileSizeText.Format(Freed.Bytes);

    public string FreedLine => $"{AppText.Strings.Plural("Library_FreedPhotos", Freed.PhotosRemoved)} {AppText.Strings.Plural("Library_FreedInCleanups", Freed.Cleanups)}";

    public string NothingFreedTitle => _cleanups.Any(c => c.FreedBytes > 0)
        ? AppText.Strings.Format("Library_NothingFreedInYear", Freed.Year)
        : AppText.Strings.Get("Library_NothingFreedYet");

    public string NothingFreedText => Freed.LastYearBytes > 0
        ? AppText.Strings.Format("Library_LastYearFreed", FileSizeText.Format(Freed.LastYearBytes))
        : AppText.Strings.Get("Library_FreedShowsHere");

    private const double TallestBar = 56;
    private const double ShortestBar = 3;

    private static List<FreedBarViewModel> FreedBarsOf(FreedInYear freed)
    {
        long most = freed.Bars.Count == 0 ? 0 : freed.Bars.Max(b => b.Bytes);
        return freed.Bars.Select(bar => new FreedBarViewModel(
            Math.Max(ShortestBar, TallestBar * bar.Bytes / most),
            bar.IsMonth ? MonthLabel(bar.From) : ShortRange(bar.From, bar.To),
            $"{(bar.IsMonth ? MonthLabel(bar.From) : DateRangeLabel.Format(bar.From, bar.To))} · {FileSizeText.Format(bar.Bytes)}"))
            .ToList();
    }

    private static string MonthLabel(DateOnly day) => day.ToString("MMM", Core.Localization.DisplayLanguage.Culture);

    // "Oct", or "Jan–Feb" across months.
    private static string ShortRange(DateOnly from, DateOnly to) =>
        from.Year == to.Year && from.Month == to.Month ? MonthLabel(from) : $"{MonthLabel(from)}–{MonthLabel(to)}";

    public IReadOnlyList<CoverageSegment> CoverageSegments { get; }

    public IReadOnlyList<NotCleanedGap> NotCleanedGaps { get; }

    public DateOnly Today => _today;

    public string NotCleanedNote { get; }

    public bool HasNoCleanups => CoverageSegments.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowPreviousYearCommand), nameof(ShowNextYearCommand))]
    public partial int CoverageYear { get; set; }

    [RelayCommand(CanExecute = nameof(CanShowPreviousYear))]
    private void ShowPreviousYear() => CoverageYear--;

    private bool CanShowPreviousYear() => CoverageYear > _earliestCoverageYear;

    [RelayCommand(CanExecute = nameof(CanShowNextYear))]
    private void ShowNextYear() => CoverageYear++;

    private bool CanShowNextYear() => CoverageYear < _today.Year;

    public void ShowCoverageYear(int year) => CoverageYear = Math.Clamp(year, _earliestCoverageYear, _today.Year);

    [RelayCommand]
    private Task NewCleanupAsync() => ShellPage.Current?.StartNewCleanupAsync() ?? Task.CompletedTask;

    public void OpenCleanup(Guid cleanupId)
    {
        if (_cleanups.FirstOrDefault(c => c.Id == cleanupId) is { } cleanup)
            Open(cleanup);
    }

    // Library is rebuilt afterwards: the cards, Coverage and the gaps all change.
    public void Discard(Cleanup cleanup)
    {
        var label = DateRangeLabel.Format(cleanup.From, cleanup.To);
        bool discarded = AppServices.Database.DiscardCleanup(cleanup.Id);
        ShellPage.Current?.ShowLibrary();
        if (discarded)
            ShellPage.Current?.ShowToast(AppText.Strings.Format("Toast_Discarded", label));
        else
            ShellPage.Current?.ShowToast(AppText.Strings.Format("Toast_CantDiscard", label), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
    }

    // A cleanup repeats the cull on the targets chosen when it started, as long as
    // their folders are still configured, under the names they have now;
    // cleanups saved before targets were recorded (or whose targets have all been
    // removed since) use the current ones.
    private static List<TargetSettings> TargetsToReopen(Cleanup cleanup)
    {
        var configured = AppServices.Database.LoadSettings().Targets;
        var stillConfigured = cleanup.Targets is { } chosen
            ? configured.Where(target => chosen.Any(c => SyncTargets.IsSameFolder(c, target))).ToList()
            : [];
        return stillConfigured.Count > 0 ? stillConfigured : configured;
    }

    // A Staged cleanup opens its staged photos; every other state reopens the
    // cleanup at its saved pick.
    private void Open(Cleanup cleanup)
    {
        if (cleanup.State == CleanupState.Staged)
        {
            ShellPage.Current?.OpenStagedReview(cleanup.Id);
            return;
        }
        ShellPage.Current?.OpenCleanupFlow(new CleanupFlowRequest(cleanup.Id, TargetsToReopen(cleanup)));
    }
}
