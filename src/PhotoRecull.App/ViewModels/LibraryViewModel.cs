using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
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

        foreach (var entry in LibraryTimeline.CleanupsAndGapsNewestFirst(cleanups, _today))
            Cards.Add(entry switch
            {
                NotCleanedGap gap => LibraryCardViewModel.ForGap(gap, _today, StartCleanupFor),
                CleanupEntry cleanup => LibraryCardViewModel.ForCleanup(cleanup.Cleanup, OpenCleanup),
                _ => throw new InvalidOperationException(),
            });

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

        ContinueCleanup = cleanups
            .Where(c => c.State == CleanupState.ReadyToAct)
            .OrderByDescending(c => c.LastActivityAt)
            .FirstOrDefault();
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

    public IReadOnlyList<CoverageSegment> CoverageSegments { get; }

    public IReadOnlyList<NotCleanedGap> NotCleanedGaps { get; }

    public DateOnly Today => _today;

    public string NotCleanedNote { get; }

    public bool HasNoCleanups => CoverageSegments.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowPreviousYearCommand), nameof(ShowNextYearCommand))]
    public partial int CoverageYear { get; set; }

    private Cleanup? ContinueCleanup { get; }

    public bool IsContinueVisible => ContinueCleanup is not null;

    public string ContinueText => ContinueCleanup is { } c ? AppText.Strings.Format("Library_ContinueRange", DateRangeLabel.Format(c.From, c.To)) : "";

    [RelayCommand(CanExecute = nameof(CanShowPreviousYear))]
    private void ShowPreviousYear() => CoverageYear--;

    private bool CanShowPreviousYear() => CoverageYear > _earliestCoverageYear;

    [RelayCommand(CanExecute = nameof(CanShowNextYear))]
    private void ShowNextYear() => CoverageYear++;

    private bool CanShowNextYear() => CoverageYear < _today.Year;

    public void ShowCoverageYear(int year) => CoverageYear = Math.Clamp(year, _earliestCoverageYear, _today.Year);

    [RelayCommand]
    private Task NewCleanupAsync() => ShellPage.Current?.StartNewCleanupAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private void Continue()
    {
        if (ContinueCleanup is { } cleanup)
            Open(cleanup);
    }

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

    private void StartCleanupFor(LibraryEntry gap) => _ = NewCleanupAsync();

    private void OpenCleanup(LibraryEntry entry)
    {
        if (entry is CleanupEntry { Cleanup: var cleanup })
            Open(cleanup);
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
