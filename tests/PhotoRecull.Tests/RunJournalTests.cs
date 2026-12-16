using Microsoft.Data.Sqlite;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Settings;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.Tests;

public class RunJournalTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-journal-").FullName;
    private readonly AppStateDatabase _database;
    private readonly Cleanup _cleanup = new(Guid.NewGuid(), new(2026, 10, 1), new(2026, 10, 31), CleanupState.ReadyToAct,
        PickedCount: 5, PickedAt: DateTimeOffset.UnixEpoch, LastActivityAt: DateTimeOffset.UnixEpoch);
    private static readonly TargetSettings OneDrive = new("OneDrive", @"C:\Camera Roll");

    public RunJournalTests()
    {
        _database = new AppStateDatabase(Path.Combine(_folder, "photorecull.db"));
        _database.SaveCleanup(_cleanup);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private CleanupRun RunOf(CleanupAction action, string? destination = null) =>
        new(_cleanup.Id, new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), action, OneDrive, destination, 0, 0, 0);

    private static RunFile Moved(string name, long bytes) =>
        new($@"C:\Camera Roll\{name}", $@"C:\_staged\{name}", null, null, Succeeded: true, null, bytes);

    [Fact]
    public void ARunInProgress_IsSavedBeforeItsPhotos_AndCompletedWithTheCleanup()
    {
        var run = RunOf(CleanupAction.Staged, @"C:\_staged");
        long id = _database.StartRun(run);
        Assert.Equal(RunStatus.InProgress, Assert.Single(_database.LoadRunsNewestFirst()).Status);
        Assert.True(Assert.Single(_database.LoadCleanups()).HasEverRun);

        _database.RecordRunFile(id, Moved("a.heic", 100));
        _database.RecordRunFile(id, Moved("b.heic", 200));
        _database.CompleteRunsWithCleanup(_cleanup with { State = CleanupState.Staged, StagedCount = 2 },
            [run with { Id = id, SucceededCount = 2 }]);

        var saved = Assert.Single(_database.LoadRunsNewestFirst());
        Assert.Equal((id, RunStatus.Complete, 2), (saved.Id, saved.Status, saved.SucceededCount));
        Assert.True(saved.PhotosRecorded);
        Assert.Equal([Moved("a.heic", 100), Moved("b.heic", 200)], _database.LoadRunFiles(id));
        Assert.Equal(CleanupState.Staged, Assert.Single(_database.LoadCleanups()).State);
    }

    [Fact]
    public void ARunCutOff_IsFinishedAtTheNextStartFromThePhotosItRecorded()
    {
        _database.SaveCleanup(_cleanup with { ToRemoveCount = 4 });
        long staged = _database.StartRun(RunOf(CleanupAction.Staged, @"C:\_staged"));
        _database.RecordRunFile(staged, Moved("a.heic", 100));
        _database.RecordRunFile(staged, new(@"C:\Camera Roll\b.heic", null, null, null, Succeeded: false, "Locked", 0));
        long deleted = _database.StartRun(RunOf(CleanupAction.Deleted));
        _database.RecordRunFile(deleted, new(@"C:\Camera Roll\c.heic", null, null, null, Succeeded: true, null, 3_000));
        // A Live Photo whose video was deleted before its photo failed.
        _database.RecordRunFile(deleted, new(@"C:\Camera Roll\d.heic", null, @"C:\Camera Roll\d.mov", null, Succeeded: false, "Locked", 500));

        Assert.Equal(2, _database.FinishInterruptedRuns());

        var runs = _database.LoadRunsNewestFirst().ToDictionary(r => r.Id);
        Assert.Equal((RunStatus.Interrupted, 1, 1, 0L), (runs[staged].Status, runs[staged].SucceededCount, runs[staged].FailedCount, runs[staged].FreedBytes));
        Assert.Equal((RunStatus.Interrupted, 1, 1, 3_500L), (runs[deleted].Status, runs[deleted].SucceededCount, runs[deleted].FailedCount, runs[deleted].FreedBytes));
        var cleanup = Assert.Single(_database.LoadCleanups());
        Assert.Equal((CleanupState.ReadyToAct, 1, 1, 3_500L, (int?)2),
            (cleanup.State, cleanup.StagedCount, cleanup.RemovedCount, cleanup.FreedBytes, cleanup.ToRemoveCount));
        Assert.Equal(0, _database.FinishInterruptedRuns());
    }

    [Fact]
    public void ADeleteRemembersWhetherItWentToTheRecycleBin()
    {
        _database.StartRun(RunOf(CleanupAction.Deleted) with { WentToRecycleBin = true });
        _database.StartRun(RunOf(CleanupAction.Staged, @"C:\_staged"));

        var wentToRecycleBin = _database.LoadRunsNewestFirst().ToDictionary(r => r.Action, r => r.WentToRecycleBin);
        Assert.Equal(true, wentToRecycleBin[CleanupAction.Deleted]);
        Assert.Null(wentToRecycleBin[CleanupAction.Staged]);
    }

    [Fact]
    public void AMoveBackCutOff_KeepsWhatWentBack_AndDoesntCountItAsRemoved()
    {
        _database.SaveCleanup(_cleanup with { ToRemoveCount = 3 });
        long id = _database.StartRun(RunOf(CleanupAction.MovedBack, @"C:\Camera Roll"));
        _database.RecordRunFile(id, new(@"C:\_staged\a.heic", @"C:\Camera Roll\a.heic", null, null, true, null, 100), keptFor: _cleanup.Id);
        _database.RecordRunFile(id, new(@"C:\_staged\b.heic", null, null, null, false, "Locked", 0), keptFor: _cleanup.Id);
        // A Live Photo's video moved back on its own keeps its still too.
        _database.RecordRunFile(id, new(@"C:\_staged\c.mov", @"C:\Camera Roll\c.mov", null, null, true, null, 50),
            keptFor: _cleanup.Id, alsoKept: @"C:\Camera Roll\c.heic");

        _database.FinishInterruptedRuns();

        Assert.Equal([@"C:\Camera Roll\a.heic", @"C:\Camera Roll\c.heic", @"C:\Camera Roll\c.mov"],
            _database.LoadKeptPhotoPaths(_cleanup.Id).Order());
        var cleanup = Assert.Single(_database.LoadCleanups());
        Assert.Equal((2, (int?)3), (cleanup.KeptByUserCount, cleanup.ToRemoveCount));
    }

    [Fact]
    public void RemovingTheLastHistoryEntry_StillDoesntLetACleanupThatRanBeDiscarded()
    {
        // A Live Photo's video was staged, then its photo failed: no photo counts.
        long id = _database.StartRun(RunOf(CleanupAction.Staged, @"C:\_staged"));
        _database.RecordRunFile(id, new(@"C:\Camera Roll\a.heic", null, @"C:\Camera Roll\a.mov", @"C:\_staged\a.mov", false, "Locked", 300));
        _database.CompleteRunsWithCleanup(_cleanup, [RunOf(CleanupAction.Staged, @"C:\_staged") with { Id = id, FailedCount = 1 }]);

        _database.RemoveRun(id);

        var cleanup = Assert.Single(_database.LoadCleanups());
        Assert.True(cleanup.HasEverRun);
        Assert.False(cleanup.CanBeDiscarded);
        Assert.False(_database.DiscardCleanup(_cleanup.Id));
    }

    [Fact]
    public void RemovingARun_ForgetsItAndItsPhotos_ButNotTheCleanup()
    {
        long id = _database.StartRun(RunOf(CleanupAction.Staged, @"C:\_staged"));
        _database.RecordRunFile(id, Moved("a.heic", 100));

        _database.RemoveRun(id);

        Assert.Empty(_database.LoadRunsNewestFirst());
        Assert.Empty(_database.LoadRunFiles(id));
        Assert.Single(_database.LoadCleanups());
    }

    [Fact]
    public void RemovingADeleteFromHistory_KeepsWhatItFreedForLibrary()
    {
        var delete = RunOf(CleanupAction.Deleted);
        long deleteId = _database.StartRun(delete);
        long stageId = _database.StartRun(RunOf(CleanupAction.Staged, @"C:\_staged"));
        _database.CompleteRunsWithCleanup(_cleanup, [delete with { Id = deleteId, SucceededCount = 3, FreedBytes = 300 }]);

        _database.RemoveRun(deleteId);
        _database.RemoveRun(stageId);

        Assert.Empty(_database.LoadRunsNewestFirst());
        Assert.Equal([new FreedByDelete(_cleanup.Id, delete.RanAt, 3, 300)], _database.LoadFreedByDeletes());
    }

    // Two backups' copies of the same 2 photos: 4 files, 2 photos, counted in the run that
    // completed them, here or once removed from History.
    [Fact]
    public void ADeleteFromTwoBackups_CountsPhotosNotFiles_ForLibrary()
    {
        var first = RunOf(CleanupAction.Deleted);
        var second = RunOf(CleanupAction.Deleted);
        long firstId = _database.StartRun(first);
        long secondId = _database.StartRun(second);
        _database.CompleteRunsWithCleanup(_cleanup,
        [
            first with { Id = firstId, SucceededCount = 2, FreedBytes = 200, PhotosCompleted = 0 },
            second with { Id = secondId, SucceededCount = 2, FreedBytes = 200, PhotosCompleted = 2 },
        ]);
        Assert.Equal(2, _database.LoadFreedByDeletes().Sum(d => d.PhotosRemoved));

        _database.RemoveRun(secondId);

        Assert.Equal(2, _database.LoadFreedByDeletes().Sum(d => d.PhotosRemoved));
        Assert.Equal(400, _database.LoadFreedByDeletes().Sum(d => d.FreedBytes));
    }

    // Photo 0 is on OneDrive and the NAS, photo 1 only on OneDrive. The app stops after
    // OneDrive's two deletes, before the NAS copy: only photo 1 is complete. Deleting the
    // NAS copy later, as its only copy, completes photo 0: two photos in all, not three.
    [Fact]
    public void ACrashBetweenBackups_ThenTheRest_CountsEachPhotoOnce()
    {
        var nas = new TargetSettings("NAS", @"\\nas\photos");
        long oneDriveRun = _database.StartRun(RunOf(CleanupAction.Deleted));
        _database.StartRun(RunOf(CleanupAction.Deleted) with { Target = nas });
        _database.RecordRunFile(oneDriveRun, new(@"C:\Camera Roll\a.heic", null, null, null, true, null, 100) { Photo = new ActPhoto(0, 2) });
        _database.RecordRunFile(oneDriveRun, new(@"C:\Camera Roll\b.heic", null, null, null, true, null, 100) { Photo = new ActPhoto(1, 1) });

        _database.FinishInterruptedRuns();
        Assert.Equal(1, _database.LoadFreedByDeletes().Sum(d => d.PhotosRemoved));
        Assert.Equal(1, Assert.Single(_database.LoadCleanups()).RemovedCount);

        var later = RunOf(CleanupAction.Deleted) with { RanAt = new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero), Target = nas };
        long laterRun = _database.StartRun(later);
        _database.CompleteRunsWithCleanup(_cleanup, [later with { Id = laterRun, SucceededCount = 1, FreedBytes = 100, PhotosCompleted = 1 }]);
        Assert.Equal(2, _database.LoadFreedByDeletes().Sum(d => d.PhotosRemoved));
    }

    // a.heic is on both backups and only its OneDrive copy went: it's still to remove.
    [Fact]
    public void ACrashAfterOneOfTwoCopies_LeavesThatPhotoToRemove()
    {
        _database.SaveCleanup(_cleanup with { State = CleanupState.ReadyToAct, ToRemoveCount = 2 });
        long oneDriveRun = _database.StartRun(RunOf(CleanupAction.Deleted));
        _database.RecordRunFile(oneDriveRun, new(@"C:\Camera Roll\a.heic", null, null, null, true, null, 100) { Photo = new ActPhoto(0, 2) });
        _database.RecordRunFile(oneDriveRun, new(@"C:\Camera Roll\b.heic", null, null, null, true, null, 100) { Photo = new ActPhoto(1, 1) });

        _database.FinishInterruptedRuns();

        Assert.Equal(1, Assert.Single(_database.LoadCleanups()).ToRemoveCount);
    }

    [Fact]
    public void APhotoCounts_InTheRunThatCompletedItsLastCopy_AndNotWhileACopyIsLeft()
    {
        var perRun = PhotosCompleted.PerRun(
        [
            (1, new ActPhoto(0, 2), true), (1, new ActPhoto(1, 2), true), (1, new ActPhoto(2, 1), true),
            (2, new ActPhoto(0, 2), true), (2, new ActPhoto(1, 2), false),
        ]);
        Assert.Equal(new Dictionary<long, int> { [1] = 1, [2] = 1 }, perRun);
        Assert.Null(PhotosCompleted.PerRun([(1, null, true)]));
    }

    // As when deleting from the review folder, where each backup's copy is listed on its own.
    [Fact]
    public void CopiesOnTwoBackups_AreNumberedAsOnePhoto()
    {
        var nas = new TargetSettings("NAS", @"\\nas\photos");
        var oneDrive = new TargetSettings("OneDrive", @"C:\Camera Roll");
        var taken = new DateTimeOffset(2026, 10, 29, 12, 0, 0, 208, TimeSpan.Zero);
        static PhotoFile Photo(string path, DateTimeOffset? at) => new(path, Path.GetFileName(path), at, IsIphone: true, TimestampSource: null);

        var photoOfPath = PhotosCompleted.NumberCopies(
        [
            (oneDrive, Photo(@"C:\staged\a.heic", taken)),
            (oneDrive, Photo(@"C:\staged\b.heic", taken.AddMinutes(1))),
            (nas, Photo(@"\\nas\staged\a.heic", taken)),
            (nas, Photo(@"\\nas\staged\unread.heic", null)),
        ]);

        Assert.Equal(photoOfPath[@"C:\staged\a.heic"], photoOfPath[@"\\nas\staged\a.heic"]);
        Assert.Equal([2, 1, 2, 1], new[] { @"C:\staged\a.heic", @"C:\staged\b.heic", @"\\nas\staged\a.heic", @"\\nas\staged\unread.heic" }.Select(p => photoOfPath[p].Copies));
        Assert.Equal(3, photoOfPath.Values.Select(p => p.Number).Distinct().Count());
    }
}
