using PhotoRecull.Core;

namespace PhotoRecull.Tests;

// OneDrive names an iPhone screenshot with its clock time, not UTC: iOS saves no time
// zone with it. The same screenshot from another backup (IMG_8553.PNG) has to get the
// same time, or one copy looks deleted from Google Photos.
public sealed class OneDriveScreenshotTests : IDisposable
{
    private const string ClockTime = "2026:12:08 19:52:39";
    private static readonly DateTime Clock = new(2026, 12, 8, 19, 52, 39);

    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-screenshot-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private PhotoFile Scanned(string fileName) =>
        PhotoScanner.ScanFolder(_folder).Single(p => p.FileName == fileName);

    [Fact]
    public void AOneDriveScreenshot_IsAtItsClockTime_LikeTheSameScreenshotElsewhere()
    {
        ExifTestFile.WriteIphoneScreenshotPng(Path.Combine(_folder, "20261208_195239000_iOS.png"), ClockTime);
        ExifTestFile.WriteIphoneScreenshotPng(Path.Combine(_folder, "IMG_8553.PNG"), ClockTime);

        var oneDrive = Scanned("20261208_195239000_iOS.png");
        var elsewhere = Scanned("IMG_8553.PNG");

        Assert.Equal(new DateTimeOffset(Clock, TimeZoneInfo.Local.GetUtcOffset(Clock)), oneDrive.Timestamp);
        Assert.Equal(elsewhere.Timestamp, oneDrive.Timestamp);
        Assert.True(oneDrive.TimestampOffsetGuessed);
        Assert.True(oneDrive.TimestampInWholeSeconds);
        Assert.Equal("exif", oneDrive.TimestampSource);
        Assert.True(oneDrive.IsIphone);
    }

    // Not only screenshots: any photo saved without a time zone is named that way.
    [Fact]
    public void AOneDriveJpegWithoutATimeZone_IsAtItsClockTime()
    {
        ExifTestFile.WriteIphoneJpeg(Path.Combine(_folder, "20261208_195239000_iOS.jpg"), ClockTime, offset: null, contentIdentifier: null);

        var photo = Scanned("20261208_195239000_iOS.jpg");

        Assert.Equal(new DateTimeOffset(Clock, TimeZoneInfo.Local.GetUtcOffset(Clock)), photo.Timestamp);
        Assert.True(photo.TimestampOffsetGuessed);
        Assert.True(photo.IsIphone);
    }

    [Fact]
    public void AOneDrivePngWithoutACaptureTime_IsAtItsNamesUtcTime()
    {
        File.WriteAllBytes(Path.Combine(_folder, "20261208_195239000_iOS.png"), [0x89, .. "PNG"u8]);

        var photo = Scanned("20261208_195239000_iOS.png");

        Assert.Equal(new DateTimeOffset(2026, 12, 8, 19, 52, 39, TimeSpan.Zero), photo.Timestamp);
        Assert.Equal("filename", photo.TimestampSource);
        Assert.False(photo.TimestampOffsetGuessed);
        Assert.Equal(PhotoScanner.NameReadAsClockTime(photo.Timestamp!.Value), photo.TimestampIfNameIsClockTime);
        Assert.True(photo.IsIphone);
    }
}
