using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Localization;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.ViewModels;

public enum ReviewTab
{
    Timeline,
    Skipped,
}

public enum ReviewTileKind
{
    Match,
    Candidate,
    Skipped,
}

// One file: a photo's copy on one target, matched (or not) on its own.
// TimeApart: for a matched copy, how far it is from the picked photo that matched it.
public sealed record ReviewCopy(PhotoFile Photo, TargetSettings Target, ReviewTileKind Kind, TimeSpan? TimeApart = null);

// The preview's status pill, which also tints its Why box.
public enum ReviewPill { ToRemove, Stays, KeptByYou, Skipped }

public sealed partial class ReviewTileViewModel : ObservableObject
{
    public const int TileThumbnailPixels = 320;
    public const int PreviewPixels = 1600;

    private readonly Action<ReviewTileViewModel> _toggleKeep;
    private readonly Action<ReviewTileViewModel> _openPreview;
    private readonly Func<bool> _isActionRunning;
    private bool _thumbnailRequested;

    public ReviewTileViewModel(
        IReadOnlyList<ReviewCopy> copies, bool isKept, ReviewTileLayout layout,
        Action<ReviewTileViewModel> toggleKeep, Action<ReviewTileViewModel> openPreview, Func<bool> isActionRunning)
    {
        Copies = copies;
        IsKept = isKept;
        Layout = layout;
        _toggleKeep = toggleKeep;
        _openPreview = openPreview;
        _isActionRunning = isActionRunning;
    }

    public ReviewTileLayout Layout { get; }

    // One per target the photo is backed up to; the first stands for the photo
    // in the timeline and the preview.
    public IReadOnlyList<ReviewCopy> Copies { get; }
    public PhotoFile Photo => Copies[0].Photo;
    public IEnumerable<ReviewCopy> CandidateCopies => Copies.Where(c => c.Kind == ReviewTileKind.Candidate);
    public ReviewTileKind Kind => CandidateCopies.Any() ? ReviewTileKind.Candidate : Copies[0].Kind;
    public string FileName => Photo.FileName;
    public string FullPath => Photo.Path;
    public string TargetGlyphs => string.Join(" ", Copies.Select(c => ShellPage.TargetGlyph(c.Target)));
    public string TargetNames => NamesOf(Copies);
    public bool IsOnSeveralTargets => Copies.Count > 1;

    // Where each copy stands, for the target badge's tooltip: a photo can stay on
    // one target and go from another.
    public string CopyMarksText => string.Join(Environment.NewLine, Copies.Select(c =>
        $"{c.Target.Name}: {CopyMarkText(c)}"));
    public bool IsVideo => Thumbnails.IsVideo(Photo.Path);
    public bool CanBeKept => Kind == ReviewTileKind.Candidate;

    // Each target is matched on its own, so a copy can stay on one target and go
    // from another (say, when one file's capture time is off).
    public bool StaysSomewhere => Copies.Any(c => c.Kind == ReviewTileKind.Match);

    private static string NamesOf(IEnumerable<ReviewCopy> copies) =>
        string.Join(", ", copies.Select(c => c.Target.Name));

    public string CopiesText => string.Join(Environment.NewLine + Environment.NewLine, Copies.Select(c =>
        $"{c.Target.Name} · {CopyMarkText(c)}{Environment.NewLine}{c.Photo.Path}"));

    private string CopyMarkText(ReviewCopy copy) => copy.Kind switch
    {
        ReviewTileKind.Skipped => AppText.Strings.Format("Review_SkippedBecause", PhotoMatcher.WhySkipped(copy.Photo, copy.Target.PhotoFilter)),
        ReviewTileKind.Match => AppText.Strings.Get("Review_Stays"),
        _ => IsKept ? AppText.Strings.Get("Review_KeptByYou") : AppText.Strings.Get("Review_ToRemove"),
    };
    public string TimeSourceLabel => Photo.TimestampSource switch
    {
        "filename" => AppText.Strings.Get("Preview_TimeFromFileName"),
        "exif" => "EXIF",
        "video" => AppText.Strings.Get("Preview_TimeFromVideo"),
        _ => AppText.Strings.Get("Review_NoCaptureTime"),
    };

    // Burst position text ("Frame 3 of 5, within 3 s"), set when grouped.
    public string BurstPositionText { get; set; } = AppText.Strings.Get("Preview_NotABurst");

    // Set when grouped: the frame's number by capture time (0 when not in a burst),
    // and for a photo that goes, how far the closest photo kept that day is.
    public int BurstFrame { get; set; }
    public int BurstFrames { get; set; }
    public int BurstSpanSeconds { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Reason), nameof(AutomationName), nameof(DecidingPhotoDetail))]
    public partial TimeSpan? ClosestKeptOffset { get; set; }

    // The photo that decided this one: the burst's frame in Google Photos, or else the
    // closest photo kept that day. The preview offers it, to compare.
    public ReviewTileViewModel? BurstKeptFrame { get; set; }

    // Found again after each Keep or Undo (see ReviewViewModel.FindClosestKept).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WhyText), nameof(DecidingPhoto), nameof(HasDecidingPhoto), nameof(DecidingPhotoTitle), nameof(DecidingPhotoDetail))]
    public partial ReviewTileViewModel? ClosestKept { get; set; }

    // The frame of a burst that's in Google Photos: why the others go.
    public bool IsBurstFrameInYourPick => BurstFrames > 0 && Kind == ReviewTileKind.Match;

    // Why the photo stays or goes, under its time.
    public string Reason => Kind == ReviewTileKind.Skipped
        ? PhotoMatcher.WhySkipped(Copies[0].Photo, Copies[0].Target.PhotoFilter)
        : Mark switch
        {
            ReviewMark.KeptByYou => AppText.Strings.Get("Review_ReasonKeptByYou"),
            ReviewMark.ToRemove when StaysSomewhere => MarkText,
            _ when BurstFrames > 0 => AppText.Strings.Format("Review_ReasonFrame", BurstFrame, BurstFrames),
            ReviewMark.Stays => AppText.Strings.Get("Review_ReasonMatches"),
            _ => ClosestKeptOffset switch
            {
                null => AppText.Strings.Get("Review_ReasonNoneKeptThatDay"),
                { } offset when offset < TimeSpan.Zero => AppText.Strings.Format("Review_ReasonKeptEarlier", DurationText.Format(offset)),
                { } offset => AppText.Strings.Format("Review_ReasonKeptLater", DurationText.Format(offset)),
            },
        };

    // ---------------------------------------------------------------- preview's Why

    public ReviewPill StatusPill => Kind == ReviewTileKind.Skipped ? ReviewPill.Skipped
        : Mark switch
        {
            ReviewMark.ToRemove => ReviewPill.ToRemove,
            ReviewMark.KeptByYou => ReviewPill.KeptByYou,
            _ => ReviewPill.Stays,
        };

    public string StatusPillText => StatusPill switch
    {
        ReviewPill.ToRemove => AppText.Strings.Get("Preview_PillToRemove"),
        ReviewPill.KeptByYou => AppText.Strings.Get("Preview_PillKeptByYou"),
        ReviewPill.Skipped => AppText.Strings.Get("Preview_PillSkipped"),
        _ => AppText.Strings.Get("Preview_PillStays"),
    };

    public string WhyText => Kind == ReviewTileKind.Skipped
        ? AppText.Strings.Format("Preview_Skipped", PhotoMatcher.WhySkipped(Copies[0].Photo, Copies[0].Target.PhotoFilter))
        : Mark switch
        {
            ReviewMark.KeptByYou when StaysSomewhere => AppText.Strings.Format("Preview_WhyKeptByYouAlsoOn",
                NamesOf(Copies.Where(c => c.Kind == ReviewTileKind.Match)), NamesOf(CandidateCopies)),
            ReviewMark.KeptByYou => AppText.Strings.Format("Preview_WhyKeptByYou", NamesOf(CandidateCopies)),
            ReviewMark.ToRemove when StaysSomewhere => MarkText,
            ReviewMark.ToRemove when BurstKeptFrame is { } kept =>
                AppText.Strings.Plural("Preview_WhyBurstFrame", BurstFrames, BurstSpanSeconds, kept.BurstFrame, BurstFrame),
            ReviewMark.ToRemove when ClosestKept is null => AppText.Strings.Plural("Preview_WhyNoMatch", PhotoMatcher.ToleranceSeconds)
                + " " + AppText.Strings.Get("Preview_WhyNoneStaysThatDay"),
            ReviewMark.ToRemove => AppText.Strings.Plural("Preview_WhyNoMatch", PhotoMatcher.ToleranceSeconds),
            _ => Copies.Select(c => c.TimeApart).FirstOrDefault(t => t is not null) switch
            {
                null => AppText.Strings.Get("Preview_WhyMatches"),
                { } apart when apart < TimeSpan.FromSeconds(0.05) => AppText.Strings.Get("Preview_WhyMatchesExactly"),
                { } apart => AppText.Strings.Format("Preview_WhyMatchesApart", SecondsApartText(apart)),
            },
        };

    // Matches are within a couple of seconds, so tenths tell them apart: "0.2".
    private static string SecondsApartText(TimeSpan apart) =>
        AppText.Strings.Format("Preview_SecondsApart", Math.Round(apart.TotalSeconds, 1).ToString("0.0", DisplayLanguage.Culture))
            .Replace(' ', '\u00A0');

    public ReviewTileViewModel? DecidingPhoto => Mark == ReviewMark.ToRemove && !StaysSomewhere
        ? BurstKeptFrame ?? ClosestKept
        : null;

    public bool HasDecidingPhoto => DecidingPhoto is not null;

    public string DecidingPhotoTitle => BurstKeptFrame is not null
        ? AppText.Strings.Get("Preview_TheFrameYouKept")
        : AppText.Strings.Get("Preview_ClosestYouKept");

    public string DecidingPhotoDetail => DecidingPhoto switch
    {
        null => "",
        { } burstFrame when BurstKeptFrame is not null =>
            AppText.Strings.Format("Preview_DecidingFrame", burstFrame.ShortTimeText(ShowTimesInUtc), burstFrame.BurstFrame),
        { } closest => AppText.Strings.Format("Preview_DecidingClosest", closest.ShortTimeText(ShowTimesInUtc),
            ClosestKeptOffset < TimeSpan.Zero
                ? AppText.Strings.Format("Preview_Earlier", DurationText.Format(ClosestKeptOffset.Value))
                : AppText.Strings.Format("Preview_Later", DurationText.Format(ClosestKeptOffset ?? TimeSpan.Zero))),
    };

    public bool IsInBurst => BurstFrames > 0;

    // In the All view, photos that go are dimmed among the ones that stay.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDimmed))]
    public partial bool IsInAllView { get; set; }

    public bool IsDimmed => IsInAllView && IsMarkedToRemove;

    // Keep shows while the pointer is over the photo or focus is in it, so photos
    // rest without buttons.
    [ObservableProperty]
    public partial bool IsPointerOver { get; set; }

    [ObservableProperty]
    public partial bool IsFocusWithin { get; set; }

    public string AutomationName => $"{TimeLine}, {MarkText}, {Reason}";

    public long SizeBytes => Photo.SizeBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepButtonText), nameof(Mark), nameof(IsMarkedToRemove), nameof(MarkText), nameof(Reason), nameof(IsDimmed), nameof(AutomationName), nameof(CopiesText), nameof(CopyMarksText),
        nameof(StatusPill), nameof(StatusPillText), nameof(WhyText), nameof(DecidingPhoto), nameof(HasDecidingPhoto), nameof(DecidingPhotoTitle), nameof(DecidingPhotoDetail))]
    public partial bool IsKept { get; set; }

    // Read by the tile's Image binding when the tile is first laid out, which is
    // exactly when decoding should start; tiles that are never shown never decode.
    public ImageSource? Thumbnail
    {
        get
        {
            LoadThumbnailOnce();
            return _thumbnail;
        }
        private set => SetProperty(ref _thumbnail, value);
    }
    private ImageSource? _thumbnail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeLine), nameof(AutomationName), nameof(DecidingPhotoDetail))]
    public partial bool ShowTimesInUtc { get; set; }

    // Where the time came from (TimeSourceLabel) is in the preview, for when a match looks wrong.
    public string TimeLine => Photo.Timestamp is null ? TimeSourceLabel : ShortTimeText(ShowTimesInUtc);

    public string KeepButtonText => IsKept ? AppText.Strings.Get("Review_UndoKeep") : AppText.Strings.Get("Review_Keep");
    public ReviewMark Mark => Kind != ReviewTileKind.Candidate ? ReviewMark.Stays
        : IsKept ? ReviewMark.KeptByYou
        : ReviewMark.ToRemove;

    public bool IsMarkedToRemove => Mark == ReviewMark.ToRemove;

    public string MarkText => Kind == ReviewTileKind.Skipped
        ? AppText.Strings.Format("Review_SkippedBecause", PhotoMatcher.WhySkipped(Copies[0].Photo, Copies[0].Target.PhotoFilter))
        : Mark switch
        {
            ReviewMark.ToRemove when StaysSomewhere => AppText.Strings.Format("Review_ToRemoveFromStaysOn",
                NamesOf(CandidateCopies), NamesOf(Copies.Where(c => c.Kind == ReviewTileKind.Match))),
            ReviewMark.ToRemove => AppText.Strings.Get("Review_ToRemove"),
            ReviewMark.KeptByYou => AppText.Strings.Get("Review_KeptByYou"),
            _ => AppText.Strings.Get("Review_Stays"),
        };

    public string ShortTimeText(bool inUtc) => Photo.Timestamp is { } time
        ? (inUtc ? time.UtcDateTime : time.ToLocalTime().DateTime).ToString("HH:mm:ss", CultureInfo.CurrentCulture) + (inUtc ? " UTC" : "")
        : "–";

    public string LocalTimeText => Photo.Timestamp is { } time
        ? time.ToLocalTime().ToString(AppText.Strings.Get("Pattern_PreviewWhen"), DisplayLanguage.Culture)
        : AppText.Strings.Get("Preview_Unknown");

    public string UtcTimeText => Photo.Timestamp is { } time
        ? time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " UTC"
        : AppText.Strings.Get("Preview_Unknown");

    public string TypeAndSizeText
    {
        get
        {
            var type = IsVideo ? AppText.Strings.Get("Review_VideoBadge") : Extension(Photo.Path);
            if (Photo.LivePhotoVideoPath is { } video)
                type = AppText.Strings.Format("Preview_LivePhotoType", type, Extension(video));
            return $"{type} · {FileSizeText.Format(SizeBytes)}";
        }
    }

    private static string Extension(string path) => Path.GetExtension(path).TrimStart('.').ToUpperInvariant();

    private async void LoadThumbnailOnce()
    {
        if (_thumbnailRequested)
            return;
        _thumbnailRequested = true;
        Thumbnail = await Thumbnails.LoadAsync(Photo.Path, TileThumbnailPixels);
    }

    // Once a stage or delete has taken its list of photos, Keep can no longer
    // change what happens to them, so it's unavailable until the run finishes.
    [RelayCommand(CanExecute = nameof(CanToggleKeep))]
    private void ToggleKeep() => _toggleKeep(this);

    private bool CanToggleKeep() => !_isActionRunning();

    [RelayCommand]
    private void OpenPreview() => _openPreview(this);

    [RelayCommand]
    private void OpenOriginal() => BrowserLauncher.Open(Photo.Path);

    [RelayCommand]
    private void ShowInFolder() => FileExplorer.ShowInFolder(Photo.Path);
}

