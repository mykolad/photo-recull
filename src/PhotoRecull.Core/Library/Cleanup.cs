using PhotoRecull.Core.Settings;

namespace PhotoRecull.Core.Library;

public enum CleanupState
{
    Picked,
    ReadyToAct,
    Staged,
    Done,
    // Every photo moved to the review folder was moved back: nothing was removed.
    KeptEverything,
}

public record Cleanup(
    Guid Id,
    DateOnly From,
    DateOnly To,
    CleanupState State,
    int PickedCount,
    DateTimeOffset PickedAt,
    DateTimeOffset LastActivityAt)
{
    public List<TargetSettings>? Targets { get; init; }

    // The Google Takeout .zip files or folder the pick was read from; null when it was
    // picked in Google's Photos Picker (or saved before this was).
    public IReadOnlyList<string>? TakeoutPaths { get; init; }

    // Whose photos Review shows and removes.
    public PhotoFilter Cameras { get; init; } = PhotoFilter.Phones;

    // Whether those are photos, videos or both.
    public MediaFilter Media { get; init; }
    public DateOnly? EarliestPickedDay { get; init; }
    public DateOnly? LatestPickedDay { get; init; }

    // Of a Google Takeout pick: photos taken after it aren't in the export, kept or not.
    public DateOnly? LastDayInExport { get; init; }

    // Photos of later days have nothing to match, or may not be in the export.
    public DateOnly? LastComparableDay => LastDayInExport < LatestPickedDay ? LastDayInExport : LatestPickedDay;
    public int? ToRemoveCount { get; init; }

    // What removing them frees, every copy on every backup; unknown once a run has
    // left some of them behind.
    public long? ToRemoveBytes { get; init; }
    public int KeptByUserCount { get; init; }
    public int StagedCount { get; init; }
    public int RemovedCount { get; init; }
    public long FreedBytes { get; init; }

    // Whether a stage or delete ever started for it. Saved on the cleanup when a
    // run starts, so it outlasts the run's History entry being removed.
    public bool HasEverRun { get; init; }

    // When its first stage or delete started, saved with HasEverRun and never changed
    // after. Null if it never ran, or ran before this was saved and History no longer
    // has its runs.
    public DateTimeOffset? FirstRunAt { get; init; }

    // Only a cleanup that has never staged or deleted: once a run has started,
    // files may have moved even if no photo completed (a Live Photo's video
    // went, then its photo failed), there's no going back to before, and History
    // keeps what happened.
    public bool CanBeDiscarded => State is CleanupState.Picked or CleanupState.ReadyToAct
        && StagedCount == 0 && RemovedCount == 0 && !HasEverRun;
}
