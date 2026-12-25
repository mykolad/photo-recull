using PhotoRecull.Core;

namespace PhotoRecull.Tests;

public class CleanupScannerTests
{
    private static readonly string TestDataDir = Path.Combine(AppContext.BaseDirectory, "TestData");

    // Both sample files are the same photo: 2026-04-11 07:33:33.208 UTC.
    private static readonly DateTimeOffset SamplePhotoTime = new(2026, 4, 11, 7, 33, 33, 208, TimeSpan.Zero);

    [Fact]
    public void PickedOnce_OneCopyKeptAndTheOtherBecomesACandidate()
    {
        var result = CleanupScanner.ScanAndMatch(new FolderTarget("OneDrive", TestDataDir), [SamplePhotoTime],
            new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30), TimeZoneInfo.Utc).For(PhotoFilter.IphoneOnly);

        Assert.Equal(2, result.PhotoFilesFound);
        Assert.Equal(2, result.MatchablePhotosInRange);
        Assert.Single(result.Match.Matched);
        Assert.Single(result.Match.Unmatched);
    }

    [Fact]
    public void RangeExcludesThePhotos_NothingInRange()
    {
        var result = CleanupScanner.ScanAndMatch(new FolderTarget("OneDrive", TestDataDir), [],
            new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31), TimeZoneInfo.Utc).For(PhotoFilter.IphoneOnly);

        Assert.Equal(2, result.PhotoFilesFound);
        Assert.Equal(0, result.MatchablePhotosInRange);
    }

    [Fact]
    public void PickedPhotoJustOutsideTheRange_DoesNotKeepAPhotoJustInsideIt()
    {
        var justAfterMidnight = new PhotoFile(@"C:\fake\20260801_000000000_iOS.heic", "20260801_000000000_iOS.heic",
            new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero), IsIphone: true, TimestampSource: "filename");
        var pickedJustBeforeMidnight = new DateTimeOffset(2026, 7, 31, 23, 59, 59, TimeSpan.Zero);

        var result = CleanupScanner.ScanAndMatch(new FixedTarget([justAfterMidnight]), [pickedJustBeforeMidnight],
            new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31), TimeZoneInfo.Utc).For(PhotoFilter.IphoneOnly);

        Assert.Equal([justAfterMidnight], result.Match.Unmatched);
    }

    [Fact]
    public void AnotherCamerasPhotoOfTheSameMoment_CantTakeAnIphonePhotosMatch()
    {
        var taken = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        var edited = new PhotoFile(@"C:\fake\a edited.jpg", "a edited.jpg", taken, IsIphone: false, TimestampSource: "exif");
        var original = new PhotoFile(@"C:\fake\a.heic", "a.heic", taken, IsIphone: true, TimestampSource: "exif");

        var scan = CleanupScanner.ScanAndMatch(new FixedTarget([edited, original]), [taken],
            new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31), TimeZoneInfo.Utc);

        Assert.Equal([original], scan.For(PhotoFilter.Phones).Match.Matched);
        Assert.Empty(scan.For(PhotoFilter.Phones).Match.Unmatched);
        Assert.Equal(2, scan.For(PhotoFilter.All).MatchablePhotosInRange);
    }

    [Fact]
    public void PhotosOrVideosOnly_LeavesTheOthersOut_WithoutChangingWhatStays()
    {
        var taken = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);
        // Each pick could be either of two files a second apart, a photo and a video.
        PhotoFile File(string name, int seconds, string? video = null) => new($@"C:\fake\{name}", name, taken.AddSeconds(seconds), IsIphone: true, TimestampSource: "exif")
        {
            LivePhotoVideoPath = video,
        };
        PhotoFile kept = File("kept.heic", 0), live = File("live.heic", 61, @"C:\fake\live.mov"), keptVideo = File("kept.mov", 60), video = File("gone.MP4", 1);

        var scan = CleanupScanner.ScanAndMatch(new FixedTarget([kept, live, keptVideo, video]), [taken, taken.AddSeconds(60)],
            new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31), TimeZoneInfo.Utc);

        var photos = scan.For(PhotoFilter.Phones, MediaFilter.Photos).Match;
        Assert.Equal([kept], photos.Matched);
        Assert.Equal([live], photos.Unmatched);
        var videos = scan.For(PhotoFilter.Phones, MediaFilter.Videos).Match;
        Assert.Equal([keptVideo], videos.Matched);
        Assert.Equal([video], videos.Unmatched);
        Assert.Equal(4, scan.For(PhotoFilter.Phones).MatchablePhotosInRange);
    }

    private sealed class FixedTarget(List<PhotoFile> photos) : ISyncTarget
    {
        public string DisplayName => "Test";

        public string FolderPath => @"C:\fake";

        public List<PhotoFile> Scan(
            DateOnly? firstDay, DateOnly? lastDay,
            IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) => photos;

        public string DefaultStageFolder(DateOnly firstDay, DateOnly lastDay) => @"C:ake_staged";
    }
}
