using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.App.ViewModels;

public sealed class HistoryViewModel
{
    private const int MostKeptRows = 8;

    private readonly HashSet<Guid> _cleanupsWithNothingStaged;

    public HistoryViewModel()
    {
        var cleanups = AppServices.Database.LoadCleanups();
        // One marked as done by hand can still have photos in its review folder: they're counted.
        _cleanupsWithNothingStaged = cleanups
            .Where(c => c is { State: CleanupState.Done or CleanupState.KeptEverything, StagedCount: 0 }).Select(c => c.Id).ToHashSet();
        var rangeOfCleanup = cleanups.ToDictionary(c => c.Id, c => DateRangeLabel.Format(c.From, c.To));
        foreach (var run in AppServices.Database.LoadRunsNewestFirst())
            Runs.Add(new HistoryRunViewModel(run, rangeOfCleanup.GetValueOrDefault(run.CleanupId), isFirst: Runs.Count == 0));
        _ = CheckStageRunsAsync();

        Freed = LibraryOverview.Freed(AppServices.Database.LoadFreedByDeletes(), cleanups, DateTime.Now.Year);
        var freedOn = cleanups.Where(c => c.FreedBytes > 0).SelectMany(c => c.Targets ?? []).Select(t => t.Name).Distinct();
        FreedSubtext = AppText.Strings.Format("History_FreedPerCleanup", Freed.Year, string.Join(", ", freedOn));

        // Kept: the photos of those days picked in Google Photos; removed: the ones deleted for them.
        var finished = cleanups.Where(c => c.State is CleanupState.Done or CleanupState.KeptEverything)
            .Select(c => (c.From, c.To, Kept: AppServices.Database.CountPickedInRange(c, TimeZoneInfo.Local), Removed: c.RemovedCount))
            .Where(c => c.Kept + c.Removed > 0)
            .OrderBy(c => c.From).ToList();
        KeptRows = finished.TakeLast(MostKeptRows).Select(c => new KeptRowViewModel(DateRangeLabel.Format(c.From, c.To), c.Kept, c.Removed)).ToList();
        int kept = finished.Sum(c => c.Kept), all = finished.Sum(c => c.Kept + c.Removed);
        KeptOverall = all == 0 ? "" : AppText.Strings.Format("History_KeptShare", ((double)kept / all).ToString("P0", CultureInfo.CurrentCulture));
    }

    public FreedInYear Freed { get; }

    public bool HasFreed => Freed.Bars.Count > 0;

    public bool HasNothingFreed => !HasFreed;

    public string FreedTotal => FileSizeText.Format(Freed.Bytes);

    public string FreedSubtext { get; }

    public IReadOnlyList<KeptRowViewModel> KeptRows { get; }

    public bool HasKeptRows => KeptRows.Count > 0;

    public string KeptOverall { get; }

    // A stage run's record is how Review staged finds its photos, so it stays
    // while any of them are still in the stage folder (or can't be checked).
    // Checked in the background: a NAS that's off can take a while to answer.
    private async Task CheckStageRunsAsync()
    {
        var (everyStageRun, owners) = await Task.Run(() =>
        {
            var runs = StagedPhotos.LoadEveryStageRun(AppServices.Database);
            return (runs, StagedPhotos.LoadOwners(AppServices.Database, runs));
        });
        foreach (var row in Runs.Where(r => r.Run.Action == CleanupAction.Staged).ToList())
        {
            // Another PC's review folder can't always be checked here, but a PC that could has.
            if (!row.Run.RanOnThisPc && _cleanupsWithNothingStaged.Contains(row.Run.CleanupId))
            {
                row.IsCheckingStagedPhotos = false;
                row.CanRemove = true;
                continue;
            }
            var stageRun = everyStageRun.First(r => r.Run.Id == row.Run.Id);
            bool stillStaged = await Task.Run(() =>
                !StagedPhotos.StillStaged([stageRun], owners).IsVerifiedEmpty);
            row.IsCheckingStagedPhotos = false;
            row.CanRemove = !stillStaged;
        }
    }

    public ObservableCollection<HistoryRunViewModel> Runs { get; } = [];

    public bool HasNoRuns => Runs.Count == 0;

    public bool HasRuns => Runs.Count > 0;

    // Forget removes only list entries: deletes and kept shares still count.
    public bool HasCharts => HasFreed || HasKeptRows;

    // Only the record goes; the files stay wherever the run put them.
    public void Remove(HistoryRunViewModel run)
    {
        AppServices.Database.RemoveRun(run.Run.Id);
        Runs.Remove(run);
    }
}

public sealed class KeptRowViewModel(string label, int kept, int removed)
{
    public string Label { get; } = label;
    public GridLength KeptWidth { get; } = new(kept, GridUnitType.Star);
    public GridLength RemovedWidth { get; } = new(removed, GridUnitType.Star);
    public string KeptText { get; } = AppText.Strings.Format("History_KeptShare",
        ((double)kept / Math.Max(1, kept + removed)).ToString("P0", CultureInfo.CurrentCulture));
    public string AutomationName => $"{Label}, {KeptText}";
}

public sealed partial class HistoryRunViewModel(CleanupRun run, string? cleanupRange, bool isFirst) : ObservableObject
{
    private const int ThumbnailsShown = 3;

    public CleanupRun Run { get; } = run;

    public bool IsFirst { get; } = isFirst;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveToolTip))]
    public partial bool IsCheckingStagedPhotos { get; set; } = run.Action == CleanupAction.Staged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveToolTip))]
    public partial bool CanRemove { get; set; } = run.Action != CleanupAction.Staged;

    public string RemoveToolTip => CanRemove ? AppText.Strings.Get("History_ForgetTooltip")
        : IsCheckingStagedPhotos ? AppText.Strings.Get("History_CheckingStaged")
        : AppText.Strings.Get("History_StillStaged");

    // Day and month names in the app's language.
    public string WhenText => Run.RanAt.ToLocalTime().ToString(AppText.Strings.Get("Pattern_HistoryWhen"), DisplayLanguage.Culture);

    // This backup's photos: a Live Photo and its video count once.
    private int Photos => Run.SucceededCount;

    public string Title => Run.Action switch
    {
        CleanupAction.Staged => AppText.Strings.Plural("History_StagedPhotos", Photos),
        CleanupAction.MovedBack => AppText.Strings.Plural("History_MovedBackPhotos", Photos),
        _ => AppText.Strings.Plural("History_DeletedPhotos", Photos),
    };

    public bool IsDeleted => Run.Action == CleanupAction.Deleted;

    // After the title, in the same line: XAML puts the space between them.
    public string TitleTail => IsDeleted && Run.FreedBytes > 0 ? "· " + AppText.Strings.Format("History_Freed", FileSizeText.Format(Run.FreedBytes))
        : Run.Action == CleanupAction.MovedBack ? "· " + AppText.Strings.Get("History_Kept")
        : "";

    public string Details => string.Join(" · ", new[]
    {
        cleanupRange is null ? null : AppText.Strings.Format("History_CleanupRange", cleanupRange),
        Run.Target.Name,
        IsDeleted ? WhereDeleted : null,
        Run.FailedCount > 0 ? AppText.Strings.Format("History_Failed", Run.FailedCount) : null,
        WhenText,
    }.OfType<string>());

    private bool WentToRecycleBin => Run.WentToRecycleBin ?? CleanupFlowViewModel.DeletesGoToRecycleBin(Run.Target);

    private string WhereDeleted => WentToRecycleBin ? AppText.Strings.Get("History_ToRecycleBin") : AppText.Strings.Get("History_DeletedOnNas");

    public string AutomationName => $"{Title} {TitleTail}, {Details}";

    public bool IsInterrupted => Run.Status == RunStatus.Interrupted;

    public bool CanOpenFolder => Run.Action == CleanupAction.Staged && Run.Destination is not null;

    public bool CanOpenRecycleBin => IsDeleted && WentToRecycleBin;

    [RelayCommand]
    private static void OpenRecycleBin() =>
        Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true });

    // A few of the run's photos, from the thumbnail cache once they're gone; loaded when
    // the row is first laid out.
    private bool _thumbnailsRequested;

    public ObservableCollection<ImageSource> RunThumbnails
    {
        get
        {
            if (!_thumbnailsRequested)
            {
                _thumbnailsRequested = true;
                _ = LoadThumbnailsAsync();
            }
            return _thumbnails;
        }
    }

    private readonly ObservableCollection<ImageSource> _thumbnails = [];

    private async Task LoadThumbnailsAsync()
    {
        int generation = ThumbnailCache.Generation;
        // A moved photo is at its destination now.
        var paths = await Task.Run(() => AppServices.Database.LoadSucceededRunFiles(Run.Id, ThumbnailsShown));
        foreach (var file in paths)
        {
            var image = file.Destination is { } moved ? await ThumbnailCache.LoadAsync(moved, generation) : null;
            image ??= await ThumbnailCache.LoadAsync(file.Path, generation);
            if (image is not null)
                _thumbnails.Add(image);
        }
    }
    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (Run.Destination is { } folder && await Task.Run(() => Directory.Exists(folder)))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        else
            ShellPage.Current?.ShowToast(AppText.Strings.Get("Toast_StageFolderGone"), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
    }
}
