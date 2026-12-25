using Microsoft.Data.Sqlite;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Settings;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.Tests;

public class SettleStagedCleanupsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-settle-").FullName;
    private readonly AppStateDatabase _database;

    public SettleStagedCleanupsTests()
    {
        _database = new AppStateDatabase(Path.Combine(_folder, "photorecull.db"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private string Target => Path.Combine(_folder, "Camera Roll");

    // A Staged cleanup whose one stage run moved a photo to stagedPath.
    private Cleanup StagedCleanup(string stageFolder, string stagedPath)
    {
        var cleanup = new Cleanup(Guid.NewGuid(), new(2026, 10, 1), new(2026, 10, 31), CleanupState.ReadyToAct,
            PickedCount: 5, PickedAt: DateTimeOffset.UnixEpoch, LastActivityAt: DateTimeOffset.UnixEpoch);
        _database.SaveCleanup(cleanup);
        var run = new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch, CleanupAction.Staged, new TargetSettings("OneDrive", Target),
            stageFolder, 0, 0, 0);
        long id = _database.StartRun(run);
        _database.RecordRunFile(id, new RunFile(Path.Combine(Target, "IMG_1.HEIC"), stagedPath, null, null, Succeeded: true, null, 10));
        var staged = cleanup with { State = CleanupState.Staged, StagedCount = 1 };
        _database.CompleteRunsWithCleanup(staged, [run with { Id = id, SucceededCount = 1 }]);
        return staged;
    }

    private static string StagedFile(string stageFolder)
    {
        Directory.CreateDirectory(stageFolder);
        var path = Path.Combine(stageFolder, "IMG_1.HEIC");
        File.WriteAllText(path, "photo");
        return path;
    }

    private CleanupState StateOf(Cleanup cleanup) => _database.LoadCleanups().Single(c => c.Id == cleanup.Id).State;

    [Fact]
    public void AStagedCleanupWhosePhotosWereDeletedByHand_IsDone()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));
        Directory.Delete(stageFolder, recursive: true);

        var settled = StagedPhotos.SettleStagedCleanups(_database);

        Assert.Equal(cleanup.Id, Assert.Single(settled).Id);
        var saved = _database.LoadCleanups().Single(c => c.Id == cleanup.Id);
        Assert.Equal((CleanupState.Done, 0), (saved.State, saved.StagedCount));
    }

    private void MoveBackAll(Cleanup cleanup, int day = 1, Action? beforeMoving = null)
    {
        var photos = StagedPhotos.Load(_database, cleanup.Id).Photos;
        beforeMoving?.Invoke();
        Directory.CreateDirectory(Target);
        var run = new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch.AddDays(day), CleanupAction.MovedBack, new TargetSettings("OneDrive", Target),
            Target, 0, 0, 0);
        long id = _database.StartRun(run);
        FileActions.MoveBack(photos, file => _database.RecordRunFile(id, file, keptFor: cleanup.Id,
            alsoKept: photos.First(p => p.StagedPath == file.Path).OriginalStillPath));
    }

    // As after a crash that cut off Move all back once its last photo was back.
    [Fact]
    public void AStagedCleanupWhosePhotosAllWentBack_KeptEverything()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));
        MoveBackAll(cleanup);
        _database.FinishInterruptedRuns();

        Assert.Equal(CleanupState.KeptEverything, Assert.Single(StagedPhotos.SettleStagedCleanups(_database)).State);
        Assert.Equal(CleanupState.KeptEverything, StateOf(cleanup));
    }

    [Fact]
    public void AMoveBackRemovedFromHistory_StillCountsAsKept()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));
        MoveBackAll(cleanup);
        _database.FinishInterruptedRuns();
        _database.RemoveRun(_database.LoadRunsNewestFirst().First(r => r.Action == CleanupAction.MovedBack).Id);

        Assert.Equal(CleanupState.KeptEverything, StagedPhotos.StateOnceEmpty(_database, cleanup));
    }

    private Cleanup StagedLivePhoto(string stageFolder)
    {
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));
        _database.RemoveRun(Assert.Single(_database.LoadRunsNewestFirst()).Id);
        StageLivePhoto(cleanup, stageFolder, day: 0);
        return cleanup;
    }

    private void StageLivePhoto(Cleanup cleanup, string stageFolder, int day)
    {
        var video = Path.Combine(stageFolder, "IMG_1.MOV");
        File.WriteAllText(video, "video");
        var run = new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch.AddDays(day), CleanupAction.Staged, new TargetSettings("OneDrive", Target), stageFolder, 0, 0, 0);
        long id = _database.StartRun(run);
        _database.RecordRunFile(id, new RunFile(Path.Combine(Target, "IMG_1.HEIC"), StagedFile(stageFolder),
            Path.Combine(Target, "IMG_1.MOV"), video, Succeeded: true, null, 10));
    }

    private void RemoveMoveBacksFromHistory()
    {
        _database.FinishInterruptedRuns();
        foreach (var run in _database.LoadRunsNewestFirst().Where(r => r.Action == CleanupAction.MovedBack))
            _database.RemoveRun(run.Id);
    }

    [Fact]
    public void ALivePhotoThatWentBackWhole_KeptEverything_AlsoOnceRemovedFromHistory()
    {
        var cleanup = StagedLivePhoto(Path.Combine(_folder, "_staged"));
        MoveBackAll(cleanup);
        Assert.Equal(CleanupState.KeptEverything, StagedPhotos.StateOnceEmpty(_database, cleanup));

        RemoveMoveBacksFromHistory();

        Assert.Equal(CleanupState.KeptEverything, StagedPhotos.StateOnceEmpty(_database, cleanup));
    }

    // Either file, before the review folder is opened or while it's shown.
    [Theory]
    [InlineData("IMG_1.MOV", false)]
    [InlineData("IMG_1.MOV", true)]
    [InlineData("IMG_1.HEIC", false)]
    public void ALivePhotoWithOneFileDeletedByHand_IsDone_ThoughTheOtherWentBack(string deleted, bool whileShown)
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedLivePhoto(stageFolder);
        void Delete() => File.Delete(Path.Combine(stageFolder, deleted));
        if (!whileShown)
            Delete();
        MoveBackAll(cleanup, beforeMoving: whileShown ? Delete : null);

        Assert.Empty(StagedPhotos.Load(_database, cleanup.Id).Photos);
        Assert.Equal(CleanupState.Done, StagedPhotos.StateOnceEmpty(_database, cleanup));
        RemoveMoveBacksFromHistory();
        Assert.Equal(CleanupState.Done, StagedPhotos.StateOnceEmpty(_database, cleanup));
    }

    // Back whole once, then moved to the review folder again, where its video is deleted.
    [Fact]
    public void ALivePhotoStagedAgain_WhoseVideoWasThenDeletedByHand_IsDone()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedLivePhoto(stageFolder);
        MoveBackAll(cleanup);
        File.Delete(Path.Combine(Target, "IMG_1.HEIC"));
        File.Delete(Path.Combine(Target, "IMG_1.MOV"));
        StageLivePhoto(cleanup, stageFolder, day: 2);
        File.Delete(Path.Combine(stageFolder, "IMG_1.MOV"));
        MoveBackAll(cleanup, day: 3);

        Assert.Equal(CleanupState.Done, StagedPhotos.StateOnceEmpty(_database, cleanup));
    }

    // Two moves to the review folder; the first one's photo is deleted there by hand and its
    // History entry removed, then the second one's goes back.
    [Fact]
    public void APhotoDeletedByHand_IsStillKnown_OnceItsMoveIsRemovedFromHistory()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var first = StagedFile(stageFolder);
        var cleanup = StagedCleanup(stageFolder, first);
        File.Delete(first);
        _database.RemoveRun(Assert.Single(_database.LoadRunsNewestFirst()).Id);
        var second = Path.Combine(stageFolder, "IMG_2.HEIC");
        File.WriteAllText(second, "photo");
        long id = _database.StartRun(new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch.AddDays(1), CleanupAction.Staged,
            new TargetSettings("OneDrive", Target), stageFolder, 0, 0, 0));
        _database.RecordRunFile(id, new RunFile(Path.Combine(Target, "IMG_2.HEIC"), second, null, null, Succeeded: true, null, 10));
        MoveBackAll(cleanup, day: 2);

        Assert.Equal(CleanupState.Done, StagedPhotos.StateOnceEmpty(_database, cleanup));
    }

    // Moved back, or moved back and then to the review folder again, by the version before
    // the review folder's files were listed on their own.
    [Theory]
    [InlineData(false, CleanupState.KeptEverything)]
    [InlineData(true, CleanupState.Done)]
    public void WhatAnEarlierVersionMovedBack_IsKnownAfterUpgrading(bool stagedAgain, CleanupState expected)
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedLivePhoto(stageFolder);
        MoveBackAll(cleanup);
        if (stagedAgain)
            StageLivePhoto(cleanup, stageFolder, day: 2);
        using (var connection = new SqliteConnection($"Data Source={_database.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DROP TABLE review_folder_files;
                ALTER TABLE cleanups DROP COLUMN takeout_paths;
                ALTER TABLE cleanups DROP COLUMN cameras;
                ALTER TABLE cleanups DROP COLUMN last_day_in_export;
                ALTER TABLE cleanups DROP COLUMN media;
                ALTER TABLE runs DROP COLUMN computer_id;
                ALTER TABLE run_files DROP COLUMN video_bytes;
                PRAGMA user_version = 14;
                """;
            command.ExecuteNonQuery();
        }

        var upgraded = new AppStateDatabase(_database.DatabasePath);
        upgraded.FinishInterruptedRuns();
        foreach (var run in upgraded.LoadRunsNewestFirst())
            upgraded.RemoveRun(run.Id);

        Assert.Equal(expected, StagedPhotos.StateOnceEmpty(upgraded, cleanup));
    }

    [Fact]
    public void ACleanupThatAlsoDeletedPhotos_IsDoneOnceTheRestWentBack()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));
        MoveBackAll(cleanup);

        Assert.Equal(CleanupState.Done, StagedPhotos.StateOnceEmpty(_database, cleanup with { RemovedCount = 1 }));
        Assert.Equal(CleanupState.Done, StagedPhotos.StateOnceEmpty(_database, cleanup with { FreedBytes = 10 }));
    }

    // Back once, then moved to the review folder again and deleted there by hand.
    [Fact]
    public void APhotoStagedAgainAfterItWentBack_AndDeletedByHand_IsDone()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var stagedPath = StagedFile(stageFolder);
        var cleanup = StagedCleanup(stageFolder, stagedPath);
        MoveBackAll(cleanup);
        var original = Path.Combine(Target, "IMG_1.HEIC");
        _database.SetPhotoKept(cleanup.Id, original, isKept: false);
        long id = _database.StartRun(new CleanupRun(cleanup.Id, DateTimeOffset.UnixEpoch.AddDays(2), CleanupAction.Staged,
            new TargetSettings("OneDrive", Target), stageFolder, 0, 0, 0));
        _database.RecordRunFile(id, new RunFile(original, stagedPath, null, null, Succeeded: true, null, 10));

        Assert.Equal(CleanupState.Done, StagedPhotos.StateOnceEmpty(_database, cleanup));
    }

    [Fact]
    public void AStagedPhoto_KnowsWhenItWasMoved()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));

        Assert.Equal(DateTimeOffset.UnixEpoch, Assert.Single(StagedPhotos.Load(_database, cleanup.Id).Photos).StagedAt);
    }

    [Fact]
    public void Settling_ChangesOnlyTheState_KeepingWhatEarlierRunsRemovedAndFreed()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));
        _database.SaveCleanup(cleanup with { RemovedCount = 3, FreedBytes = 4_000_000, KeptByUserCount = 1 });
        Directory.Delete(stageFolder, recursive: true);

        StagedPhotos.SettleStagedCleanups(_database);

        var saved = _database.LoadCleanups().Single(c => c.Id == cleanup.Id);
        Assert.Equal((CleanupState.Done, 3, 4_000_000L, 1), (saved.State, saved.RemovedCount, saved.FreedBytes, saved.KeptByUserCount));
    }

    [Fact]
    public void ACleanupThatStartedARunSinceItWasChecked_IsLeftAsItIs()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));
        long checkedUpTo = _database.LoadRunsNewestFirst().Max(r => r.Id);
        // Review staged starts moving the photos back while Library's check is running.
        _database.StartRun(new CleanupRun(cleanup.Id, DateTimeOffset.Now, CleanupAction.MovedBack,
            new TargetSettings("OneDrive", Target), Target, 0, 0, 0));

        Assert.False(_database.SettleStagedCleanup(cleanup.Id, CleanupState.Done, checkedUpTo, DateTimeOffset.Now));
        Assert.Equal(CleanupState.Staged, StateOf(cleanup));
    }

    [Fact]
    public void ACleanupWithARunStillGoing_IsLeftAsItIs()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));
        Directory.Delete(stageFolder, recursive: true);
        // Staging again, before its first photo is recorded: its stage folder looks empty.
        _database.StartRun(new CleanupRun(cleanup.Id, DateTimeOffset.Now, CleanupAction.Staged,
            new TargetSettings("OneDrive", Target), stageFolder, 0, 0, 0));

        Assert.Empty(StagedPhotos.SettleStagedCleanups(_database));
        Assert.Equal(CleanupState.Staged, StateOf(cleanup));
    }

    [Fact]
    public void AStagedCleanupWithAPhotoStillStaged_StaysStaged()
    {
        var stageFolder = Path.Combine(_folder, "_staged");
        var cleanup = StagedCleanup(stageFolder, StagedFile(stageFolder));

        Assert.Empty(StagedPhotos.SettleStagedCleanups(_database));
        Assert.Equal(CleanupState.Staged, StateOf(cleanup));
    }

    [Fact]
    public void AStagedCleanupWhoseStageFolderCantBeReached_StaysStaged()
    {
        var stageFolder = @"\\nowhere-photorecull-test\share\_staged";
        var cleanup = StagedCleanup(stageFolder, Path.Combine(stageFolder, "IMG_1.HEIC"));

        Assert.Empty(StagedPhotos.SettleStagedCleanups(_database));
        Assert.Equal(CleanupState.Staged, StateOf(cleanup));
    }
}
