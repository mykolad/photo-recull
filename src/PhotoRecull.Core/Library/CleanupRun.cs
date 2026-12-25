using PhotoRecull.Core.Settings;

namespace PhotoRecull.Core.Library;

public enum CleanupAction
{
    Staged,
    Deleted,
    // Staged photos moved back to where they were: the user decided to keep them.
    MovedBack,
}

public enum RunStatus
{
    Complete,
    // Saved before the first file is touched, so a crash or power loss leaves a
    // record of the run and of each photo done so far.
    InProgress,
    // Found in progress at the next start, and finished from its recorded photos.
    Interrupted,
}

// One stage or delete of a cleanup's candidates on one target.
public record CleanupRun(
    Guid CleanupId,
    DateTimeOffset RanAt,
    CleanupAction Action,
    TargetSettings Target,
    string? Destination,
    int SucceededCount,
    int FailedCount,
    long FreedBytes)
{
    public long Id { get; init; }
    public RunStatus Status { get; init; } = RunStatus.Complete;

    // False for runs saved before each photo was recorded: their photos aren't
    // in the run log.
    public bool PhotosRecorded { get; init; }

    // Whether a delete went to the Windows Recycle Bin; null when not recorded.
    public bool? WentToRecycleBin { get; init; }

    // False for a run in a library restored from another PC: its folders may not be on this one.
    public bool RanOnThisPc { get; init; } = true;

    public string ComputerId { get; init; } = "";

    // False when the destination is a path of another PC that could be something else here.
    public bool IsDestinationKnownHere { get; init; } = true;

    // Photos, not files: see PhotosCompleted. Null when not counted (older runs, the
    // review folder's), where SucceededCount stands in.
    public int? PhotosCompleted { get; init; }
}

// A file ever put in a cleanup's review folder, by its path there. ComputerId: the PC it's on,
// empty in a place every PC shares. IsGone: moved back or deleted since.
public sealed record ReviewFolderFile(Guid CleanupId, string Path, string ComputerId, bool IsGone);

// One photo of a run: where it was, where it went (for a stage), and how it went.
// A Live Photo's video goes with it; Bytes counts what actually moved or was
// deleted, so a video that went before its photo failed counts too.
public sealed record RunFile(
    string Path,
    string? Destination,
    string? VideoPath,
    string? VideoDestination,
    bool Succeeded,
    string? FailureReason,
    long Bytes)
{
    // The video's part of Bytes, once it moved or was deleted: it goes first, so its photo
    // can still have failed. Null when it didn't go, and in runs from before it was recorded.
    public long? VideoBytes { get; init; }

    // Which photo of the act this file is a copy of; null when not recorded.
    public ActPhoto? Photo { get; init; }
}
