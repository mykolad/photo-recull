using CommunityToolkit.Mvvm.ComponentModel;
using PhotoRecull.App.Localization;
using PhotoRecull.Core.Library;

namespace PhotoRecull.App.ViewModels;

// What every tile shares: the photos' height (4:3 at the column width the window
// allows) and whether Keep shows on every tile, once a touch was seen (no hover).
public sealed partial class ReviewTileLayout : ObservableObject
{
    [ObservableProperty]
    public partial double ImageHeight { get; set; } = 120;

    [ObservableProperty]
    public partial double ColumnWidth { get; set; } = 160;

    [ObservableProperty]
    public partial int Columns { get; set; } = 6;

    [ObservableProperty]
    public partial bool ShowsKeepAlways { get; set; }

    // Photos that go, in the All view: set from the theme, and again when it changes.
    [ObservableProperty]
    public partial double DimmedOpacity { get; set; } = 0.42;
}

// A run of single photos that flow together, or one burst on rows of its own,
// in a tinted box with its label, as wide as its frames.
public sealed class ReviewSegmentViewModel(string? burstLabel, List<ReviewTileViewModel> tiles, ReviewTileLayout layout)
{
    public string BurstLabel { get; } = burstLabel ?? "";
    public bool IsBurst => burstLabel is not null;
    public List<ReviewTileViewModel> Tiles { get; } = tiles;
    public ReviewTileLayout Layout { get; } = layout;

    // Again after a Keep or Undo, which can give a photo a detail or take it away.
    public void MakeRoomForDetails()
    {
        bool hasDetails = Tiles.Any(t => t.Detail.Length > 0);
        foreach (var tile in Tiles)
            tile.HasRoomForDetail = hasDetails;
    }
}

public sealed partial class ReviewDayViewModel : ObservableObject
{
    private readonly List<ReviewTileViewModel> _allPhotos;
    private readonly bool _countsWhatStays;

    public ReviewDayViewModel(string dayLabel, List<ReviewTileViewModel> allPhotos, List<ReviewSegmentViewModel> segments, bool countsWhatStays)
    {
        DayLabel = dayLabel;
        _allPhotos = allPhotos;
        _countsWhatStays = countsWhatStays;
        Segments = segments;
    }

    public string DayLabel { get; }

    public List<ReviewSegmentViewModel> Segments { get; }

    public string CountsText
    {
        get
        {
            if (!_countsWhatStays)
                return AppText.Strings.Plural("Review_DayPhotos", _allPhotos.Count);
            int toRemove = _allPhotos.Count(p => p.Mark == ReviewMark.ToRemove);
            int staying = _allPhotos.Count - toRemove;
            return (toRemove, staying) switch
            {
                (_, 0) => AppText.Strings.Plural("Review_DayToRemove", toRemove),
                (0, _) => AppText.Strings.Plural("Review_DayStaying", staying),
                _ => AppText.Strings.Format("Review_DayCounts",
                    AppText.Strings.Plural("Review_DayToRemove", toRemove), AppText.Strings.Plural("Review_DayStaying", staying)),
            };
        }
    }

    public string AutomationName => $"{DayLabel}, {CountsText}";

    public void Refresh()
    {
        OnPropertyChanged(nameof(CountsText));
        OnPropertyChanged(nameof(AutomationName));
    }
}
