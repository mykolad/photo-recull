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

        var kept = FolderSource.ReadKeptPhotos(_folder, new(2026, 10, 1), new(2026, 10, 31));

        Assert.Equal([Taken], kept.Timestamps);
        Assert.Equal([new DateTime(2026, 10, 25, 12, 0, 0)], kept.ClockTimesWithoutZone);
        Assert.Equal("scan.jpg", Path.GetFileName(Assert.Single(kept.WithoutCaptureTime)));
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

        var result = PhotoMatcher.Match([], [sameClock, otherClock], onlyIphonePhotos: false,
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

        var kept = FolderSource.ReadKeptPhotos(library, new(2026, 10, 1), new(2026, 10, 31));
        var stillInLibrary = OneDriveCopy(Taken);
        var deletedFromLibrary = OneDriveCopy(Taken.AddHours(2));

        var result = PhotoMatcher.Match(kept.Timestamps, [stillInLibrary, deletedFromLibrary],
            keptClockTimesWithoutZone: kept.ClockTimesWithoutZone);

        Assert.Equal([stillInLibrary], result.Matched);
        Assert.Equal([deletedFromLibrary], result.Unmatched);
    }
}
