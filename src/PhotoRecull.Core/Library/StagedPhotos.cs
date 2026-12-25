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
// are compared as one spelling (full, a mapped drive as its share). The same path on
// two PCs is two places, unless it's known to be one.
public sealed class StagePathOwners
{
    // By path, then by the PC it's on: "" for this one, and for places every PC shares.
    private readonly Dictionary<string, Dictionary<string, long>> _newestRunOf = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(Guid CleanupId, string PathKey, string Pc), DateTimeOffset> _lastHandledAt = [];

    // laterRuns: those that deleted staged photos or moved them back.
    public StagePathOwners(
        IEnumerable<(CleanupRun Run, List<RunFile> Files)> stageRuns, IEnumerable<(CleanupRun Run, List<RunFile> Files)>? laterRuns = null)
    {
        var stagedOn = new Dictionary<(Guid CleanupId, string PathKey), List<(string Pc, DateTimeOffset StagedAt)>>();
        foreach (var (run, files) in stageRuns.OrderBy(r => r.Run.RanAt).ThenBy(r => r.Run.Id))
        {
            foreach (var file in files)
            {
                foreach (var staged in (string?[])[file.Destination, file.VideoDestination])
                {
                    if (staged is null)
                        continue;
                    var key = FileActions.ComparablePath(staged);
                    if (!_newestRunOf.TryGetValue(key, out var newestOnPc))
                        _newestRunOf[key] = newestOnPc = [];
                    newestOnPc[PcOf(run)] = run.Id;
                    var cleanupsPath = (run.CleanupId, key.ToUpperInvariant());
                    if (!stagedOn.TryGetValue(cleanupsPath, out var stagedBefore))
                        stagedOn[cleanupsPath] = stagedBefore = [];
                    stagedBefore.Add((PcOf(run), run.RanAt));
                }
            }
        }
        foreach (var (run, files) in (laterRuns ?? []).OrderBy(r => r.Run.RanAt))
        {
            foreach (var path in files.Where(f => f.Succeeded).SelectMany(f => (string?[])[f.Path, f.VideoPath]).OfType<string>())
            {
                var key = FileActions.ComparablePath(path).ToUpperInvariant();
                if (!stagedOn.TryGetValue((run.CleanupId, key), out var staged))
                    continue;
                // With files of several PCs at that path, a PC handled its own.
                var pcs = staged.Where(s => s.StagedAt <= run.RanAt).Select(s => s.Pc).Distinct().ToList();
                var ownPc = run.RanOnThisPc ? "" : run.ComputerId;
                if (pcs.Count == 1 || pcs.Contains(ownPc))
                    _lastHandledAt[(run.CleanupId, key, pcs.Count == 1 ? pcs[0] : ownPc)] = run.RanAt;
            }
        }
    }

    // For a file that's there: what only another PC has at that path is another file.
    public bool IsOwnedByAny(string path, IReadOnlySet<long> runIds) =>
        !_newestRunOf.TryGetValue(FileActions.ComparablePath(path), out var newestOnPc)
            || !newestOnPc.TryGetValue("", out long newestHere) || runIds.Contains(newestHere);

    // Whether a run of another cleanup put a file there since, in the same place.
    public bool IsSuperseded(CleanupRun run, string path, IReadOnlySet<long> runIds) =>
        _newestRunOf.TryGetValue(FileActions.ComparablePath(path), out var newestOnPc)
            && newestOnPc.TryGetValue(PcOf(run), out long newest) && !runIds.Contains(newest);

    // Whether another PC than the run's has a file at that path too.
    public bool IsClaimedElsewhere(CleanupRun run, string path) =>
        _newestRunOf.TryGetValue(FileActions.ComparablePath(path), out var newestOnPc) && newestOnPc.Keys.Any(pc => pc != PcOf(run));

    // Whether the app deleted or moved back what the run put there, as part of its cleanup.
    public bool WasHandledAfter(CleanupRun run, string path) =>
        _lastHandledAt.TryGetValue((run.CleanupId, FileActions.ComparablePath(path).ToUpperInvariant(), PcOf(run)), out var handledAt)
            && handledAt >= run.RanAt;

    public static string PcOf(CleanupRun run) => run.IsDestinationKnownHere ? "" : run.ComputerId;
}

public static class StagedPhotos
{
    public static StagedInventory Load(AppStateDatabase database, Guid cleanupId)
    {
        var everyStageRun = LoadEveryStageRun(database);
        return StillStaged(everyStageRun.Where(r => r.Run.CleanupId == cleanupId), LoadOwners(database, everyStageRun));
    }

    // What was done with staged photos later only matters where the files can't tell.
    public static StagePathOwners LoadOwners(AppStateDatabase database, List<(CleanupRun Run, List<RunFile> Files)> everyStageRun) =>
        new(everyStageRun, everyStageRun.TrueForAll(r => r.Run.IsDestinationKnownHere) ? []
            : database.LoadRunsNewestFirst().Where(r => r.Action != CleanupAction.Staged).Select(r => (r, database.LoadRunFiles(r.Id))).ToList());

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
        cleanup.RemovedCount == 0 && cleanup.FreedBytes == 0 && database.WentEveryFileBack(cleanup.Id)
            ? CleanupState.KeptEverything
            : CleanupState.Done;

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
        var owners = LoadOwners(database, everyStageRun);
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
        var photos = FromRecordedPhotos(runs.Where(r => r.Run.PhotosRecorded).ToList(), ownRuns, owners, unreachable);

        // Runs saved before photos were recorded one by one: their stage folder is
        // all there is to go by, the original places rebuilt from its folders.
        foreach (var (run, _) in runs.Where(r => !r.Run.PhotosRecorded && r.Run.Status == RunStatus.Complete))
        {
            if (run.Destination is not { } stageFolder)
                continue;
            switch (CheckOf(run, stageFolder))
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
        List<(CleanupRun Run, List<RunFile> Files)> runs, IReadOnlySet<long> ownRuns, StagePathOwners owners, HashSet<string> unreachable)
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
                    photo.Stills.Add(new(staged, run, file));
                if (file.VideoDestination is { } stagedVideo)
                    photo.Videos.Add(new(stagedVideo, run, file));
            }
        }

        PathCheck CheckOwn(StagedFile staged)
        {
            if (owners.IsSuperseded(staged.Run, staged.Path, ownRuns))
                return PathCheck.Missing;
            var check = staged.Run.IsDestinationKnownHere ? CheckOf(staged.Run, staged.Path)
                // What's at the path, or isn't, can be about the other PC's file.
                : owners.IsClaimedElsewhere(staged.Run, staged.Path)
                    ? owners.WasHandledAfter(staged.Run, staged.Path) ? PathCheck.Missing : PathCheck.Unknown
                : CheckByWhatWasRecorded(staged, owners);
            if (check == PathCheck.Unknown)
                unreachable.Add(staged.Run.Destination ?? Path.GetDirectoryName(staged.Path)!);
            return check;
        }

        var photos = new List<StagedPhoto>();
        foreach (var (original, photo) in byOriginal)
        {
            var presentStills = NewestAtEachPath(photo.Stills).Where(s => CheckOwn(s) == PathCheck.Present).ToList();
            // A video that can't be checked stays with its still: moving back or
            // deleting the pair then fails, instead of acting on the still alone.
            var videos = photo.VideoPath is null ? []
                : NewestAtEachPath(photo.Videos)
                    .Select(v => (v.Path, Check: CheckOwn(v), v.Run.IsDestinationKnownHere))
                    .Where(v => v.Check != PathCheck.Missing)
                    .ToList();
            // At another PC's path, though, what's there can be someone else's file, which
            // moving back or deleting would act on: the pair is left alone.
            if (videos.RemoveAll(v => v.Check == PathCheck.Unknown && !v.IsDestinationKnownHere) > 0)
                presentStills.RemoveAll(s => !s.Run.IsDestinationKnownHere);
            var stills = presentStills.Select(s => s.Path).ToList();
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

    // Oldest first, as given. The same path on two PCs is two places.
    private static IEnumerable<StagedFile> NewestAtEachPath(IEnumerable<StagedFile> staged) =>
        staged.Reverse().DistinctBy(s => (s.Path.ToUpperInvariant(), StagePathOwners.PcOf(s.Run))).Reverse();

    // A still or a video, and the record of the photo it was moved with.
    private sealed record StagedFile(string Path, CleanupRun Run, RunFile Moved);

    private sealed class RecordedPhoto(TargetSettings target)
    {
        public TargetSettings Target { get; } = target;
        public string? VideoPath { get; set; }
        public List<StagedFile> Stills { get; } = [];
        public List<StagedFile> Videos { get; } = [];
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

    // At a path of another PC, another file can have the name, and an empty folder says
    // nothing. The photo's own file is there if the size is the one recorded (a drive moved
    // from that PC, say), and gone if the app is what deleted it or moved it back.
    private static PathCheck CheckByWhatWasRecorded(StagedFile staged, StagePathOwners owners) =>
        Check(staged.Path) switch
        {
            PathCheck.Present when HasRecordedSize(staged.Moved) => PathCheck.Present,
            PathCheck.Missing when owners.WasHandledAfter(staged.Run, staged.Path) => PathCheck.Missing,
            _ => PathCheck.Unknown,
        };

    private static bool HasRecordedSize(RunFile moved)
    {
        try
        {
            return new[] { moved.Destination, moved.VideoDestination }.OfType<string>().Sum(path => new FileInfo(path).Length) == moved.Bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // A folder another PC moved photos to can be missing here without being emptied: only
    // where the folder is there too does a missing photo mean it's gone.
    private static PathCheck CheckOf(CleanupRun run, string path) =>
        !run.IsDestinationKnownHere ? PathCheck.Unknown
        : Check(path) is var check && check == PathCheck.Missing && !run.RanOnThisPc
            && Check(run.Destination ?? Path.GetDirectoryName(path)!) != PathCheck.Present
            ? PathCheck.Unknown
            : check;

    // File.Exists and Directory.Exists answer false for a path that can't be read
    // as well as for one that's gone; only "not found" means gone,
    // and not even that on a drive that isn't connected.
    private static PathCheck Check(string path)
    {
        try
        {
            File.GetAttributes(path);
            return PathCheck.Present;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Directory.Exists(Path.GetPathRoot(Path.GetFullPath(path))) ? PathCheck.Missing : PathCheck.Unknown;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return PathCheck.Unknown;
        }
    }
}
