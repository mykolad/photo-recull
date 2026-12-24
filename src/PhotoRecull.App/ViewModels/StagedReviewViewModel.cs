using System.Collections.ObjectModel;
using System.Diagnostics;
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

namespace PhotoRecull.App.ViewModels;

// A Staged cleanup's photos waiting in their stage folders: delete them for good,
// or move any back to keep them. The cleanup is finished once none are left.
public sealed partial class StagedReviewViewModel : PhotoPreviewViewModel
{
    private Cleanup _cleanup;

    public StagedReviewViewModel(Guid cleanupId) =>
        _cleanup = AppServices.Database.LoadCleanups().First(c => c.Id == cleanupId);

    // The staged photos are checked in the background: a NAS that's off can take a
    // while to answer, and the window mustn't freeze meanwhile.
    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var inventory = await Task.Run(() => LoadWithCaptureTimes(_cleanup.Id));
            // Left meanwhile: the cleanup may have changed on a newer page since.
            if (_isClosed)
                return;
            _cleanup = AppServices.Database.LoadCleanups().First(c => c.Id == _cleanup.Id);
            await SettleIfNothingIsLeftAsync(Show(inventory));
        }
        finally
        {
            IsLoading = false;
        }
    }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    private bool _isClosed;

    public void Close() => _isClosed = true;

    public string Title => DateRangeLabel.Format(_cleanup.From, _cleanup.To);

    public string Breadcrumb => AppText.Strings.Format("Staged_Breadcrumb", Title);

    public ReviewTileLayout Layout { get; } = new();

    // As Review shows them: times and days in UTC when that's chosen there.
    private readonly bool _showTimesInUtc = AppServices.Database.LoadSettings().ShowCaptureTimesInUtc;

    public ObservableCollection<StagedDayViewModel> Days { get; } = [];

    // Read with the inventory, in the background, as the scan reads them: the photos
    // are grouped by the day they were taken, like Review's.
    private readonly Dictionary<string, PhotoFile?> _readPhotos = new(StringComparer.OrdinalIgnoreCase);

    private StagedInventory LoadWithCaptureTimes(Guid cleanupId)
    {
        var inventory = StagedPhotos.Load(AppServices.Database, cleanupId);
        List<string> unread;
        lock (_readPhotos)
            unread = inventory.Photos.Select(p => p.StagedPath).Where(p => !_readPhotos.ContainsKey(p)).ToList();
        var read = ReadCaptureTimes(unread);
        lock (_readPhotos)
            foreach (var path in unread)
                _readPhotos[path] = read.GetValueOrDefault(path);
        return inventory;
    }

    // Only what's on this PC: showing the folder mustn't download online-only files,
    // and a time it can't read (a NAS gone meanwhile) is left unknown. Videos are read
    // apart from stills: a Live Photo's video staged on its own is a tile of its own,
    // which the scanner would otherwise join to its still and not read.
    private static Dictionary<string, PhotoFile> ReadCaptureTimes(List<string> paths)
    {
        try
        {
            var local = paths.Where(p => !PhotoScanner.IsOnlineOnly(p)).ToLookup(PhotoScanner.IsVideo);
            return PhotoScanner.ReadPhotos(local[false].ToList()).Concat(PhotoScanner.ReadPhotos(local[true].ToList()))
                .ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    // Before Delete: locked as during a run while the Store license is read and any
    // purchase prompt is open. Moving photos back is never asked about.
    public async Task<bool> MayDeleteAsync(Func<Guid?, Task<bool>> allowAct)
    {
        IsActing = true;
        try
        {
            return await allowAct(_cleanup.Id);
        }
        finally
        {
            IsActing = false;
        }
    }

    public ObservableCollection<StagedTileViewModel> Photos { get; } = [];

    public bool HasPhotos => Photos.Count > 0;

    public string WaitingCount => Photos.Count == 0
        ? AppText.Strings.Get("Staged_NoneLeft")
        : AppText.Strings.Plural("Staged_WaitingCount", Photos.Count, FileSizeText.Format(Photos.Sum(p => p.Photo.SizeBytes)));

    public string WaitingWhere => Photos.Count == 0 ? "" : AppText.Strings.Plural("Staged_WaitingWhere", Photos.Count);

    public string DeleteButtonText => AppText.Strings.Plural("Staged_DeleteButtonCount", Photos.Count);

    // The newest move into the review folder, and where it went.
    private CleanupRun? LatestStageRun => AppServices.Database.LoadRunsNewestFirst()
        .FirstOrDefault(r => r.CleanupId == _cleanup.Id && r.Action == CleanupAction.Staged && r.Destination is not null);

    public string MovedText => LatestStageRun is { } run
        ? AppText.Strings.Format("Staged_MovedOn",
            run.RanAt.ToLocalTime().ToString(AppText.Strings.Get("Pattern_HistoryWhen"), DisplayLanguage.Culture), run.Destination)
        : "";

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (LatestStageRun?.Destination is { } folder && await Task.Run(() => Directory.Exists(folder)))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        else
            ShellPage.Current?.ShowToast(AppText.Strings.Get("Toast_StageFolderGone"), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MoveAllBackCommand))]
    public partial bool IsActing { get; set; }

    partial void OnIsActingChanged(bool value) => ActInPreviewCommand.NotifyCanExecuteChanged();

    [ObservableProperty]
    public partial string? ResultMessage { get; set; }

    [ObservableProperty]
    public partial bool ResultHasFailures { get; set; }

    // Deleting from a stage folder on a network drive skips the Windows Recycle Bin.
    public bool DeletesArePermanent => Photos.Any(p => !CanGoToRecycleBin(p.Photo));

    // Both parts of a Live Photo: a retry can stage its video and its photo on
    // different drives.
    private static bool CanGoToRecycleBin(StagedPhoto photo) =>
        FileActions.HasRecycleBin(photo.StagedPath)
        && (photo.StagedVideoPath is not { } video || FileActions.HasRecycleBin(video));

    // For the Delete dialog: one row per backup the photos came from.
    public IReadOnlyList<DeleteTarget> PhotosPerTarget() => Photos
        .GroupBy(p => p.Photo.Target)
        .Select(g => new DeleteTarget(g.Key, g.Count(), g.Sum(p => p.Photo.SizeBytes), g.Any(p => !CanGoToRecycleBin(p.Photo)),
            DeletesIn: string.Join(", ", g.SelectMany(p => (string?[])[p.Photo.StagedPath, p.Photo.StagedVideoPath])
                .OfType<string>().Where(path => !FileActions.HasRecycleBin(path))
                .Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase))))
        .ToList();

    public event EventHandler? AllHandled;

    // Stage folders that couldn't be checked (a NAS that's off): their photos
    // aren't listed, and the cleanup isn't taken as done.
    [ObservableProperty]
    public partial string? UnreachableMessage { get; set; }

    private StagedInventory Show(StagedInventory inventory)
    {
        Photos.Clear();
        Days.Clear();
        Dictionary<string, PhotoFile?> readPhotos;
        lock (_readPhotos)
            readPhotos = new(_readPhotos, StringComparer.OrdinalIgnoreCase);
        foreach (var photo in inventory.Photos)
            Photos.Add(new StagedTileViewModel(photo, readPhotos.GetValueOrDefault(photo.StagedPath), _showTimesInUtc, Layout, MoveBack, ShowPreview));
        // Newest first, as in Review; photos with no capture time last.
        foreach (var day in Photos
            .GroupBy(t => t.TakenAt is { } at ? DateRangeFilter.CaptureDay(at, _showTimesInUtc ? TimeZoneInfo.Utc : TimeZoneInfo.Local) : (DateOnly?)null)
            .OrderBy(g => g.Key is null).ThenByDescending(g => g.Key))
        {
            var label = day.Key is { } d
                ? d.ToDateTime(TimeOnly.MinValue).ToString(AppText.Strings.Get("Pattern_ReviewDay"), DisplayLanguage.Culture)
                : AppText.Strings.Get("Review_NoCaptureTime");
            Days.Add(new StagedDayViewModel(label, day.OrderByDescending(t => t.TakenAt).ThenBy(t => t.FileName).ToList()));
        }
        _shownInOrder = Days.SelectMany(d => d.Tiles).ToList();
        UnreachableMessage = inventory.UnreachableFolders.Count == 0 ? null
            : AppText.Strings.Format("Staged_CantReach", string.Join(", ", inventory.UnreachableFolders));
        OnPropertyChanged(nameof(HasPhotos));
        OnPropertyChanged(nameof(WaitingCount));
        OnPropertyChanged(nameof(WaitingWhere));
        OnPropertyChanged(nameof(DeleteButtonText));
        OnPropertyChanged(nameof(MovedText));
        MoveAllBackCommand.NotifyCanExecuteChanged();
        return inventory;
    }

    private async Task SettleIfNothingIsLeftAsync(StagedInventory inventory)
    {
        var cleanup = _cleanup;
        var finished = await Task.Run(() => StagedPhotos.SettledIfNothingIsLeft(AppServices.Database, cleanup, inventory));
        if (finished is null || _isClosed)
            return;
        _cleanup = finished;
        AppServices.Database.SaveCleanup(_cleanup);
        ResultHasFailures = false;
        ResultMessage = KeptEverything ? AppText.Strings.Get("Staged_NoneLeftKept") : AppText.Strings.Get("Staged_NoneLeftDone");
    }

    public bool KeptEverything => _cleanup.State == CleanupState.KeptEverything;

    // ---------------------------------------------------------------- preview

    private List<StagedTileViewModel> _shownInOrder = [];

    protected override IReadOnlyList<PreviewedPhoto> PhotosInOrder => _shownInOrder;

    protected override bool CanActInPreview() => !IsActing;

    // Once the photo is back, the preview goes on to the next one, unless another was
    // opened meanwhile.
    protected override async void ActOn(PreviewedPhoto photo)
    {
        if (IsActing || photo is not StagedTileViewModel tile)
            return;
        int position = _shownInOrder.IndexOf(tile);
        await ActAsync(CleanupAction.MovedBack, [tile.Photo]);
        if (PreviewTile is not { } shown)
            return;
        // Why it failed is said on the page.
        if (ResultHasFailures || _shownInOrder.Count == 0)
            PreviewTile = null;
        else
            ShowPreview(_shownInOrder.FirstOrDefault(t => t.FullPath == shown.FullPath)
                ?? _shownInOrder[Math.Min(position, _shownInOrder.Count - 1)]);
    }

    // ---------------------------------------------------------------- actions

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task MoveAllBackAsync() => ActAsync(CleanupAction.MovedBack, Photos.Select(p => p.Photo).ToList());

    public Task DeleteAllAsync() => ActAsync(CleanupAction.Deleted, Photos.Select(p => p.Photo).ToList());

    private bool CanAct() => !IsActing && Photos.Count > 0;

    private async void MoveBack(StagedTileViewModel tile)
    {
        if (!IsActing)
            await ActAsync(CleanupAction.MovedBack, [tile.Photo]);
    }

    // Recorded like a stage or delete, photo by photo, so History shows it and a
    // crash midway is finished at the next start.
    private async Task ActAsync(CleanupAction action, List<StagedPhoto> photos)
    {
        if (photos.Count == 0)
            return;
        IsActing = true;
        AppServices.IsRunInProgress = true;
        try
        {
            // Both History rows, the move here and this delete, find them by this path.
            if (action == CleanupAction.Deleted)
                await ThumbnailCache.KeepSomeAsync(photos, p => p.Target, p => p.StagedPath);
            var ranAt = DateTimeOffset.Now;
            var ownerWindow = App.MainWindow.Handle;
            var photoOfCopy = action == CleanupAction.Deleted ? ActPhotosByPath(photos) : [];
            var recorded = new List<(long RunId, ActPhoto? Photo, bool Succeeded)>();
            var runs = await Task.Run(() => photos
                .GroupBy(p => p.Target)
                .Select(g =>
                {
                    var targetPhotos = g.ToList();
                    bool toRecycleBin = action == CleanupAction.Deleted && targetPhotos.All(CanGoToRecycleBin);
                    var started = new CleanupRun(_cleanup.Id, ranAt, action, g.Key,
                        action == CleanupAction.MovedBack ? g.Key.FolderPath : null, 0, 0, 0)
                    {
                        WentToRecycleBin = action == CleanupAction.Deleted ? toRecycleBin : null,
                    };
                    long runId = AppServices.Database.StartRun(started);
                    // A photo moved back is kept in the same step as it's recorded, so
                    // running the cleanup again won't offer it, even if this is cut off.
                    var stillOfVideo = targetPhotos.Where(p => p.OriginalStillPath is not null)
                        .ToDictionary(p => p.StagedPath, p => p.OriginalStillPath!, StringComparer.OrdinalIgnoreCase);
                    void Record(RunFile file)
                    {
                        var withPhoto = file with { Photo = photoOfCopy.TryGetValue(file.Path, out var photo) ? photo : null };
                        AppServices.Database.RecordRunFile(runId, withPhoto,
                            keptFor: action == CleanupAction.MovedBack ? _cleanup.Id : null,
                            alsoKept: stillOfVideo.GetValueOrDefault(file.Path));
                        recorded.Add((runId, withPhoto.Photo, withPhoto.Succeeded));
                    }
                    var result = action == CleanupAction.MovedBack
                        ? FileActions.MoveBack(targetPhotos, Record)
                        : Delete(targetPhotos, toRecycleBin, Record, ownerWindow);
                    return started with
                    {
                        Id = runId,
                        SucceededCount = result.SucceededCount,
                        FailedCount = result.Failures.Count,
                        FreedBytes = action == CleanupAction.Deleted ? result.SucceededBytes : 0,
                    };
                })
                .ToList());

            if (PhotosCompleted.PerRun(recorded) is { } photosCompletedPerRun)
                runs = runs.Select(r => r with { PhotosCompleted = photosCompletedPerRun.GetValueOrDefault(r.Id) }).ToList();
            var remaining = await Task.Run(() => LoadWithCaptureTimes(_cleanup.Id));
            int succeeded = runs.Sum(r => r.SucceededCount), failed = runs.Sum(r => r.FailedCount);
            _cleanup = _cleanup with
            {
                State = CleanupState.Staged,
                StagedCount = remaining.Photos.Count,
                RemovedCount = _cleanup.RemovedCount + (action == CleanupAction.Deleted ? runs.Sum(r => r.PhotosCompleted ?? r.SucceededCount) : 0),
                KeptByUserCount = _cleanup.KeptByUserCount + (action == CleanupAction.MovedBack ? succeeded : 0),
                FreedBytes = _cleanup.FreedBytes + runs.Sum(r => r.FreedBytes),
                LastActivityAt = ranAt,
                HasEverRun = true,
            };
            if (remaining.IsVerifiedEmpty)
            {
                var emptied = _cleanup;
                _cleanup = emptied with { State = await Task.Run(() => StagedPhotos.StateOnceEmpty(AppServices.Database, emptied)) };
            }
            AppServices.Database.CompleteRunsWithCleanup(_cleanup, runs);

            ResultHasFailures = failed > 0;
            ResultMessage = (action == CleanupAction.MovedBack
                ? AppText.Strings.Plural("Staged_MovedBack", succeeded)
                : AppText.Strings.Plural("Staged_Deleted", succeeded)) + (failed > 0
                ? " " + AppText.Strings.Plural("Staged_FailedPhotos", failed, string.Join("; ", runs.SelectMany(r => AppServices.Database.LoadRunFiles(r.Id)).Where(f => !f.Succeeded).Select(f => $"{Path.GetFileName(f.Path)} ({f.FailureReason})").Take(3)))
                : "");
            if (Show(remaining).IsVerifiedEmpty)
                AllHandled?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            AppServices.IsRunInProgress = false;
            IsActing = false;
            MoveAllBackCommand.NotifyCanExecuteChanged();
        }
    }

    // The staged files are listed one by one, but a photo on two backups is one photo removed.
    private Dictionary<string, ActPhoto> ActPhotosByPath(List<StagedPhoto> photos)
    {
        lock (_readPhotos)
            return PhotosCompleted.NumberCopies(photos
                .Select(p => (p.Target, _readPhotos.GetValueOrDefault(p.StagedPath) ?? AsPhotoFile(p))).ToList());
    }

    private static PhotoFile AsPhotoFile(StagedPhoto photo) =>
        new(photo.StagedPath, photo.FileName, null, IsIphone: true, TimestampSource: null)
        {
            LivePhotoVideoPath = photo.StagedVideoPath,
        };

    private static FileActionResult Delete(
        List<StagedPhoto> photos, bool toRecycleBin, Action<RunFile> onPhotoDone, IntPtr ownerWindow)
    {
        var files = photos.Select(AsPhotoFile).ToList();
        return toRecycleBin
            ? FileActions.MoveToRecycleBin(files, onPhotoDone, ownerWindow)
            : FileActions.DeletePermanently(files, onPhotoDone);
    }
}

public sealed class StagedDayViewModel(string dayLabel, List<StagedTileViewModel> tiles)
{
    public string DayLabel { get; } = dayLabel;
    public List<StagedTileViewModel> Tiles { get; } = tiles;
    public string CountsText { get; } =
        $"{AppText.Strings.Plural("Review_DayPhotos", tiles.Count)} · {FileSizeText.Format(tiles.Sum(t => t.Photo.SizeBytes))}";
    public string AutomationName => $"{DayLabel}, {CountsText}";
}

public sealed partial class StagedTileViewModel(
    StagedPhoto photo, PhotoFile? read, bool showTimeInUtc, ReviewTileLayout layout,
    Action<StagedTileViewModel> moveBack, Action<StagedTileViewModel> openPreview) : PreviewedPhoto
{
    private bool _thumbnailRequested;
    private ImageSource? _thumbnail;

    public StagedPhoto Photo { get; } = photo;
    public override DateTimeOffset? TakenAt => read?.Timestamp;
    public override string? TakenAtSource => read?.TimestampSource;
    public ReviewTileLayout Layout { get; } = layout;
    public override string FileName => Photo.FileName;
    public override string FullPath => Photo.StagedPath;
    public override long SizeBytes => Photo.SizeBytes;
    public override string? VideoOfLivePhoto => Photo.StagedVideoPath;
    public override ReviewPill StatusPill => ReviewPill.InReviewFolder;
    public override string WhyText => Photo.StagedAt is { } at
        ? AppText.Strings.Format("Preview_WhyInReviewFolder", at.ToLocalTime().ToString(AppText.Strings.Get("Pattern_ReviewDay"), DisplayLanguage.Culture))
        : AppText.Strings.Get("Preview_WhyInReviewFolderNoDate");
    public override string FilesText => $"{OriginalFolder}{Environment.NewLine}{Photo.StagedPath}";
    public override bool HasAction => true;
    public override string ActionText => AppText.Strings.Get("Preview_MoveBack");
    public string TimeText => TakenAt is not { } at ? "–"
        : showTimeInUtc ? at.UtcDateTime.ToString("HH:mm:ss", CultureInfo.CurrentCulture) + " UTC"
        : at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
    public string SizeText => FileSizeText.Format(Photo.SizeBytes);
    public string AutomationName => $"{FileName}, {TimeText}, {SizeText}, {OriginalFolder}";

    [ObservableProperty]
    public partial bool IsPointerOver { get; set; }

    [ObservableProperty]
    public partial bool IsFocusWithin { get; set; }
    // Below the target's folder, which the target's name stands for.
    public string OriginalFolder
    {
        get
        {
            var below = Path.GetRelativePath(Photo.Target.FolderPath, Path.GetDirectoryName(Photo.OriginalPath)!);
            var target = Photo.Target.Name;
            return below == "." || below.StartsWith("..", StringComparison.Ordinal)
                ? AppText.Strings.Format("Staged_From", target)
                : AppText.Strings.Format("Staged_FromSubfolder", target, below);
        }
    }

    // Decoded when the tile is first laid out, like the Review timeline's tiles.
    public override ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailRequested)
            {
                _thumbnailRequested = true;
                _ = LoadThumbnailAsync();
            }
            return _thumbnail;
        }
        protected set => SetProperty(ref _thumbnail, value);
    }

    private async Task LoadThumbnailAsync() =>
        Thumbnail = await Thumbnails.LoadAsync(Photo.StagedPath, ReviewTileViewModel.TileThumbnailPixels);

    [RelayCommand]
    private void MoveBack() => moveBack(this);

    [RelayCommand]
    private void OpenPreview() => openPreview(this);
}
