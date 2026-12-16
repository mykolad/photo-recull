using PhotoRecull.Core.Settings;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.Core.Library;

// A photo waiting in a stage folder, and where it came from on its target.
public sealed record StagedPhoto(
    TargetSettings Target, string StagedPath, string OriginalPath, string? StagedVideoPath, string? OriginalVideoPath)
{
    public string FileName => Path.GetFileName(StagedPath);

    // Read once, with the inventory, in the background: a stage folder can be on a NAS.
    public long SizeBytes { get; init; }

    // For a Live Photo's video staged on its own: the photo it belongs to, which
    // moving the video back keeps too, so running the cleanup again won't offer
    // the pair (the scanner joins them again).
    public string? OriginalStillPath { get; init; }

    // When it was moved to the review folder.
    public DateTimeOffset? StagedAt { get; init; }

    public StagedPhoto WithSizeRead() =>
        this with { SizeBytes = SizeOrZero(StagedPath) + (StagedVideoPath is { } video ? SizeOrZero(video) : 0) };

    private static long SizeOrZero(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}

// What's still staged, and the stage folders that couldn't be checked: a NAS
// that's off makes its staged photos look gone, which isn't the same as gone.
public sealed record StagedInventory(List<StagedPhoto> Photos, List<string> UnreachableFolders)
{
    public bool IsVerifiedEmpty => Photos.Count == 0 && UnreachableFolders.Count == 0;
}

// A stage path belongs to the newest run that put a file there: a photo moved back
// and staged again by another cleanup for the same months lands on the same path,
// and the first cleanup mustn't delete it. Built once from every stage run; paths
// are compared as one spelling (full, a mapped drive as its share).
public sealed class StagePathOwners
{
    private readonly Dictionary<string, long> _newestRunOf = new(StringComparer.OrdinalIgnoreCase);

    public StagePathOwners(IEnumerable<(CleanupRun Run, List<RunFile> Files)> stageRuns)
    {
        foreach (var (run, files) in stageRuns.OrderBy(r => r.Run.RanAt).ThenBy(r => r.Run.Id))
        {
            foreach (var file in files)
            {
                if (file.Destination is { } staged)
                    _newestRunOf[FileActions.ComparablePath(staged)] = run.Id;
                if (file.VideoDestination is { } stagedVideo)
                    _newestRunOf[FileActions.ComparablePath(stagedVideo)] = run.Id;
            }
        }
    }

    public bool IsOwnedByAny(string path, IReadOnlySet<long> runIds) =>
        !_newestRunOf.TryGetValue(FileActions.ComparablePath(path), out long runId) || runIds.Contains(runId);
}

public static class StagedPhotos
{
    public static StagedInventory Load(AppStateDatabase database, Guid cleanupId)
    {
        var everyStageRun = LoadEveryStageRun(database);
        return StillStaged(everyStageRun.Where(r => r.Run.CleanupId == cleanupId), new StagePathOwners(everyStageRun));
    }

    // A Staged cleanup whose staged photos have all gone, handled by hand (e.g. deleted
    // in File Explorer) or by a run cut off after its last photo, is finished. Returns it
    // as Done or KeptEverything, or null while any of its photos is still staged or can't
    // be checked.
    public static Cleanup? SettledIfNothingIsLeft(AppStateDatabase database, Cleanup cleanup, StagedInventory inventory) =>
        cleanup.State == CleanupState.Staged && inventory.IsVerifiedEmpty
            ? cleanup with { State = StateOnceEmpty(database, cleanup), StagedCount = 0, LastActivityAt = DateTimeOffset.Now }
            : null;

    // What a cleanup is once its review folder is empty: KeptEverything if it removed
    // nothing and every photo moved there was moved back, else Done. A photo gone some
    // other way (deleted in File Explorer) wasn't kept.
    public static CleanupState StateOnceEmpty(AppStateDatabase database, Cleanup cleanup) =>
        cleanup.RemovedCount == 0 && cleanup.FreedBytes == 0 && WasEveryPhotoMovedBack(database, cleanup.Id)
            ? CleanupState.KeptEverything
            : CleanupState.Done;

    private static bool WasEveryPhotoMovedBack(AppStateDatabase database, Guid cleanupId)
    {
        // Each file still away, by its place in the review folder, with where it's from. A Live
        // Photo's video counts on its own: it can be deleted by hand and only its photo go back.
        var away = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool anyStaged = false;
        foreach (var run in database.LoadRunsNewestFirst().Where(r => r.CleanupId == cleanupId).OrderBy(r => r.RanAt).ThenBy(r => r.Id))
        {
            if (run.Action == CleanupAction.Staged && !run.PhotosRecorded)
                return false;
            foreach (var file in database.LoadRunFiles(run.Id))
            {
                if (run.Action == CleanupAction.Staged)
                {
                    foreach (var (staged, original) in new[] { (file.Destination, file.Path), (file.VideoDestination, file.VideoPath) })
                    {
                        if (staged is null || original is null)
                            continue;
                        away[staged] = original;
                        anyStaged = true;
                    }
                }
                // No destination: the file was already gone, so it didn't go back.
                else if (run.Action == CleanupAction.MovedBack)
                {
                    if (file.Destination is not null)
                        away.Remove(file.Path);
                    if (file.VideoDestination is not null && file.VideoPath is { } video)
                        away.Remove(video);
                }
            }
        }
        // A move back's entry can be removed from History; which files went back is kept.
        var returned = away.Count == 0 ? [] : database.LoadReturnedFiles(cleanupId);
        return anyStaged && away.Values.All(returned.Contains);
    }

    // Settles every Staged cleanup that has nothing left in its stage folders, as Library
    // does each time it opens, away from the UI thread. Returns the cleanups that are now
    // finished. Only their state is saved, and not for one that started a run meanwhile (see
    // AppStateDatabase.SettleStagedCleanup), so newer counts are never overwritten.
    public static List<Cleanup> SettleStagedCleanups(AppStateDatabase database) => SettleStagedCleanups(database, out _);

    // stillStaged: what each cleanup that was Staged still has in its stage folders, so
    // Library's reminder doesn't check every file again.
    public static List<Cleanup> SettleStagedCleanups(AppStateDatabase database, out Dictionary<Guid, StagedInventory> stillStaged)
    {
        stillStaged = [];
        var staged = database.LoadCleanups().Where(c => c.State == CleanupState.Staged).ToList();
        if (staged.Count == 0)
            return [];
        var runs = database.LoadRunsNewestFirst();
        var everyStageRun = LoadEveryStageRun(database, runs);
        var owners = new StagePathOwners(everyStageRun);
        var settled = new List<Cleanup>();
        foreach (var cleanup in staged)
        {
            var inventory = stillStaged[cleanup.Id] = StillStaged(everyStageRun.Where(r => r.Run.CleanupId == cleanup.Id), owners);
            // A run going when the runs were read may not have recorded its photos yet, so
            // its stage folder can look empty; it may also finish before the update below.
            if (runs.Any(r => r.CleanupId == cleanup.Id && r.Status == RunStatus.InProgress))
                continue;
            long lastRunId = runs.Where(r => r.CleanupId == cleanup.Id).Select(r => r.Id).DefaultIfEmpty(0).Max();
            if (SettledIfNothingIsLeft(database, cleanup, inventory) is { } finished
                && database.SettleStagedCleanup(cleanup.Id, finished.State, lastRunId, finished.LastActivityAt))
                settled.Add(finished);
        }
        return settled;
    }

    public static List<(CleanupRun Run, List<RunFile> Files)> LoadEveryStageRun(
        AppStateDatabase database, IEnumerable<CleanupRun>? runsNewestFirst = null) =>
        (runsNewestFirst ?? database.LoadRunsNewestFirst())
            .Where(r => r.Action == CleanupAction.Staged)
            .Select(r => (r, database.LoadRunFiles(r.Id)))
            .ToList();

    // The photos a cleanup's stage runs moved that are still in a stage folder: not
    // yet deleted, moved back, or moved away by hand. A file only counts as gone
    // when the file system says it isn't there; one that can't be checked (no
    // access, a NAS that's off) puts its stage folder among the unreachable ones.
    // owners, built from every stage run, leaves out a path a newer run of
    // another cleanup put a file on.
    public static StagedInventory StillStaged(
        IEnumerable<(CleanupRun Run, List<RunFile> Files)> stageRuns, StagePathOwners? owners = null)
    {
        var runs = stageRuns.ToList();
        var ownRuns = runs.Select(r => r.Run.Id).ToHashSet();
        owners ??= new StagePathOwners(runs);
        bool IsOwn(string path) => owners.IsOwnedByAny(path, ownRuns);
        var unreachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var photos = FromRecordedPhotos(runs.Where(r => r.Run.PhotosRecorded).ToList(), IsOwn, unreachable);

        // Runs saved before photos were recorded one by one: their stage folder is
        // all there is to go by, the original places rebuilt from its folders.
        foreach (var (run, _) in runs.Where(r => !r.Run.PhotosRecorded && r.Run.Status == RunStatus.Complete))
        {
            if (run.Destination is not { } stageFolder)
                continue;
            switch (Check(stageFolder))
            {
                case PathCheck.Present:
                    try
                    {
                        photos.AddRange(FromStageFolder(run.Target, stageFolder).Select(p => p with { StagedAt = run.RanAt }));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        unreachable.Add(stageFolder);
                    }
                    break;
                case PathCheck.Unknown:
                    unreachable.Add(stageFolder);
                    break;
            }
        }

        return new StagedInventory(
            photos
                // The same file found both ways (an old run's folder, a newer run's
                // record) keeps whichever knows its Live Photo video.
                .GroupBy(p => p.StagedPath, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.FirstOrDefault(p => p.StagedVideoPath is not null) ?? g.First())
                .SelectMany(p => OwnParts(p, IsOwn))
                .DistinctBy(p => p.StagedPath, StringComparer.OrdinalIgnoreCase)
                .Select(p => p.WithSizeRead())
                .ToList(),
            unreachable.ToList());
    }

    // A Live Photo whose still another cleanup staged again keeps its video here,
    // on its own, so the video isn't left behind unlisted.
    private static IEnumerable<StagedPhoto> OwnParts(StagedPhoto photo, Func<string, bool> isOwn)
    {
        bool videoIsOwn = photo.StagedVideoPath is { } video && isOwn(video);
        if (isOwn(photo.StagedPath))
            yield return photo.StagedVideoPath is null || videoIsOwn
                ? photo
                : photo with { StagedVideoPath = null, OriginalVideoPath = null };
        else if (videoIsOwn && photo.OriginalVideoPath is { } originalVideo)
            yield return new StagedPhoto(photo.Target, photo.StagedVideoPath!, originalVideo, null, null)
            {
                OriginalStillPath = photo.OriginalPath,
                StagedAt = photo.StagedAt,
            };
    }

    // A photo's outcomes are put together across runs, oldest first: a retry of a
    // Live Photo whose video was staged first records only the photo's move. A photo
    // that came back and was staged again can be in two places; each one still
    // there is listed, the newest with the newest video, any other video on its own.
    private static List<StagedPhoto> FromRecordedPhotos(
        List<(CleanupRun Run, List<RunFile> Files)> runs, Func<string, bool> isOwn, HashSet<string> unreachable)
    {
        var byOriginal = new Dictionary<string, RecordedPhoto>(StringComparer.OrdinalIgnoreCase);
        var stagedAt = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var (run, files) in runs.OrderBy(r => r.Run.RanAt).ThenBy(r => r.Run.Id))
        {
            foreach (var file in files)
            {
                if (!byOriginal.TryGetValue(file.Path, out var photo))
                    byOriginal[file.Path] = photo = new RecordedPhoto(run.Target);
                photo.VideoPath ??= file.VideoPath;
                foreach (var path in (string?[])[file.Destination, file.VideoDestination])
                    if (path is not null)
                        stagedAt[path] = run.RanAt;
                if (file.Destination is { } staged)
                    photo.Stills.Add((staged, run.Destination));
                if (file.VideoDestination is { } stagedVideo)
                    photo.Videos.Add((stagedVideo, run.Destination));
            }
        }

        PathCheck CheckOwn((string Path, string? StageFolder) staged)
        {
            if (!isOwn(staged.Path))
                return PathCheck.Missing;
            var check = Check(staged.Path);
            if (check == PathCheck.Unknown)
                unreachable.Add(staged.StageFolder ?? Path.GetDirectoryName(staged.Path)!);
            return check;
        }

        var photos = new List<StagedPhoto>();
        foreach (var (original, photo) in byOriginal)
        {
            var stills = photo.Stills.DistinctBy(s => s.Path, StringComparer.OrdinalIgnoreCase)
                .Where(s => CheckOwn(s) == PathCheck.Present).Select(s => s.Path).ToList();
            // A video that can't be checked stays with its still: moving back or
            // deleting the pair then fails, instead of acting on the still alone.
            var videos = photo.VideoPath is null ? []
                : photo.Videos.DistinctBy(v => v.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(v => (v.Path, Check: CheckOwn(v)))
                    .Where(v => v.Check != PathCheck.Missing)
                    .ToList();
            var newestVideo = videos.Count > 0 ? videos[^1].Path : null;
            for (int i = 0; i < stills.Count; i++)
            {
                bool withVideo = i == stills.Count - 1 && newestVideo is not null;
                photos.Add(new StagedPhoto(photo.Target, stills[i], original,
                    withVideo ? newestVideo : null, withVideo ? photo.VideoPath : null) { StagedAt = stagedAt[stills[i]] });
            }
            // A video with no still left to go with (the photo failed to stage, or
            // was moved away by hand) goes back or is deleted on its own; one that
            // can't be checked isn't listed, its stage folder is unreachable.
            foreach (var video in (stills.Count > 0 ? videos.SkipLast(1) : videos).Where(v => v.Check == PathCheck.Present))
                photos.Add(new StagedPhoto(photo.Target, video.Path, photo.VideoPath!, null, null)
                {
                    OriginalStillPath = original,
                    StagedAt = stagedAt[video.Path],
                });
        }
        return photos;
    }

    private sealed class RecordedPhoto(TargetSettings target)
    {
        public TargetSettings Target { get; } = target;
        public string? VideoPath { get; set; }
        public List<(string Path, string? StageFolder)> Stills { get; } = [];
        public List<(string Path, string? StageFolder)> Videos { get; } = [];
    }

    // Synology's own folders (@eaDir thumbnails, #recycle, #snapshot) and hidden
    // ones hold no photos a run staged.
    private static List<StagedPhoto> FromStageFolder(TargetSettings target, string stageFolder)
    {
        // Skipped folders aren't even opened: one that denies access mustn't hide the
        // readable photos around it.
        var files = new List<string>();
        var folders = new Stack<string>([stageFolder]);
        while (folders.TryPop(out var folder))
        {
            files.AddRange(Directory.EnumerateFiles(folder).Where(PhotoScanner.IsPhotoOrVideo));
            foreach (var subfolder in Directory.EnumerateDirectories(folder))
                if (Path.GetFileName(subfolder) is not (['@' or '#' or '$' or '.', ..]))
                    folders.Push(subfolder);
        }
        var videoOfStill = PhotoScanner.LivePhotoVideoByStill(files);
        var pairedVideos = videoOfStill.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string OriginalOf(string staged) => Path.Combine(target.FolderPath, Path.GetRelativePath(stageFolder, staged));
        return files
            .Where(f => !pairedVideos.Contains(f))
            .Select(f => videoOfStill.TryGetValue(f, out var video)
                ? new StagedPhoto(target, f, OriginalOf(f), video, OriginalOf(video))
                : new StagedPhoto(target, f, OriginalOf(f), null, null))
            .ToList();
    }

    private enum PathCheck
    {
        Present,
        Missing,
        Unknown,
    }

    // File.Exists and Directory.Exists answer false for a path that can't be read
    // as well as for one that's gone; only "not found" means gone.
    private static PathCheck Check(string path)
    {
        try
        {
            File.GetAttributes(path);
            return PathCheck.Present;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return PathCheck.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return PathCheck.Unknown;
        }
    }
}
