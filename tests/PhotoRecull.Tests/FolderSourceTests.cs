using PhotoRecull.Core;

namespace PhotoRecull.Tests;

// A library folder (iCloud for Windows' folder, say) as the photos you kept: those with
// a time zone match one-to-one like a pick; those without only ever keep a photo.
public class FolderSourceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-source-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // 25 Oct 2026, 11:23:05 in UTC+2: 09:23:05 UTC.
    private static readonly DateTimeOffset Taken = new(2026, 10, 25, 11, 23, 5, TimeSpan.FromHours(2));

    private static PhotoFile OneDriveCopy(DateTimeOffset utc) =>
        new(Path: $"{utc:yyyyMMdd_HHmmssfff}_iOS.heic", FileName: $"{utc:yyyyMMdd_HHmmssfff}_iOS.heic",
            Timestamp: utc.ToUniversalTime(), IsIphone: true, TimestampSource: "filename");

    private static PhotoFile GuessedCopy(DateTime clock, string name) =>
        new(Path: name, FileName: name, Timestamp: new DateTimeOffset(clock, TimeSpan.FromHours(1)),
            IsIphone: false, TimestampSource: "exif")
        { TimestampOffsetGuessed = true };

    [Fact]
    public void ReadKeptPhotos_SplitsByWhatTheCaptureTimeSays()
    {
        ExifTestFile.WriteIphoneJpeg(Path.Combine(_folder, "IMG_0001.JPG"), "2026:10:25 11:23:05", "+02:00", null);
        ExifTestFile.WriteIphoneJpeg(Path.Combine(_folder, "IMG_0002.JPG"), "2026:10:25 12:00:00", null, null);
        File.WriteAllBytes(Path.Combine(_folder, "scan.jpg"), [0xFF, 0xD8, 0xFF, 0xD9]);

        var kept = FolderSource.ReadKeptPhotos(_folder);

        Assert.Equal([Taken], kept.Timestamps);
        Assert.Equal([new DateTime(2026, 10, 25, 12, 0, 0)], kept.ClockTimesWithoutZone);
        Assert.Equal("scan.jpg", Path.GetFileName(Assert.Single(kept.WithoutCaptureTime)));
    }

    [Fact]
    public void ReadKeptPhotos_ReadsDatedAndHiddenFolders_ButNotRecycleBinsOrStageFolders()
    {
        // An October photo filed in an album named after November, and one in a hidden
        // folder, are still kept; a recycle bin's and a stage folder's are not.
        void Write(string folder, string time)
        {
            var path = Directory.CreateDirectory(Path.Combine(_folder, folder)).FullName;
            ExifTestFile.WriteIphoneJpeg(Path.Combine(path, "IMG_0001.JPG"), time, "+02:00", null);
        }
        Write("2026-11", "2026:10:25 11:23:05");
        Write(".favorites", "2026:10:25 11:24:05");
        Write("#recycle", "2026:10:25 11:25:05");
        Write("_staged_2026-10-01_2026-10-31", "2026:10:25 11:26:05");

        var kept = FolderSource.ReadKeptPhotos(_folder);

        Assert.Equal([Taken, Taken.AddMinutes(1)], kept.Timestamps.Order());
    }

    [Fact]
    public void ALivePhotoInTheLibrary_KeepsItsVideoByItsOwnRecordingStartToo()
    {
        // In a backup that renamed the video, it's a photo of its own, timed from when
        // recording started; the library's still alone wouldn't keep it.
        const string identifier = "9B8F06F7-52F8-4238-BCC4-148AA5EE3FF8";
        ExifTestFile.WriteIphoneJpeg(Path.Combine(_folder, "IMG_1776.JPG"), "2026:04:11 10:33:33", "+03:00", identifier);
        QuickTimeTestFile.Write(Path.Combine(_folder, "IMG_1776.MOV"), new DateTime(2026, 4, 11, 7, 33, 35),
            ("com.apple.quicktime.make", "Apple"),
            ("com.apple.quicktime.model", "iPhone 16 Pro"),
            ("com.apple.quicktime.creationdate", "2026-04-11T10:33:30+0300"),
            ("com.apple.quicktime.content.identifier", identifier));

        var kept = FolderSource.ReadKeptPhotos(_folder);

        Assert.Equal([new DateTimeOffset(2026, 4, 11, 7, 33, 33, TimeSpan.Zero)], kept.Timestamps);
        Assert.Equal([new DateTimeOffset(2026, 4, 11, 7, 33, 30, TimeSpan.Zero)], kept.VideoTimestamps);
    }

    [Fact]
    public void ALivePhotoWhoseStillHasNoCaptureTime_StillKeepsItsVideo()
    {
        const string identifier = "0C1A44E2-7D51-4F0B-9E6A-2B3C4D5E6F70";
        ExifTestFile.WriteIphoneJpeg(Path.Combine(_folder, "IMG_1777.JPG"), "", "+03:00", identifier);
        QuickTimeTestFile.Write(Path.Combine(_folder, "IMG_1777.MOV"), new DateTime(2026, 4, 11, 7, 33, 35),
            ("com.apple.quicktime.make", "Apple"),
            ("com.apple.quicktime.model", "iPhone 16 Pro"),
            ("com.apple.quicktime.creationdate", "2026-04-11T10:33:30+0300"),
            ("com.apple.quicktime.content.identifier", identifier));

        var kept = FolderSource.ReadKeptPhotos(_folder);

        Assert.Equal("IMG_1777.JPG", Path.GetFileName(Assert.Single(kept.WithoutCaptureTime)));
        Assert.Equal([new DateTimeOffset(2026, 4, 11, 7, 33, 30, TimeSpan.Zero)], kept.VideoTimestamps);
    }

    [Fact]
    public void AKeptLivePhotosVideo_KeepsABackupVideo_ButNotABurstFrameNextToIt()
    {
        // The library's Live Photo: its still at :33, its video recording from :32. The
        // backup has the still, the video under its own name, and a deleted burst frame
        // at :34 that the video's time, as a pick, would have kept.
        var still = OneDriveCopy(Taken.AddSeconds(28));
        var video = OneDriveCopy(Taken.AddSeconds(27)) with { Path = "IMG_E1776.MOV", FileName = "IMG_E1776.MOV" };
        var deletedFrame = OneDriveCopy(Taken.AddSeconds(29));

        var result = PhotoMatcher.Match([Taken.AddSeconds(28)], [still, video, deletedFrame],
            keptVideoTimestamps: [Taken.AddSeconds(27)]);

        Assert.Equal([video, still], result.Matched);
        Assert.Equal([deletedFrame], result.Unmatched);
    }

    [Fact]
    public void AKeptLivePhotosVideo_ClaimsFirst_SoThePhotosTimeKeepsItsOwnCopy()
    {
        // Still and video both at :05. The backup's video is at :05.000, its still at
        // :05.208: the still's time, claiming first, would take the video and leave the
        // still to be removed.
        var video = OneDriveCopy(Taken) with { Path = "IMG_E0001.MOV", FileName = "IMG_E0001.MOV" };
        var still = OneDriveCopy(Taken.AddMilliseconds(208));

        var result = PhotoMatcher.Match([Taken], [still, video], keptVideoTimestamps: [Taken]);

        Assert.Equal([video, still], result.Matched);
        Assert.Empty(result.Unmatched);
    }

    [Fact]
    public void AKeptLivePhotosVideoWithoutATimeZone_KeepsOnlyBackupVideos()
    {
        var video = GuessedCopy(new DateTime(2026, 10, 25, 11, 23, 5), "IMG_0042.MOV");
        var frame = GuessedCopy(new DateTime(2026, 10, 25, 11, 23, 5), "IMG_0043.JPG");

        var result = PhotoMatcher.Match([], [video, frame], photos: PhotoFilter.All,
            keptVideoClockTimesWithoutZone: [new DateTime(2026, 10, 25, 11, 23, 5)]);

        Assert.Equal([video], result.Matched);
        Assert.Equal([frame], result.Unmatched);
    }

    [Fact]
    public void FoldersOverlap_FollowsLinks()
    {
        var backup = Directory.CreateDirectory(Path.Combine(_folder, "OneDrive", "Camera Roll")).FullName;
        var link = Path.Combine(_folder, "Library");
        try
        {
            Directory.CreateSymbolicLink(link, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Creating links needs a privilege this machine doesn't give.
        }
        var elsewhere = Directory.CreateDirectory(Path.Combine(_folder, "iCloud Photos")).FullName;

        Assert.True(FolderSource.FoldersOverlap(link, backup));
        Assert.True(FolderSource.FoldersOverlap(Path.Combine(_folder, "OneDrive"), link));
        Assert.False(FolderSource.FoldersOverlap(elsewhere, backup));
    }

    [Fact]
    public void AKeptPhotoWithoutATimeZone_KeepsACopyThatCouldBeItInAnyTimeZone()
    {
        var copy = OneDriveCopy(Taken);
        var otherDay = OneDriveCopy(Taken.AddDays(3));

        // Kept at 11:23:05 on its camera's clock, time zone unknown: 09:23:05 UTC is
        // 11:23:05 in UTC+2, so it could be the copy.
        var result = PhotoMatcher.Match([], [copy, otherDay], keptClockTimesWithoutZone: [new DateTime(2026, 10, 25, 11, 23, 5)]);

        Assert.Equal([copy], result.Matched);
        Assert.Equal([otherDay], result.Unmatched);
    }

    [Fact]
    public void AKeptPhotoWithoutATimeZone_KeepsACopyWithoutOneAtTheSameClockTime()
    {
        var sameClock = GuessedCopy(new DateTime(2026, 10, 25, 11, 23, 5), "DSC_1.JPG");
        var otherClock = GuessedCopy(new DateTime(2026, 10, 25, 15, 0, 0), "DSC_2.JPG");

        var result = PhotoMatcher.Match([], [sameClock, otherClock], photos: PhotoFilter.All,
            keptClockTimesWithoutZone: [new DateTime(2026, 10, 25, 11, 23, 5)]);

        Assert.Equal([sameClock], result.Matched);
        Assert.Equal([otherClock], result.Unmatched);
    }

    [Fact]
    public void KeptPhotosWithATimeZone_StillMatchOneToOne()
    {
        // A burst with one kept frame: the other frame goes, as with a pick.
        var kept = OneDriveCopy(Taken);
        var deleted = OneDriveCopy(Taken.AddSeconds(1));

        var result = PhotoMatcher.Match([Taken], [kept, deleted], keptClockTimesWithoutZone: []);

        Assert.Equal([kept], result.Matched);
        Assert.Equal([deleted], result.Unmatched);
    }

    [Fact]
    public void ALibraryFolder_CleansUpABackup_EndToEnd()
    {
        var library = Directory.CreateDirectory(Path.Combine(_folder, "iCloud Photos")).FullName;
        ExifTestFile.WriteIphoneJpeg(Path.Combine(library, "IMG_0001.JPG"), "2026:10:25 11:23:05", "+02:00", null);

        var kept = FolderSource.ReadKeptPhotos(library);
        var stillInLibrary = OneDriveCopy(Taken);
        var deletedFromLibrary = OneDriveCopy(Taken.AddHours(2));

        var result = PhotoMatcher.Match(kept.Timestamps, [stillInLibrary, deletedFromLibrary],
            keptClockTimesWithoutZone: kept.ClockTimesWithoutZone);

        Assert.Equal([stillInLibrary], result.Matched);
        Assert.Equal([deletedFromLibrary], result.Unmatched);
    }

    // An online-only OneDrive copy's name: 09:23:05, the moment in UTC or a clock time.
    private static PhotoFile OnlineOnlyOneDriveCopy(DateTimeOffset nameTime) =>
        OneDriveCopy(nameTime) with { TimestampOffsetGuessed = true, GuessedTimestampMayBeUtc = true };

    // A screenshot saved without a time zone: the library has its clock time, 11:23:05,
    // and OneDrive named the copy with the moment, 09:23:05 UTC.
    [Fact]
    public void AnOnlineOnlyOneDriveCopyNamedInUtc_IsKeptByALibraryClockTime()
    {
        var copy = OnlineOnlyOneDriveCopy(Taken);
        var otherDay = OnlineOnlyOneDriveCopy(Taken.AddDays(1).AddMinutes(7));

        var result = PhotoMatcher.Match([], [copy, otherDay], keptClockTimesWithoutZone: [new DateTime(2026, 10, 25, 11, 23, 5)]);

        Assert.Equal([copy], result.Matched);
        Assert.Equal([otherDay], result.Unmatched);
    }

    // The other way round: the library's copy is the online-only one.
    [Fact]
    public void ALibrarysOnlineOnlyOneDriveNameInUtc_KeepsABackupClockTime()
    {
        var backup = GuessedCopy(new DateTime(2026, 10, 25, 11, 23, 5), "IMG_0001.PNG");
        var nameTimeAsUtc = Taken.ToUniversalTime();

        var result = PhotoMatcher.Match([], [backup], photos: PhotoFilter.All, timestampsAtAnyOffset: [nameTimeAsUtc],
            keptClockTimesWithoutZone: [nameTimeAsUtc.DateTime]);

        Assert.Equal([backup], result.Matched);
    }
}