using System.Collections.ObjectModel;
using System.Globalization;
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

public sealed partial class ReviewViewModel : PhotoPreviewViewModel
{
    private readonly Cleanup _cleanup;
    private readonly PhotosPerCameras _photosPerCameras;
    private readonly HashSet<string> _keptPaths;
    private readonly List<ReviewTileViewModel> _candidates;
    private readonly List<ReviewTileViewModel> _timeline;
    private readonly List<ReviewTileViewModel> _skipped;
    private readonly string _targetsLine;

    // With only videos shown, photos can still tell that the pick is the right one.
    private readonly bool _hasAnyMatch;
    private readonly Dictionary<ReviewTileViewModel, ReviewDayViewModel> _dayOfTile = [];
    private List<ReviewTileViewModel> _shownInOrder = [];
    private readonly ReviewThumbnails _thumbnails;

    public ReviewViewModel(
        Cleanup cleanup, IReadOnlyList<TargetScanResult> scanResults, PhotosPerCameras photosPerCameras,
        IReadOnlyList<TargetSettings> targets, string targetsLine, bool hasAnyMatch)
    {
        _hasAnyMatch = hasAnyMatch;
        _photosPerCameras = photosPerCameras;
        _cleanup = cleanup;
        _keptPaths = AppServices.Database.LoadKeptPhotoPaths(cleanup.Id);
        _targetsLine = targetsLine;
        _thumbnails = ThumbnailCache.OfReview(cleanup.Id);
        Targets = targets;

        IEnumerable<ReviewCopy> Copies(ReviewTileKind kind, Func<MatchResult, List<PhotoFile>> photos) =>
            scanResults
                .Zip(targets)
                .SelectMany(pair => photos(pair.First.Match).Select(photo => new ReviewCopy(photo, pair.Second, kind,
                    pair.First.Match.TimeApart.TryGetValue(photo, out var apart) ? apart : null)));

        // A photo on several targets is one tile; matched and unmatched copies are
        // grouped together, since one target can keep a photo another removes.
        List<ReviewTileViewModel> Tiles(IEnumerable<ReviewCopy> copies) =>
            TargetCopies.Group(copies.OrderBy(c => targets.ToList().IndexOf(c.Target)).ToList(), c => c.Photo, c => c.Target)
                .Select(group => new ReviewTileViewModel(
                    group, KeepEveryCopyIfOneIsKept(group), Layout, ToggleKeep, ShowPreview, () => IsActionRunning, _thumbnails))
                .ToList();

        _timeline = Tiles([.. Copies(ReviewTileKind.Candidate, m => m.Unmatched), .. Copies(ReviewTileKind.Match, m => m.Matched)]);
        _candidates = _timeline.Where(t => t.CanBeKept).ToList();
        // Other cameras' photos aren't skipped: another choice of cameras shows them.
        _skipped = Tiles(Copies(ReviewTileKind.Skipped, m => m.Skipped.Where(p => p.Timestamp is null || cleanup.Cameras.Includes(p)).ToList()));
        FindClosestKept();
        var settings = AppServices.Database.LoadSettings();
        ShowTimesInUtc = settings.ShowCaptureTimesInUtc;
        RefreshChecks();
        ShowTab(ReviewTab.Timeline);
    }

    // For each photo that goes, the closest one that stays that day: matched (on any
    // backup), or kept by hand, so it's found again after each Keep or Undo.
    private void FindClosestKept()
    {
        var closestKept = new ClosestKept<ReviewTileViewModel>(
            _timeline.Where(t => t.Kind == ReviewTileKind.Match || t.StaysSomewhere || t.IsKept), t => t.Photo.Timestamp, TimeZoneInfo.Local);
        foreach (var candidate in _candidates)
        {
            var found = candidate.Photo.Timestamp is { } taken ? closestKept.Find(taken) : null;
            candidate.ClosestKept = found?.Photo;
            candidate.ClosestKeptOffset = found?.Offset;
        }
    }

    // ---------------------------------------------------------------- thumbnails made ahead

    // Most reviews' are ready sooner than this, and don't need to say so.
    private static readonly TimeSpan PreparingShownAfter = TimeSpan.FromSeconds(1);

    private readonly CancellationTokenSource _preparing = new();
    private Task _prepared = Task.CompletedTask;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreparingText))]
    public partial int PreparedCount { get; private set; }

    public int PreparingTotal => _timeline.Count;

    public string PreparingText => AppText.Strings.Format("Review_PreparingThumbnails", PreparedCount, PreparingTotal);

    [ObservableProperty]
    public partial bool IsPreparingShown { get; private set; }

    // Newest first, as they're shown.
    public void PrepareThumbnails()
    {
        var paths = _timeline.OrderByDescending(t => t.Photo.Timestamp).Select(t => t.Photo.Path).ToList();
        var progress = new ThrottledProgress<int>(new Progress<int>(count => PreparedCount = count), TimeSpan.FromMilliseconds(200));
        _prepared = Task.Run(() => Thumbnails.PrepareAsync(paths, TileThumbnail.LongestSidePixels, _thumbnails, progress, _preparing.Token));
        _ = ShowPreparingAsync();
    }

    private async Task ShowPreparingAsync()
    {
        if (await Task.WhenAny(_prepared, Task.Delay(PreparingShownAfter)) != _prepared)
            IsPreparingShown = true;
        await StoppedAsync();
        IsPreparingShown = false;
    }

    // Ends once no photo is being read for its thumbnail, so none is in the way of moving it.
    public Task StopPreparingThumbnailsAsync()
    {
        _preparing.Cancel();
        return StoppedAsync();
    }

    private async Task StoppedAsync()
    {
        try
        {
            await _prepared;
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---------------------------------------------------------------- checks before acting

    // Days of the range before the first or after the last picked photo: whatever is
    // there has nothing to match, so the message says what that means for the files.
    // Photos kept by hand stay, so the checks are made again after each Keep or Undo.
    [ObservableProperty]
    public partial string? GapMessage { get; private set; }

    [ObservableProperty]
    public partial bool IsGapWarning { get; private set; }

    // Each has an X. Once closed, one is back only when it's news: the counts in it change
    // with every Keep.
    [ObservableProperty]
    public partial bool IsGapOpen { get; set; }

    [ObservableProperty]
    public partial bool IsMostRemovedOpen { get; set; }

    private void RefreshChecks()
    {
        bool hadGap = GapMessage is not null, wasGapWarning = IsGapWarning, wereMostRemoved = MostRemovedMessage is not null;
        (GapMessage, IsGapWarning) = DescribeGap(_targetsLine);
        (NoMatchMessage, MostRemovedMessage) = DescribeSuspiciousResults(_targetsLine);
        IsGapOpen = GapMessage is not null && (IsGapOpen || !hadGap || (IsGapWarning && !wasGapWarning));
        IsMostRemovedOpen = MostRemovedMessage is not null && (IsMostRemovedOpen || !wereMostRemoved);
        OnPropertyChanged(nameof(CanActOnCandidates));
    }

    private (string? Message, bool IsWarning) DescribeGap(string targetsLine)
    {
        if (_cleanup is not { EarliestPickedDay: { } earliest, LastComparableDay: { } latest })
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
        // An export can hold some of the photos of its last day.
        if (removedFromGaps == 0 && _cleanup.TakeoutPaths is not null)
            return (null, false);
        if (ShowsVideosOnly)
            return removedFromGaps == 0
                ? (AppText.Strings.Format("Review_GapNothingExtraVideos", daysText, targetsLine), false)
                : (_cleanup.TakeoutPaths is null
                    ? AppText.Strings.Plural("Review_GapWillRemoveVideos", removedFromGaps, daysText, targetsLine)
                    : AppText.Strings.Plural("Review_GapWillRemoveVideosTakeout", removedFromGaps, daysText, targetsLine), true);
        return removedFromGaps == 0
            ? (AppText.Strings.Format("Review_GapNothingExtra", daysText, targetsLine), false)
            : (_cleanup.TakeoutPaths is null
                ? AppText.Strings.Plural("Review_GapWillRemove", removedFromGaps, daysText, targetsLine)
                : AppText.Strings.Plural("Review_GapWillRemoveTakeout", removedFromGaps, daysText, targetsLine), true);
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
        if (!_hasAnyMatch)
            return (ShowsVideosOnly ? AppText.Strings.Plural("Review_NoVideosMatch", toRemove, targetsLine)
                : AppText.Strings.Plural("Review_NoneMatch", toRemove, targetsLine), null);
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

    public ReviewTileLayout Layout { get; } = new();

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

    // ---------------------------------------------------------------- summary and filter

    private int ToRemoveCount => _candidates.Count(t => !t.IsKept);

    public string Headline => ToRemoveCount == 0
        ? AppText.Strings.Get("Review_NothingToRemoveTitle")
        : ShowsVideosOnly ? AppText.Strings.Plural("Review_VideosToRemove", ToRemoveCount)
        : AppText.Strings.Plural("Review_PhotosToRemove", ToRemoveCount);

    public string SummaryText
    {
        get
        {
            var parts = new List<string>
            {
                AppText.Strings.Format("Review_SizeOnTargets", FileSizeText.Format(CandidatesToActOn.Sum(c => c.Photo.SizeBytes)), _targetsLine),
                AppText.Strings.Plural("Review_MatchYourPick", _timeline.Count(t => t.Kind == ReviewTileKind.Match)),
            };
            if (KeptByUserCount > 0)
                parts.Add(AppText.Strings.Plural("Review_KeptByYouCount", KeptByUserCount));
            return string.Join(" · ", parts);
        }
    }

    // Numbers in the regional format; words in the app's language.
    public string ToRemoveCountText => ToRemoveCount.ToString("N0", CultureInfo.CurrentCulture);
    public string StayingCountText => (_timeline.Count - ToRemoveCount).ToString("N0", CultureInfo.CurrentCulture);
    public string AllCountText => _timeline.Count.ToString("N0", CultureInfo.CurrentCulture);

    public string ToRemoveFilterName => ShowsVideosOnly ? WithCount(AppText.Strings.Get("Review_FilterToRemove"), ToRemoveCount) : AppText.Strings.Plural("Review_FilterToRemoveSpoken", ToRemoveCount);
    public string StayingFilterName => ShowsVideosOnly ? WithCount(AppText.Strings.Get("Review_FilterStaying"), _timeline.Count - ToRemoveCount) : AppText.Strings.Plural("Review_FilterStayingSpoken", _timeline.Count - ToRemoveCount);
    public string AllFilterName => ShowsVideosOnly ? WithCount(AppText.Strings.Get("Review_FilterAll"), _timeline.Count) : AppText.Strings.Plural("Review_FilterAllSpoken", _timeline.Count);

    private static string WithCount(string choice, int count) => AppText.Strings.Format("Review_CamerasWithCount", choice, count);

    // ---------------------------------------------------------------- cameras

    // The same as in the menus.
    private const string PhoneGlyph = "\uE8EA";
    private const string CameraGlyph = "\uE722";
    private const string PhotosAndVideosGlyph = "\uE7AA";
    private const string PhotoGlyph = "\uE91B";
    private const string VideoGlyph = "\uE714";

    public string CamerasText => NameOf(_cleanup.Cameras);
    public string CamerasGlyph => ShowsEverything ? CameraGlyph : PhoneGlyph;
    public string CamerasAutomationName => AppText.Strings.Format("Review_CamerasSpoken", CamerasText);

    public string PhonesChoice => ChoiceText(PhotoFilter.Phones);
    public string IphoneChoice => ChoiceText(PhotoFilter.IphoneOnly);
    public string AndroidChoice => ChoiceText(PhotoFilter.AndroidOnly);
    public string EverythingChoice => ChoiceText(PhotoFilter.All);

    public bool ShowsPhones => _cleanup.Cameras == PhotoFilter.Phones;
    public bool ShowsIphone => _cleanup.Cameras == PhotoFilter.IphoneOnly;
    public bool ShowsAndroid => _cleanup.Cameras == PhotoFilter.AndroidOnly;
    public bool ShowsEverything => _cleanup.Cameras == PhotoFilter.All;

    private string ChoiceText(PhotoFilter cameras) =>
        WithCount(NameOf(cameras), _photosPerCameras.CountFor(cameras, _cleanup.Media));

    private static string NameOf(PhotoFilter cameras) => cameras switch
    {
        PhotoFilter.Phones => AppText.Strings.Get("Review_CamerasPhones"),
        PhotoFilter.IphoneOnly => AppText.Strings.Get("Review_CamerasIphone"),
        PhotoFilter.AndroidOnly => AppText.Strings.Get("Review_CamerasAndroid"),
        _ => AppText.Strings.Get("Review_CamerasAll"),
    };

    // ---------------------------------------------------------------- photos, videos or both

    public string MediaText => NameOf(_cleanup.Media);
    public string MediaGlyph => _cleanup.Media switch
    {
        MediaFilter.Photos => PhotoGlyph,
        MediaFilter.Videos => VideoGlyph,
        _ => PhotosAndVideosGlyph,
    };
    public string MediaAutomationName => AppText.Strings.Format("Review_MediaSpoken", MediaText);

    public string PhotosAndVideosChoice => ChoiceText(MediaFilter.PhotosAndVideos);
    public string PhotosChoice => ChoiceText(MediaFilter.Photos);
    public string VideosChoice => ChoiceText(MediaFilter.Videos);

    public bool ShowsPhotosAndVideos => _cleanup.Media == MediaFilter.PhotosAndVideos;
    public bool ShowsPhotosOnly => _cleanup.Media == MediaFilter.Photos;
    public bool ShowsVideosOnly => _cleanup.Media == MediaFilter.Videos;

    private string ChoiceText(MediaFilter media) =>
        WithCount(NameOf(media), _photosPerCameras.CountFor(_cleanup.Cameras, media));

    private static string NameOf(MediaFilter media) => media switch
    {
        MediaFilter.Photos => AppText.Strings.Get("Review_MediaPhotos"),
        MediaFilter.Videos => AppText.Strings.Get("Review_MediaVideos"),
        _ => AppText.Strings.Get("Review_MediaBoth"),
    };

    public bool HasSkipped => _skipped.Count > 0;

    public string SkippedLinkText => AppText.Strings.Plural("Review_SkippedLink", _skipped.Count);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSkippedTab), nameof(IsToRemoveFilter), nameof(IsStayingFilter), nameof(IsAllFilter))]
    public partial ReviewTab SelectedTab { get; set; }

    public bool IsSkippedTab => SelectedTab == ReviewTab.Skipped;

    public string SkippedExplanation => AppText.Strings.Get("Review_SkippedExplained");

    public bool HasNothingShown => Days.Count == 0;

    // Photos just kept are still in To remove, to undo, until it's opened again.
    public bool HasKeptEveryPhoto => IsToRemoveFilter && !HasNothingShown && IsEveryCandidateKept;

    private bool IsEveryCandidateKept => _candidates.Count > 0 && _candidates.All(t => t.IsKept);

    public string KeptEveryPhotoText => AppText.Strings.Get("Review_KeptEveryPhoto");

    // Of what's shown only: the others may have photos or videos to remove.
    private string AlreadyMatchesText
    {
        get
        {
            var range = DateRangeLabel.Format(_cleanup.From, _cleanup.To);
            return _cleanup.Media switch
            {
                MediaFilter.Photos => AppText.Strings.Format("Review_PhotosAlreadyMatch", _targetsLine, range),
                MediaFilter.Videos => AppText.Strings.Format("Review_VideosAlreadyMatch", _targetsLine, range),
                _ => AppText.Strings.Format("Review_AlreadyMatches", _targetsLine, range),
            };
        }
    }

    public string NothingShownText => (SelectedTab, Filter) switch
    {
        (ReviewTab.Skipped, _) => AppText.Strings.Get("Review_NothingSkipped"),
        _ when _timeline.Count == 0 && _photosPerCameras.CountFor(PhotoFilter.All) > 0 => _cleanup.Media == MediaFilter.PhotosAndVideos
            ? AppText.Strings.Get("Review_NoPhotosFromCameras") : AppText.Strings.Get("Review_NothingOfThisKind"),
        (_, ReviewFilter.ToRemove) when _candidates.Count == 0 =>
            AlreadyMatchesText,
        (_, ReviewFilter.ToRemove) => KeptEveryPhotoText,
        (_, ReviewFilter.Staying) => AppText.Strings.Get("Review_AllToRemove"),
        _ => AppText.Strings.Get("Review_NoPhotos"),
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimesMenuText))]
    public partial bool ShowTimesInUtc { get; set; }

    public string TimesMenuText => ShowTimesInUtc
        ? AppText.Strings.Format("Review_ShowLocalTimes", LocalUtcOffset)
        : AppText.Strings.Get("Review_ShowUtcTimes");

    [RelayCommand]
    private void ToggleTimes()
    {
        ShowTimesInUtc = !ShowTimesInUtc;
        AppServices.Database.SaveSettings(AppServices.Database.LoadSettings() with { ShowCaptureTimesInUtc = ShowTimesInUtc });
        ShowTab(SelectedTab, keepsWhatIsShown: true);
    }

    private static string LocalUtcOffset
    {
        get
        {
            var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            var utcOffset = $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset:h\\:mm}";
            return utcOffset.EndsWith(":00", StringComparison.Ordinal) ? utcOffset[..^3] : utcOffset;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsToRemoveFilter), nameof(IsStayingFilter), nameof(IsAllFilter))]
    public partial ReviewFilter Filter { get; set; }

    public bool IsToRemoveFilter => !IsSkippedTab && Filter == ReviewFilter.ToRemove;
    public bool IsStayingFilter => !IsSkippedTab && Filter == ReviewFilter.Staying;
    public bool IsAllFilter => !IsSkippedTab && Filter == ReviewFilter.All;

    public void ShowFilter(ReviewFilter filter)
    {
        if (filter == Filter && !IsSkippedTab)
            return;
        Filter = filter;
        ShowTab(ReviewTab.Timeline);
    }

    // ---------------------------------------------------------------- tabs and grouping

    [RelayCommand]
    private void ShowSkipped() => ShowTab(ReviewTab.Skipped);

    // keepsWhatIsShown: a photo just kept under To remove stays there, to undo, until the
    // view is changed.
    private void ShowTab(ReviewTab tab, bool keepsWhatIsShown = false)
    {
        var shownBefore = keepsWhatIsShown ? _shownInOrder.ToHashSet() : null;
        SelectedTab = tab;
        var tiles = tab == ReviewTab.Timeline ? _timeline : _skipped;
        var filter = tab == ReviewTab.Timeline ? Filter : ReviewFilter.All;
        foreach (var tile in tiles)
        {
            tile.ShowTimesInUtc = ShowTimesInUtc;
            tile.IsInAllView = tab == ReviewTab.Timeline && filter == ReviewFilter.All;
        }

        // By instance: targets with overlapping folders can each report the same
        // file, as equal records, and each copy has a tile of its own.
        var tileByPhoto = tiles.ToDictionary<ReviewTileViewModel, PhotoFile>(t => t.Photo, ReferenceEqualityComparer.Instance);
        var zone = ShowTimesInUtc ? TimeZoneInfo.Utc : TimeZoneInfo.Local;

        bool IsShown(PhotoFile photo) => shownBefore?.Contains(tileByPhoto[photo]) ?? ReviewTimeline.IsShown(tileByPhoto[photo].Mark, filter);

        Days.Clear();
        _dayOfTile.Clear();
        var shownInOrder = new List<ReviewTileViewModel>();
        foreach (var day in ReviewTimeline.NewestFirst(tiles.Select(t => t.Photo), IsShown, zone))
        {
            var segments = new List<ReviewSegmentViewModel>();
            var run = new List<ReviewTileViewModel>();
            foreach (var group in day.Stacks)
            {
                var frames = group.Frames.Select(p => tileByPhoto[p]).ToList();
                var shown = group.Shown.Select(p => tileByPhoto[p]).ToList();
                var keptFrame = group.IsBurst ? KeptFrame(frames) : null;
                for (int i = 0; i < frames.Count; i++)
                {
                    // Frames are newest first; they're numbered by capture time.
                    frames[i].BurstFrame = group.IsBurst ? frames.Count - i : 0;
                    frames[i].BurstFrames = group.IsBurst ? frames.Count : 0;
                    frames[i].BurstSpanSeconds = group.SpanSeconds;
                    frames[i].BurstKeptFrame = keptFrame;
                    frames[i].BurstPositionText = group.IsBurst
                        ? AppText.Strings.Format("Preview_BurstFrame", frames.Count - i, frames.Count, group.SpanSeconds)
                        : AppText.Strings.Get("Preview_NotABurst");
                }
                shownInOrder.AddRange(shown);
                if (!group.IsBurst)
                {
                    run.AddRange(shown);
                    continue;
                }
                if (run.Count > 0)
                    segments.Add(new ReviewSegmentViewModel(null, run, Layout));
                run = [];
                segments.Add(new ReviewSegmentViewModel(BurstLabel(frames, group.SpanSeconds, namesKeptFrame: filter == ReviewFilter.All), shown, Layout));
            }
            if (run.Count > 0)
                segments.Add(new ReviewSegmentViewModel(null, run, Layout));

            foreach (var segment in segments)
                segment.MakeRoomForDetails();

            var dayLabel = day.Day is { } d
                ? d.ToDateTime(TimeOnly.MinValue).ToString(AppText.Strings.Get("Pattern_ReviewDay"), DisplayLanguage.Culture)
                : AppText.Strings.Get("Review_NoCaptureTime");
            var dayViewModel = new ReviewDayViewModel(dayLabel, day.Photos.Select(p => tileByPhoto[p]).ToList(), segments,
                countsWhatStays: tab == ReviewTab.Timeline);
            foreach (var photo in day.Photos)
                _dayOfTile[tileByPhoto[photo]] = dayViewModel;
            Days.Add(dayViewModel);
        }
        _shownInOrder = shownInOrder;
        OnPropertyChanged(nameof(HasNothingShown));
        OnPropertyChanged(nameof(NothingShownText));
        OnPropertyChanged(nameof(HasKeptEveryPhoto));
    }

    // "Burst · 4 frames in 2 s · you kept frame 2": the frame in Google Photos (the
    // first, if there are several) is why the others go. Only All shows it with them.
    private static string BurstLabel(List<ReviewTileViewModel> newestFirst, int spanSeconds, bool namesKeptFrame)
    {
        var kept = namesKeptFrame ? KeptFrame(newestFirst) : null;
        return kept is null
            ? AppText.Strings.Plural("Review_BurstLabel", newestFirst.Count, spanSeconds)
            : AppText.Strings.Plural("Review_BurstLabelKept", newestFirst.Count, spanSeconds, kept.BurstFrame);
    }

    private static ReviewTileViewModel? KeptFrame(List<ReviewTileViewModel> newestFirst) =>
        newestFirst.LastOrDefault(f => f.StaysSomewhere);

    // ---------------------------------------------------------------- keep overrides

    // The files to stage or delete: every copy of every photo still marked to remove.
    public IReadOnlyList<ReviewCopy> CandidatesToActOn =>
        _candidates.Where(t => !t.IsKept).SelectMany(t => t.CandidateCopies).ToList();

    // The same files by photo, for Done to show each photo once, with the picture Review
    // showed: that copy may be one that stays. Newest first, as Review lists them: Done only
    // has the pictures Review loaded, and its top is seen first.
    public IReadOnlyList<PhotoToActOn> PhotosToActOn =>
        _candidates.Where(t => !t.IsKept).OrderByDescending(t => t.Photo.Timestamp).Select(t => new PhotoToActOn(t.Photo.Path, t.CandidateCopies.Select(c => c.Photo).ToList())).ToList();

    public int KeptByUserCount => _candidates.Count(t => t.IsKept);

    public string ActionSummaryTitle
    {
        get
        {
            int photos = ToRemoveCount;
            var copies = CandidatesToActOn;
            // A Live Photo's video is a file of its own, staged or deleted with its photo.
            int files = copies.Sum(c => c.Photo.LivePhotoVideoPath is null ? 1 : 2);
            var size = FileSizeText.Format(copies.Sum(c => c.Photo.SizeBytes));
            if (photos == 0)
                return AppText.Strings.Format("Review_NothingLeaves", _targetsLine);
            if (ShowsVideosOnly)
                return files == photos
                    ? AppText.Strings.Plural("Review_VideosLeaveTargets", photos, size, _targetsLine)
                    : AppText.Strings.Plural("Review_VideosLeaveTargetsWithFiles", photos, size, _targetsLine, files);
            return files == photos
                ? AppText.Strings.Plural("Review_LeaveTargets", photos, size, _targetsLine)
                : AppText.Strings.Plural("Review_LeaveTargetsWithFiles", photos, size, _targetsLine, files);
        }
    }

    public string ActionSummaryDetail => KeptByUserCount > 0
        ? AppText.Strings.Plural("Review_GooglePhotosUnchangedKept", KeptByUserCount)
        : AppText.Strings.Get("Review_GooglePhotosUnchanged");

    public string MoveButtonText => AppText.Strings.Plural("Review_MoveToReviewFolder", ToRemoveCount);

    public bool HasCandidatesToActOn => CandidatesToActOn.Count > 0;

    public bool HasNothingToActOn => !HasCandidatesToActOn;

    [ObservableProperty]
    public partial bool IsActionRunning { get; set; }

    partial void OnIsActionRunningChanged(bool value)
    {
        foreach (var tile in _candidates)
            tile.ToggleKeepCommand.NotifyCanExecuteChanged();
        ActInPreviewCommand.NotifyCanExecuteChanged();
    }

    // Keeping a photo doesn't re-apply the filter, so it stays where it is
    // (and can be undone) until the filter changes.
    // A Keep or its Undo changes what goes: Library's card says how much is left to remove.
    public event EventHandler? ToRemoveChanged;

    public int PhotosToRemove => ToRemoveCount;

    private void ToggleKeep(ReviewTileViewModel tile)
    {
        if (!tile.CanBeKept || IsActionRunning)
            return;
        tile.IsKept = !tile.IsKept;
        // Undo clears every copy, matched ones too: a copy kept earlier and matched
        // now would otherwise bring the Keep back if a later scan leaves it unmatched.
        // So would a copy that only another choice of cameras shows.
        var paths = tile.IsKept
            ? tile.CandidateCopies.Select(c => c.Photo.Path).ToList()
            : _photosPerCameras.EveryCopyOf(tile.Copies.Select(c => c.Photo.Path));
        foreach (var path in paths)
            AppServices.Database.SetPhotoKept(_cleanup.Id, path, tile.IsKept);
        RefreshDayOf(tile);
        // Two tiles here can be one photo under another choice of cameras: Undo reaches both.
        if (!tile.IsKept)
        {
            foreach (var other in _candidates.Where(t => t.IsKept && t.CandidateCopies.Any(c => paths.Contains(c.Photo.Path))).ToList())
            {
                other.IsKept = false;
                RefreshDayOf(other);
            }
        }
        foreach (var changed in (string[])[nameof(Headline), nameof(SummaryText), nameof(ToRemoveCountText), nameof(StayingCountText),
            nameof(ToRemoveFilterName), nameof(StayingFilterName), nameof(MoveButtonText)])
            OnPropertyChanged(changed);
        OnPropertyChanged(nameof(ActionSummaryTitle));
        OnPropertyChanged(nameof(ActionSummaryDetail));
        OnPropertyChanged(nameof(HasCandidatesToActOn));
        OnPropertyChanged(nameof(HasNothingToActOn));
        OnPropertyChanged(nameof(HasKeptEveryPhoto));
        FindClosestKept();
        RefreshChecks();
        ToRemoveChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshDayOf(ReviewTileViewModel tile)
    {
        if (!_dayOfTile.TryGetValue(tile, out var day))
            return;
        day.Refresh();
        day.Segments.FirstOrDefault(s => s.Tiles.Contains(tile))?.MakeRoomForDetails();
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

    // ---------------------------------------------------------------- preview

    // What the timeline shows, frames of collapsed bursts included, in timeline order.
    protected override IReadOnlyList<PreviewedPhoto> PhotosInOrder => _shownInOrder;

    public override bool ActsWithKeepKey => true;

    protected override bool CanActInPreview() => !IsActionRunning;

    protected override void ActOn(PreviewedPhoto photo) => ToggleKeep((ReviewTileViewModel)photo);

    // Photos that stay are hidden under To remove.
    protected override void ShowEveryPhoto() => ShowFilter(ReviewFilter.All);
}

public sealed record PhotoToActOn(string ThumbnailPath, IReadOnlyList<PhotoFile> Copies);
