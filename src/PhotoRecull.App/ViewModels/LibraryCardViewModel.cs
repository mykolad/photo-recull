using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;

namespace PhotoRecull.App.ViewModels;

public enum LibraryCardStatus
{
    NotCleaned,
    Picked,
    ReadyToAct,
    Staged,
    Done,
    KeptEverything,
}

// A cleanup's card: a collage of photos that stayed, its range and state, a big
// figure with its unit, a line under it, and what to do next.
public sealed partial class LibraryCardViewModel : ObservableObject
{
    private readonly IReadOnlyList<string> _coverPaths;
    private readonly ImageSource?[] _covers = new ImageSource?[CoverPhotos.Count];
    private bool _coversRequested;

    public LibraryCardViewModel(Cleanup cleanup, IReadOnlyList<string> coverPaths, Action<Cleanup> open)
    {
        Cleanup = cleanup;
        _coverPaths = coverPaths;
        RangeLabel = DateRangeLabel.Format(cleanup.From, cleanup.To);
        Status = StatusOf(cleanup.State);
        // Numbers follow the regional format; words, the app's language.
        var culture = CultureInfo.CurrentCulture;
        (BigNumber, BigUnit, Line, ActionText) = cleanup.State switch
        {
            CleanupState.Picked => (cleanup.PickedCount.ToString("N0", culture), AppText.Strings.Get("Library_UnitPicked"),
                AppText.Strings.Get("Library_NotScanned"), AppText.Strings.Get("Library_Continue")),
            CleanupState.ReadyToAct => ((cleanup.ToRemoveCount ?? 0).ToString("N0", culture),
                AppText.Strings.Get("Library_UnitToRemove") + (cleanup.ToRemoveBytes is { } bytes ? $" · {FileSizeText.Format(bytes)}" : ""),
                PickedLine(cleanup), AppText.Strings.Get("Library_ContinueReview")),
            // Shown as the size it frees once the review folder is measured.
            CleanupState.Staged => (cleanup.StagedCount.ToString("N0", culture), AppText.Strings.Plural("Library_UnitPhotosWaiting", cleanup.StagedCount),
                AppText.Strings.Plural("Library_InReviewFolder", cleanup.StagedCount), AppText.Strings.Get("Library_ReviewStaged")),
            CleanupState.KeptEverything => (AppText.Strings.Get("Library_Nothing"), AppText.Strings.Get("Library_UnitRemoved"),
                $"{AppText.Strings.Get("Library_MovedAllBack")} · {AppText.Strings.Plural("Library_PickedCount", cleanup.PickedCount)}",
                AppText.Strings.Get("Library_RunAgain")),
            // Marked as done without a run: every photo matched, or the rest were kept by hand.
            // With only photos or only videos looked at, the others may not match.
            CleanupState.Done when cleanup is { RemovedCount: 0, FreedBytes: 0, KeptByUserCount: 0, HasEverRun: false, Media: MediaFilter.PhotosAndVideos } => (AppText.Strings.Get("Library_InSync"), "",
                $"{AppText.Strings.Get("Result_NothingToRemove")} · {AppText.Strings.Plural("Library_PickedCount", cleanup.PickedCount)}",
                AppText.Strings.Get("Library_RunAgain")),
            CleanupState.Done when cleanup is { RemovedCount: 0, FreedBytes: 0 } => (AppText.Strings.Get("Library_Nothing"), AppText.Strings.Get("Library_UnitRemoved"),
                PickedLine(cleanup), AppText.Strings.Get("Library_RunAgain")),
            _ => (FileSizeText.Format(cleanup.FreedBytes), AppText.Strings.Get("Library_UnitFreed"),
                AppText.Strings.Plural("Library_RemovedAndPicked", cleanup.RemovedCount, cleanup.PickedCount), AppText.Strings.Get("Library_RunAgain")),
        };
        ActionCommand = new RelayCommand(() => open(cleanup));
    }

    public Cleanup Cleanup { get; }
    public string RangeLabel { get; }
    public LibraryCardStatus Status { get; }
    public string StatusText => StatusLabel(Status);
    [ObservableProperty]
    public partial string BigNumber { get; set; }

    [ObservableProperty]
    public partial string BigUnit { get; set; }

    [ObservableProperty]
    public partial string Line { get; set; }

    public string ActionText { get; }
    public IRelayCommand ActionCommand { get; }
    public bool HasFreedSpace => Cleanup.FreedBytes > 0 && Status == LibraryCardStatus.Done;
    public bool CanBeDiscarded => Cleanup.CanBeDiscarded;

    public ImageSource? Cover0 => CoverAt(0);
    public ImageSource? Cover1 => CoverAt(1);
    public ImageSource? Cover2 => CoverAt(2);

    // What's still in the review folder, measured: some may have been deleted by hand.
    public void ShowReviewFolder(int photos, long bytes)
    {
        BigNumber = FileSizeText.Format(bytes);
        BigUnit = AppText.Strings.Get("Library_UnitWaiting");
        Line = AppText.Strings.Plural("Library_InReviewFolder", photos);
    }

    private static string PickedLine(Cleanup cleanup) => cleanup.KeptByUserCount > 0
        ? $"{AppText.Strings.Plural("Library_PickedCount", cleanup.PickedCount)} · {AppText.Strings.Plural("Review_KeptByYouCount", cleanup.KeptByUserCount)}"
        : AppText.Strings.Plural("Library_PickedCount", cleanup.PickedCount);

    // Read by the Image bindings when the card is first laid out.
    private ImageSource? CoverAt(int index)
    {
        if (!_coversRequested)
        {
            _coversRequested = true;
            _ = LoadCoversAsync();
        }
        return _covers[index];
    }

    private async Task LoadCoversAsync()
    {
        int generation = ThumbnailCache.Generation;
        for (int i = 0; i < _coverPaths.Count && i < _covers.Length; i++)
        {
            _covers[i] = await ThumbnailCache.LoadAsync(_coverPaths[i], generation);
            OnPropertyChanged($"Cover{i}");
        }
    }

    public static string StatusLabel(LibraryCardStatus status) => status switch
    {
        LibraryCardStatus.NotCleaned => AppText.Strings.Get("Status_NotCleaned"),
        LibraryCardStatus.Picked => AppText.Strings.Get("Status_Picked"),
        LibraryCardStatus.ReadyToAct => AppText.Strings.Get("Status_ReadyToAct"),
        LibraryCardStatus.Staged => AppText.Strings.Get("Status_Staged"),
        LibraryCardStatus.KeptEverything => AppText.Strings.Get("Status_KeptEverything"),
        _ => AppText.Strings.Get("Status_Done"),
    };

    public static LibraryCardStatus StatusOf(CleanupState state) => state switch
    {
        CleanupState.Picked => LibraryCardStatus.Picked,
        CleanupState.ReadyToAct => LibraryCardStatus.ReadyToAct,
        CleanupState.Staged => LibraryCardStatus.Staged,
        CleanupState.KeptEverything => LibraryCardStatus.KeptEverything,
        _ => LibraryCardStatus.Done,
    };
}
