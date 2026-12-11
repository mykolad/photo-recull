using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Localization;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.ViewModels;

public sealed partial class ReviewViewModel : ObservableObject
{
    private readonly Cleanup _cleanup;
    private readonly HashSet<string> _keptPaths;
    private readonly List<ReviewTileViewModel> _candidates;
    private readonly List<ReviewTileViewModel> _timeline;
    private readonly List<ReviewTileViewModel> _skipped;
    private readonly string _targetsLine;
    // Bursts by their newest frame, so they stay open when the filter or time zone changes.
    private readonly HashSet<string> _expandedBursts = [];
    private readonly Dictionary<ReviewTileViewModel, ReviewStackViewModel> _stackOfTile = [];
    private List<ReviewTileViewModel> _shownInOrder = [];

    public ReviewViewModel(
        Cleanup cleanup, IReadOnlyList<TargetScanResult> scanResults, IReadOnlyList<TargetSettings> targets, string targetsLine)
    {
        _cleanup = cleanup;
        _keptPaths = AppServices.Database.LoadKeptPhotoPaths(cleanup.Id);
        Targets = targets;

        IEnumerable<ReviewCopy> Copies(ReviewTileKind kind, Func<MatchResult, List<PhotoFile>> photos) =>
            scanResults
                .Zip(targets)
                .SelectMany(pair => photos(pair.First.Match).Select(photo => new ReviewCopy(photo, pair.Second, kind)));

        // A photo on several targets is one tile; matched and unmatched copies are
        // grouped together, since one target can keep a photo another removes.
        List<ReviewTileViewModel> Tiles(IEnumerable<ReviewCopy> copies) =>
            TargetCopies.Group(copies.OrderBy(c => targets.ToList().IndexOf(c.Target)).ToList(), c => c.Photo, c => c.Target)
                .Select(group => new ReviewTileViewModel(
                    group, KeepEveryCopyIfOneIsKept(group), ToggleKeep, OpenPreview, () => IsActionRunning))
                .ToList();

        _timeline = Tiles([.. Copies(ReviewTileKind.Candidate, m => m.Unmatched), .. Copies(ReviewTileKind.Match, m => m.Matched)]);
        _candidates = _timeline.Where(t => t.CanBeKept).ToList();
        _skipped = Tiles(Copies(ReviewTileKind.Skipped, m => m.Skipped));
        var settings = AppServices.Database.LoadSettings();
        ShowTimesInUtc = settings.ShowCaptureTimesInUtc;
        Filter = settings.ReviewFilter;
        _targetsLine = targetsLine;
        RefreshChecks();
        ShowTab(ReviewTab.Timeline);
    }

    // ---------------------------------------------------------------- checks before acting

    // Days of the range before the first or after the last picked photo: whatever is
    // there has nothing to match, so the message says what that means for the files.
    // When files from those days would go, it can't be closed. Photos kept by hand
    // stay, so the checks are made again after each Keep or Undo.
    [ObservableProperty]
    public partial string? GapMessage { get; private set; }

    [ObservableProperty]
    public partial bool IsGapWarning { get; private set; }

    private void RefreshChecks()
    {
        (GapMessage, IsGapWarning) = DescribeGap(_targetsLine);
        (NoMatchMessage, MostRemovedMessage) = DescribeSuspiciousResults(_targetsLine);
        OnPropertyChanged(nameof(CanActOnCandidates));
    }

    private (string? Message, bool IsWarning) DescribeGap(string targetsLine)
    {
        if (_cleanup is not { EarliestPickedDay: { } earliest, LatestPickedDay: { } latest })
            return (null, false);
        var gaps = RangeChecks.DaysOutsideThePick(_cleanup.From, _cleanup.To, earliest, latest);
        if (gaps.Count == 0)
            return (null, false);

        static string Days(DayRange days) =>
            days.From == days.To ? DateRangeLabel.FormatDay(days.From) : DateRangeLabel.Format(days.From, days.To);
        var daysText = gaps.Count == 1 ? Days(gaps[0]) : AppText.Strings.Format("Review_GapDaysOr", Days(gaps[0]), Days(gaps[1]));
        // Any copy of a tile counts: copies grouped as one photo can be a few ms apart
        // across midnight, on either side of the pick's first or last day.
        bool IsInGap(PhotoFile photo) => photo.Timestamp is { } taken
            && DateRangeFilter.CaptureDay(taken, TimeZoneInfo.Local) is var day
            && gaps.Any(g => day >= g.From && day <= g.To);
        int removedFromGaps = _candidates.Count(t => !t.IsKept && t.CandidateCopies.Any(c => IsInGap(c.Photo)));
        return removedFromGaps == 0
            ? (AppText.Strings.Format("Review_GapNothingExtra", daysText, targetsLine), false)
            : (AppText.Strings.Plural("Review_GapWillRemove", removedFromGaps, daysText, targetsLine), true);
    }

    // Nothing matched at all usually means the wrong account or dates were picked, so
    // moving and deleting wait until the person says they checked. A share that's
    // merely high gets a warning.
    [ObservableProperty]
    public partial string? NoMatchMessage { get; private set; }

    [ObservableProperty]
    public partial string? MostRemovedMessage { get; private set; }

    private const double MostRemovedShare = 0.6;

    private (string? NoMatch, string? MostRemoved) DescribeSuspiciousResults(string targetsLine)
    {
        int toRemove = _candidates.Count(t => !t.IsKept);
        if (toRemove == 0)
            return (null, null);
        if (!_timeline.Any(t => t.Copies.Any(c => c.Kind == ReviewTileKind.Match)))
            return (AppText.Strings.Plural("Review_NoneMatch", toRemove, targetsLine), null);
        double removedShare = (double)toRemove / _timeline.Count;
        return removedShare > MostRemovedShare
            ? (null, AppText.Strings.Format("Review_MostRemoved", removedShare, targetsLine))
            : (null, null);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanActOnCandidates))]
    public partial bool IsRemovalConfirmed { get; set; }

    public bool CanActOnCandidates => HasCandidatesToActOn && (NoMatchMessage is null || IsRemovalConfirmed);

    public IReadOnlyList<TargetSettings> Targets { get; }

    // A photo shows as kept when any of its copies was kept (say, in one folder,
    // before another was added). Keep is then saved for the other copies
    // too, so a later scan that doesn't group them can't make one a candidate.
    private bool KeepEveryCopyIfOneIsKept(IReadOnlyList<ReviewCopy> copies)
    {
        var candidates = copies.Where(c => c.Kind == ReviewTileKind.Candidate).ToList();
        if (!candidates.Any(c => _keptPaths.Contains(c.Photo.Path)))
            return false;
        foreach (var copy in candidates.Where(c => !_keptPaths.Contains(c.Photo.Path)))
        {
            AppServices.Database.SetPhotoKept(_cleanup.Id, copy.Photo.Path, isKept: true);
            _keptPaths.Add(copy.Photo.Path);
        }
        return true;
    }

    public ObservableCollection<ReviewDayViewModel> Days { get; } = [];

    public int TimelineCount => _timeline.Count;
    public int SkippedCount => _skipped.Count;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabExplanation), nameof(IsTimelineTab))]
    public partial ReviewTab SelectedTab { get; set; }

    public bool IsTimelineTab => SelectedTab == ReviewTab.Timeline;

    public string TabExplanation => SelectedTab switch
    {
        ReviewTab.Timeline => AppText.Strings.Get("Review_TimelineExplained"),
        _ => AppText.Strings.Get("Review_SkippedExplained"),
    };

    public bool HasNothingShown => Days.Count == 0;

    public string NothingShownText => (SelectedTab, Filter) switch
    {
        (ReviewTab.Skipped, _) => AppText.Strings.Get("Review_NothingSkipped"),
        (_, ReviewFilter.OnlyToRemove) => AppText.Strings.Get("Review_NothingToRemove"),
        (_, ReviewFilter.HideToRemove) => AppText.Strings.Get("Review_AllToRemove"),
        _ => AppText.Strings.Get("Review_NoPhotos"),
    };

    [ObservableProperty]
    public partial bool ShowTimesInUtc { get; set; }

    public int TimeModeIndex
    {
        get => ShowTimesInUtc ? 1 : 0;
        set
        {
            if ((value == 1) == ShowTimesInUtc)
                return;
            ShowTimesInUtc = value == 1;
            AppServices.Database.SaveSettings(AppServices.Database.LoadSettings() with { ShowCaptureTimesInUtc = ShowTimesInUtc });
            ShowTab(SelectedTab);
        }
    }

    public string LocalTimeLabel
    {
        get
        {
            var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            var utcOffset = $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset:h\\:mm}";
            return AppText.Strings.Format("Review_LocalTime", utcOffset.EndsWith(":00", StringComparison.Ordinal) ? utcOffset[..^3] : utcOffset);
        }
    }

    [ObservableProperty]
    public partial ReviewFilter Filter { get; set; }

    public int FilterIndex
    {
        get => (int)Filter;
        set
        {
            if (value < 0 || value == (int)Filter)
                return;
            Filter = (ReviewFilter)value;
            AppServices.Database.SaveSettings(AppServices.Database.LoadSettings() with { ReviewFilter = Filter });
            ShowTab(SelectedTab);
        }
    }

    // ---------------------------------------------------------------- tabs and grouping

    [RelayCommand]
    private void ShowTimeline() => ShowTab(ReviewTab.Timeline);

    [RelayCommand]
    private void ShowSkipped() => ShowTab(ReviewTab.Skipped);

    private void ShowTab(ReviewTab tab)
    {
        SelectedTab = tab;
        var tiles = tab == ReviewTab.Timeline ? _timeline : _skipped;
        var filter = tab == ReviewTab.Timeline ? Filter : ReviewFilter.All;
        foreach (var tile in tiles)
            tile.ShowTimesInUtc = ShowTimesInUtc;

        // By instance: targets with overlapping folders can each report the same
        // file, as equal records, and each copy has a tile of its own.
        var tileByPhoto = tiles.ToDictionary<ReviewTileViewModel, PhotoFile>(t => t.Photo, ReferenceEqualityComparer.Instance);
        var zone = ShowTimesInUtc ? TimeZoneInfo.Utc : TimeZoneInfo.Local;

        Days.Clear();
        _stackOfTile.Clear();
        var shownInOrder = new List<ReviewTileViewModel>();
        foreach (var day in ReviewTimeline.NewestFirst(tiles.Select(t => t.Photo), p => tileByPhoto[p].Mark, filter, zone))
        {
            var stacks = new List<ReviewStackViewModel>();
            foreach (var group in day.Stacks)
            {
                var frames = group.Frames.Select(p => tileByPhoto[p]).ToList();
                var shown = group.Shown.Select(p => tileByPhoto[p]).ToList();
                for (int i = 0; i < frames.Count; i++)
                    frames[i].BurstPositionText = group.IsBurst
                        ? AppText.Strings.Format("Preview_BurstFrame", frames.Count - i, frames.Count, group.SpanSeconds)
                        : AppText.Strings.Get("Preview_NotABurst");
                var stack = new ReviewStackViewModel(frames, shown, group.SpanSeconds, ToggleExpanded, OpenPreview)
                {
                    IsExpanded = group.IsBurst && _expandedBursts.Contains(frames[0].FullPath),
                };
                foreach (var frame in frames)
                    _stackOfTile[frame] = stack;
                shownInOrder.AddRange(shown);
                stacks.Add(stack);
            }

            var dayLabel = day.Day is { } d
                ? d.ToDateTime(TimeOnly.MinValue).ToString(AppText.Strings.Get("Pattern_ReviewDay"), DisplayLanguage.Culture)
                : AppText.Strings.Get("Review_NoCaptureTime");
            Days.Add(new ReviewDayViewModel(dayLabel, day.Photos.Select(p => tileByPhoto[p]).ToList(), stacks,
                countsWhatStays: tab == ReviewTab.Timeline));
        }
        _shownInOrder = shownInOrder;
        OnPropertyChanged(nameof(HasNothingShown));
        OnPropertyChanged(nameof(NothingShownText));
    }

    private void ToggleExpanded(ReviewStackViewModel stack)
    {
        stack.IsExpanded = !stack.IsExpanded;
        if (stack.IsExpanded)
            _expandedBursts.Add(stack.Frames[0].FullPath);
        else
            _expandedBursts.Remove(stack.Frames[0].FullPath);
        stack.Day.RebuildSegments();
        BurstToggled?.Invoke(this, stack);
    }

    // After a burst opened or stacked again, its day's rows were built anew.
    public event EventHandler<ReviewStackViewModel>? BurstToggled;

    // ---------------------------------------------------------------- keep overrides

    // The files to stage or delete: every copy of every photo still marked to remove.
    public IReadOnlyList<ReviewCopy> CandidatesToActOn =>
        _candidates.Where(t => !t.IsKept).SelectMany(t => t.CandidateCopies).ToList();

    public int KeptByUserCount => _candidates.Count(t => t.IsKept);

    public string ActionSummaryTitle
    {
        get
        {
            int photos = _candidates.Count(t => !t.IsKept);
            var copies = CandidatesToActOn;
            // A Live Photo's video is a file of its own, staged or deleted with its photo.
            int files = copies.Sum(c => c.Photo.LivePhotoVideoPath is null ? 1 : 2);
            var size = FileSizeText.Format(copies.Sum(c => c.Photo.SizeBytes));
            return files == photos
                ? AppText.Strings.Plural("Review_ToActOn", photos, size)
                : AppText.Strings.Plural("Review_ToActOnWithFiles", photos, size, files);
        }
    }

    public string ActionSummaryDetail
    {
        get
        {
            var perTarget = string.Join(" · ", CandidatesToActOn
                .GroupBy(c => c.Target.Name)
                .Select(g => $"{g.Key} {g.Count():N0}"));
            var kept = KeptByUserCount;
            var keptNote = kept > 0 ? AppText.Strings.Format("Review_KeptExcluded", kept) : AppText.Strings.Get("Review_PressKeep");
            return perTarget.Length > 0 ? $"{perTarget} · {keptNote}" : keptNote;
        }
    }

    public bool HasCandidatesToActOn => CandidatesToActOn.Count > 0;

    public bool HasNothingToActOn => !HasCandidatesToActOn;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleKeepInPreviewCommand))]
    public partial bool IsActionRunning { get; set; }

    partial void OnIsActionRunningChanged(bool value)
    {
        foreach (var tile in _candidates)
            tile.ToggleKeepCommand.NotifyCanExecuteChanged();
    }

    // Keeping a photo doesn't re-apply the filter, so it stays where it is
    // (and can be undone) until the filter changes.
    private void ToggleKeep(ReviewTileViewModel tile)
    {
        if (!tile.CanBeKept || IsActionRunning)
            return;
        tile.IsKept = !tile.IsKept;
        // Undo clears every copy, matched ones too: a copy kept earlier and matched
        // now would otherwise bring the Keep back if a later scan leaves it unmatched.
        foreach (var copy in tile.IsKept ? tile.CandidateCopies : tile.Copies)
            AppServices.Database.SetPhotoKept(_cleanup.Id, copy.Photo.Path, tile.IsKept);
        if (_stackOfTile.TryGetValue(tile, out var stack))
        {
            stack.Refresh();
            stack.Day.Refresh();
        }
        OnPropertyChanged(nameof(ActionSummaryTitle));
        OnPropertyChanged(nameof(ActionSummaryDetail));
        OnPropertyChanged(nameof(HasCandidatesToActOn));
        OnPropertyChanged(nameof(HasNothingToActOn));
        RefreshChecks();
    }

    // ---------------------------------------------------------------- export

    [RelayCommand]
    private async Task ExportCandidatesAsync()
    {
        var path = await Pickers.PickSaveFileAsync($"candidates_{_cleanup.From:yyyy-MM-dd}_{_cleanup.To:yyyy-MM-dd}", ".csv", AppText.Strings.Get("Review_CsvFileType"));
        if (path is null)
            return;
        try
        {
            CandidateCsv.WriteNewestFirst(path, CandidatesToActOn.Select(c => c.Photo));
            ShellPage.Current?.ShowToast(AppText.Strings.Plural("Toast_Exported", CandidatesToActOn.Count, Path.GetFileName(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShellPage.Current?.ShowToast(AppText.Strings.Format("Toast_ExportFailed", ex.Message), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error);
        }
    }

    // ---------------------------------------------------------------- preview (lightbox)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewOpen))]
    public partial ReviewTileViewModel? PreviewTile { get; set; }

    public bool IsPreviewOpen => PreviewTile is not null;

    [ObservableProperty]
    public partial Microsoft.UI.Xaml.Media.ImageSource? PreviewImage { get; set; }

    public string PreviewStatusText => PreviewTile?.Mark switch
    {
        ReviewMark.ToRemove when PreviewTile.Copies.Any(c => c.Kind == ReviewTileKind.Match) => PreviewTile.MarkText,
        ReviewMark.ToRemove => AppText.Strings.Get("Preview_ToRemove"),
        ReviewMark.KeptByYou => AppText.Strings.Get("Preview_KeptByYou"),
        _ when PreviewTile?.Kind == ReviewTileKind.Skipped => AppText.Strings.Format("Preview_Skipped", PreviewTile.MarkText),
        _ => AppText.Strings.Get("Preview_Stays"),
    };

    public bool IsPreviewMarkedToRemove => PreviewTile?.IsMarkedToRemove == true;

    // The arrows walk through what the timeline shows, frames of collapsed
    // bursts included, in timeline order.
    public string PreviewPositionText => PreviewTile is null ? "" : AppText.Strings.Format("Preview_Position", _shownInOrder.IndexOf(PreviewTile) + 1, _shownInOrder.Count);

    private void OpenPreview(ReviewTileViewModel tile) => ShowPreview(tile);

    [RelayCommand]
    private void ClosePreview() => PreviewTile = null;

    [RelayCommand]
    private void ShowNextPreview() => MovePreview(+1);

    [RelayCommand]
    private void ShowPreviousPreview() => MovePreview(-1);

    [RelayCommand(CanExecute = nameof(CanToggleKeepInPreview))]
    private void ToggleKeepInPreview()
    {
        if (PreviewTile is { CanBeKept: true } tile)
        {
            ToggleKeep(tile);
            OnPropertyChanged(nameof(PreviewStatusText));
            OnPropertyChanged(nameof(IsPreviewMarkedToRemove));
        }
    }

    private bool CanToggleKeepInPreview() => !IsActionRunning;

    [RelayCommand]
    private void OpenOriginalInPreview() => PreviewTile?.OpenOriginalCommand.Execute(null);

    [RelayCommand]
    private void ShowInFolderInPreview() => PreviewTile?.ShowInFolderCommand.Execute(null);

    private void MovePreview(int step)
    {
        if (PreviewTile is null || _shownInOrder.Count == 0)
            return;
        int index = Math.Clamp(_shownInOrder.IndexOf(PreviewTile) + step, 0, _shownInOrder.Count - 1);
        ShowPreview(_shownInOrder[index]);
    }

    private async void ShowPreview(ReviewTileViewModel tile)
    {
        PreviewTile = tile;
        PreviewImage = tile.Thumbnail;
        OnPropertyChanged(nameof(PreviewStatusText));
        OnPropertyChanged(nameof(IsPreviewMarkedToRemove));
        OnPropertyChanged(nameof(PreviewPositionText));
        var fullSize = await Thumbnails.LoadAsync(tile.FullPath, ReviewTileViewModel.PreviewPixels);
        if (PreviewTile == tile && fullSize is not null)
            PreviewImage = fullSize;
    }
}
