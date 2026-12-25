using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.Tests;

public class StagedPhotosTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("photorecull-staged-").FullName;
    private string Target => Path.Combine(_root, "Camera Roll");
    private string Stage => Path.Combine(_root, "_staged");
    private TargetSettings OneDrive => new("OneDrive", Target);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string FileAt(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Path.GetFileName(path));
        return path;
    }

    private string InTarget(string name) => Path.Combine(Target, @"2026\10", name);
    private string InStage(string name) => Path.Combine(Stage, @"2026\10", name);

    // A run whose photos were recorded one by one, as runs are now.
    private CleanupRun RecordedStageRun(int minute = 0) =>
        new(Guid.NewGuid(), DateTimeOffset.UnixEpoch.AddMinutes(minute), CleanupAction.Staged, OneDrive, Stage, 0, 0, 0)
        {
            PhotosRecorded = true,
        };

    [Fact]
    public void StillStaged_ListsTheRecordedPhotosThatAreStillInTheStageFolder()
    {
        var stillThere = FileAt(InStage("IMG_1.HEIC"));
        var itsVideo = FileAt(InStage("IMG_1.MOV"));
        RunFile[] files =
        [
            new(InTarget("IMG_1.HEIC"), stillThere, InTarget("IMG_1.MOV"), itsVideo, true, null, 10),
            new(InTarget("IMG_2.HEIC"), InStage("IMG_2.HEIC"), null, null, true, null, 10),
            new(InTarget("IMG_3.HEIC"), null, null, null, false, "Locked", 0),
        ];

        var inventory = StagedPhotos.StillStaged([(RecordedStageRun(), files.ToList())]);

        var staged = Assert.Single(inventory.Photos);
        Assert.Equal((stillThere, InTarget("IMG_1.HEIC")), (staged.StagedPath, staged.OriginalPath));
        Assert.Equal((itsVideo, InTarget("IMG_1.MOV")), (staged.StagedVideoPath, staged.OriginalVideoPath));
        Assert.Equal(new FileInfo(stillThere).Length + new FileInfo(itsVideo).Length, staged.SizeBytes);
        Assert.Empty(inventory.UnreachableFolders);
    }

    [Fact]
    public void StillStaged_PutsALivePhotoBackTogether_AfterARetryStagedItsPhoto()
    {
        var video = FileAt(InStage("IMG_1.MOV"));
        var still = FileAt(InStage("IMG_1.HEIC"));
        var videoFirst = new RunFile(InTarget("IMG_1.HEIC"), null, InTarget("IMG_1.MOV"), video, false, "Locked", 5);
        var stillOnRetry = new RunFile(InTarget("IMG_1.HEIC"), still, InTarget("IMG_1.MOV"), null, true, null, 10);

        var photo = Assert.Single(StagedPhotos.StillStaged(
            [(RecordedStageRun(0), [videoFirst]), (RecordedStageRun(1), [stillOnRetry])]).Photos);

        Assert.Equal((still, video), (photo.StagedPath, photo.StagedVideoPath));
    }

    [Fact]
    public void StillStaged_KeepsAStagedVideoWhosePhotoWasMovedAwayByHand()
    {
        var video = FileAt(InStage("IMG_1.MOV"));
        var file = new RunFile(InTarget("IMG_1.HEIC"), InStage("IMG_1.HEIC"), InTarget("IMG_1.MOV"), video, true, null, 10);

        var photo = Assert.Single(StagedPhotos.StillStaged([(RecordedStageRun(), [file])]).Photos);

        Assert.Equal((video, InTarget("IMG_1.MOV"), (string?)null), (photo.StagedPath, photo.OriginalPath, photo.StagedVideoPath));
        Assert.Equal(InTarget("IMG_1.HEIC"), photo.OriginalStillPath);
    }

    [Fact]
    public void StillStaged_CantSayNothingIsLeft_WhenAStageFolderCantBeReached()
    {
        var unreachable = RecordedStageRun() with { Destination = @"\\nowhere-photorecull-test\share\_staged" };
        var file = new RunFile(InTarget("IMG_1.HEIC"), @"\\nowhere-photorecull-test\share\_staged\IMG_1.HEIC", null, null, true, null, 10);

        var inventory = StagedPhotos.StillStaged([(unreachable, [file])]);

        Assert.Empty(inventory.Photos);
        Assert.Equal([@"\\nowhere-photorecull-test\share\_staged"], inventory.UnreachableFolders);
        Assert.False(inventory.IsVerifiedEmpty);
    }

    [Fact]
    public void StillStaged_ForAStageFolderRemovedByHand_IsVerifiedEmpty()
    {
        var file = new RunFile(InTarget("IMG_1.HEIC"), InStage("IMG_1.HEIC"), null, null, true, null, 10);

        Assert.True(StagedPhotos.StillStaged([(RecordedStageRun(), [file])]).IsVerifiedEmpty);
    }

    [Fact]
    public void StillStaged_ForARunFromBeforePhotosWereRecorded_ReadsItsStageFolder_PairingLivePhotos()
    {
        var still = InStage("IMG_1776.JPG");
        Directory.CreateDirectory(Path.GetDirectoryName(still)!);
        ExifTestFile.WriteIphoneJpeg(still, "2026:10:11 10:33:33", "+03:00", "9B8F06F7-52F8-4238-BCC4-148AA5EE3FF8");
        var video = InStage("IMG_1776.MOV");
        QuickTimeTestFile.Write(video, new DateTime(2026, 10, 11, 7, 33, 35),
            ("com.apple.quicktime.content.identifier", "9B8F06F7-52F8-4238-BCC4-148AA5EE3FF8"));
        FileAt(Path.Combine(Stage, "notes.txt"));
        var legacyRun = RecordedStageRun() with { PhotosRecorded = false };

        var photo = Assert.Single(StagedPhotos.StillStaged([(legacyRun, [])]).Photos);

        Assert.Equal((still, InTarget("IMG_1776.JPG")), (photo.StagedPath, photo.OriginalPath));
        Assert.Equal((video, InTarget("IMG_1776.MOV")), (photo.StagedVideoPath, photo.OriginalVideoPath));
    }

    [Fact]
    public void StillStaged_ListsBothCopies_OfAPhotoStagedAgainAfterItCameBack()
    {
        var first = FileAt(Path.Combine(_root, "_staged_earlier", "IMG_1.HEIC"));
        var second = FileAt(InStage("IMG_1.HEIC"));

        var photos = StagedPhotos.StillStaged(
        [
            (RecordedStageRun(0) with { Destination = Path.Combine(_root, "_staged_earlier") },
                [new RunFile(InTarget("IMG_1.HEIC"), first, null, null, true, null, 10)]),
            (RecordedStageRun(1), [new RunFile(InTarget("IMG_1.HEIC"), second, null, null, true, null, 10)]),
        ]).Photos;

        Assert.Equal([first, second], photos.Select(p => p.StagedPath));
    }

    [Fact]
    public void StillStaged_ForARunFromBeforePhotosWereRecorded_SkipsSynologysOwnFolders()
    {
        var photo = FileAt(InStage("IMG_1.HEIC"));
        FileAt(Path.Combine(Stage, @"2026\10\@eaDir\IMG_1.HEIC\SYNOPHOTO_THUMB_XL.jpg"));
        FileAt(Path.Combine(Stage, @"#recycle\IMG_0.HEIC"));
        var legacyRun = RecordedStageRun() with { PhotosRecorded = false };

        Assert.Equal([photo], StagedPhotos.StillStaged([(legacyRun, [])]).Photos.Select(p => p.StagedPath));
    }

    [Fact]
    public void StillStaged_ForARunInterruptedBeforeItsFirstPhoto_DoesntReadItsStageFolder()
    {
        FileAt(InStage("OTHER_CLEANUP.HEIC"));
        var interrupted = RecordedStageRun() with { Status = RunStatus.Interrupted };

        Assert.Empty(StagedPhotos.StillStaged([(interrupted, [])]).Photos);
    }

    [Fact]
    public void MoveBack_PutsAPhotoAndItsVideoWhereTheyWere_AndNeverOverwrites()
    {
        var photo = new StagedPhoto(OneDrive,
            FileAt(InStage("IMG_1.HEIC")), InTarget("IMG_1.HEIC"),
            FileAt(InStage("IMG_1.MOV")), InTarget("IMG_1.MOV"));
        var taken = new StagedPhoto(OneDrive, FileAt(InStage("IMG_2.HEIC")), FileAt(InTarget("IMG_2.HEIC")), null, null);
        var recorded = new List<RunFile>();

        var result = FileActions.MoveBack([photo, taken], recorded.Add);

        Assert.Equal(1, result.SucceededCount);
        Assert.True(File.Exists(photo.OriginalPath));
        Assert.True(File.Exists(photo.OriginalVideoPath));
        Assert.False(File.Exists(photo.StagedPath));
        Assert.Equal("A file with this name is already back in its place", Assert.Single(result.Failures).Reason);
        Assert.True(File.Exists(taken.StagedPath));
        Assert.Equal([photo.OriginalPath, null], recorded.Select(r => r.Destination));
    }

    [Fact]
    public void MoveBack_ALivePhotoWhosePhotoFails_TakesItsVideoBackToTheStageFolder()
    {
        var photo = new StagedPhoto(OneDrive,
            FileAt(InStage("IMG_1.HEIC")), InTarget("IMG_1.HEIC"),
            FileAt(InStage("IMG_1.MOV")), InTarget("IMG_1.MOV"));
        var recorded = new List<RunFile>();

        FileActionResult result;
        using (File.Open(photo.StagedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            result = FileActions.MoveBack([photo], recorded.Add);

        Assert.Equal("Locked: another app or OneDrive sync is using it", Assert.Single(result.Failures).Reason);
        Assert.True(File.Exists(photo.StagedVideoPath));
        Assert.False(File.Exists(photo.OriginalVideoPath));
        var file = Assert.Single(recorded);
        Assert.Equal((null, null, 0L), (file.Destination, file.VideoDestination, file.Bytes));
    }

    [Fact]
    public void StillStaged_LeavesAPathStagedAgainByAnotherCleanup_ToThatCleanup()
    {
        // Cleanup A staged IMG_1 and moved it back; cleanup B, for the same months,
        // staged it again to the same path.
        var staged = FileAt(InStage("IMG_1.HEIC"));
        var older = RecordedStageRun(0) with { Id = 1 };
        var newer = RecordedStageRun(1) with { Id = 2 };
        var olderFile = new RunFile(InTarget("IMG_1.HEIC"), staged, null, null, true, null, 10);
        // The same path, spelled another way (a stage folder setting typed differently).
        var newerFile = olderFile with { Destination = Path.Combine(Stage, @"2026\.\10", "IMG_1.HEIC") };
        var owners = new StagePathOwners([(older, [olderFile]), (newer, [newerFile])]);

        Assert.True(StagedPhotos.StillStaged([(older, [olderFile])], owners).IsVerifiedEmpty);
        Assert.Single(StagedPhotos.StillStaged([(newer, [newerFile])], owners).Photos);
    }

    [Fact]
    public void StillStaged_KeepsALegacyRunsVideo_WhenAnotherCleanupStagedItsPhotoAgain()
    {
        var still = InStage("IMG_1776.JPG");
        Directory.CreateDirectory(Path.GetDirectoryName(still)!);
        ExifTestFile.WriteIphoneJpeg(still, "2026:10:11 10:33:33", "+03:00", "9B8F06F7-52F8-4238-BCC4-148AA5EE3FF8");
        var video = InStage("IMG_1776.MOV");
        QuickTimeTestFile.Write(video, new DateTime(2026, 10, 11, 7, 33, 35),
            ("com.apple.quicktime.content.identifier", "9B8F06F7-52F8-4238-BCC4-148AA5EE3FF8"));
        var legacyRun = RecordedStageRun(0) with { Id = 1, PhotosRecorded = false };
        var newer = RecordedStageRun(1) with { Id = 2 };
        var owners = new StagePathOwners(
            [(legacyRun, []), (newer, [new RunFile(InTarget("IMG_1776.JPG"), still, null, null, true, null, 10)])]);

        var photo = Assert.Single(StagedPhotos.StillStaged([(legacyRun, [])], owners).Photos);

        Assert.Equal((video, InTarget("IMG_1776.MOV"), InTarget("IMG_1776.JPG")),
            (photo.StagedPath, photo.OriginalPath, photo.OriginalStillPath));
    }

    [Fact]
    public void StillStaged_KeepsALegacyRunsPhoto_WhenAnotherPcHasOneAtItsPath()
    {
        var staged = FileAt(InStage("IMG_1.HEIC"));
        var legacyRun = RecordedStageRun(0) with { Id = 1, PhotosRecorded = false };
        var onAnotherPc = RecordedStageRun(1) with { Id = 2, RanOnThisPc = false, IsDestinationKnownHere = false, ComputerId = "another" };
        var owners = new StagePathOwners(
            [(legacyRun, []), (onAnotherPc, [new RunFile(InTarget("IMG_1.HEIC"), staged, null, null, true, null, 10)])]);

        Assert.Single(StagedPhotos.StillStaged([(legacyRun, [])], owners).Photos);
    }

    [Fact]
    public void StillStaged_LeavesAFileAnotherCleanupPutHere_ToIt_WhateverIsOnAnotherPc()
    {
        var staged = FileAt(InStage("IMG_1.HEIC"));
        var legacyRun = RecordedStageRun(0) with { Id = 1, PhotosRecorded = false };
        var onAnotherPc = RecordedStageRun(1) with { Id = 2, RanOnThisPc = false, IsDestinationKnownHere = false, ComputerId = "another" };
        var ofAnotherCleanup = RecordedStageRun(2) with { Id = 3 };
        List<RunFile> files = [new RunFile(InTarget("IMG_1.HEIC"), staged, null, null, true, null, 10)];
        var owners = new StagePathOwners([(legacyRun, []), (onAnotherPc, files), (ofAnotherCleanup, files)]);

        Assert.Empty(StagedPhotos.StillStaged([(legacyRun, []), (onAnotherPc, files)], owners).Photos);
        Assert.Single(StagedPhotos.StillStaged([(ofAnotherCleanup, files)], owners).Photos);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void StillStaged_LeavesAnotherPcsPhotoAlone_WhenItsVideoIsAnotherFile(long sizeDifference, int listed)
    {
        // The video was moved first, the photo on a retry.
        var (still, video) = (FileAt(InStage("IMG_1.HEIC")), FileAt(InStage("IMG_1.MOV")));
        var first = RecordedStageRun(0) with { Id = 1, RanOnThisPc = false, IsDestinationKnownHere = false, ComputerId = "another" };
        var videoOnly = new RunFile(InTarget("IMG_1.HEIC"), null, InTarget("IMG_1.MOV"), video, false, "busy",
            new FileInfo(video).Length + sizeDifference);
        var stillOnly = new RunFile(InTarget("IMG_1.HEIC"), still, null, null, true, null, new FileInfo(still).Length);

        var inventory = StagedPhotos.StillStaged([(first, [videoOnly]), (first with { Id = 2, RanAt = first.RanAt.AddHours(1) }, [stillOnly])]);

        Assert.Equal(listed, inventory.Photos.Count(p => p.StagedVideoPath == video));
        Assert.Equal(listed, inventory.Photos.Count);
        Assert.Equal(1 - listed, inventory.UnreachableFolders.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StillStaged_DoesntPairAPhotoWithAnotherPcsVideo(bool isReviewFolderShared)
    {
        // The other PC's photo is gone, and its video is on a drive that's here now.
        var otherVideo = FileAt(Path.Combine(Stage, "other", "IMG_1.MOV"));
        var otherPhoto = new RunFile(InTarget("IMG_1.HEIC"), Path.Combine(Stage, "other", "IMG_1.HEIC"), InTarget("IMG_1.MOV"), otherVideo, true, null, 100)
        {
            VideoBytes = new FileInfo(otherVideo).Length,
        };
        var onAnotherPc = RecordedStageRun(0) with { Id = 1, RanOnThisPc = false, IsDestinationKnownHere = isReviewFolderShared, ComputerId = "another" };
        var still = FileAt(InStage("IMG_1.HEIC"));
        var here = RecordedStageRun(1) with { Id = 2 };

        var photos = StagedPhotos.StillStaged(
            [(onAnotherPc, [otherPhoto]), (here, [new RunFile(InTarget("IMG_1.HEIC"), still, null, null, true, null, 10)])]).Photos;

        Assert.Equal([(still, null), (otherVideo, null)],
            photos.Select(p => (p.StagedPath, p.StagedVideoPath)).OrderBy(p => p.StagedPath == otherVideo));
    }

    [Fact]
    public void StillStaged_ListsAFileInASharedFolderOnce_WhenTwoPcsMovedItThere()
    {
        var staged = FileAt(InStage("IMG_1.HEIC"));
        var file = new RunFile(InTarget("IMG_1.HEIC"), staged, null, null, true, null, 10);
        var onAnotherPc = RecordedStageRun(0) with { Id = 1, RanOnThisPc = false, ComputerId = "another" };

        Assert.Single(StagedPhotos.StillStaged([(onAnotherPc, [file]), (RecordedStageRun(1) with { Id = 2 }, [file])]).Photos);
    }

    [Fact]
    public void StillStaged_KeepsAVideoThatCantBeChecked_WithItsPhoto()
    {
        // A share that isn't there stands in for a NAS that dropped out.
        const string unreachableVideo = @"\\localhost\photorecull-no-such-share$\IMG_1.MOV";
        var file = new RunFile(InTarget("IMG_1.HEIC"), FileAt(InStage("IMG_1.HEIC")),
            InTarget("IMG_1.MOV"), unreachableVideo, true, null, 10);

        var inventory = StagedPhotos.StillStaged([(RecordedStageRun(), [file])]);

        Assert.Equal(unreachableVideo, Assert.Single(inventory.Photos).StagedVideoPath);
        Assert.NotEmpty(inventory.UnreachableFolders);
    }
}
