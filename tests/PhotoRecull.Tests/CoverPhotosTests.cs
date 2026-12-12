using PhotoRecull.Core;
using PhotoRecull.Core.Library;

namespace PhotoRecull.Tests;

public class CoverPhotosTests
{
    private static readonly DateTimeOffset Base = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    private static PhotoFile Photo(int hour, string extension = ".heic") =>
        new($@"C:\fake\{hour:00}{extension}", $"{hour:00}{extension}", Base.AddHours(hour), true, "filename");

    [Fact]
    public void Pick_SpreadsThreePhotosThroughTheRange()
    {
        var photos = Enumerable.Range(0, 9).Select(h => Photo(h)).Reverse();

        Assert.Equal([@"C:\fake\01.heic", @"C:\fake\04.heic", @"C:\fake\07.heic"], CoverPhotos.Pick(photos));
    }

    [Fact]
    public void Pick_LeavesOutVideos_AndTakesAllOfAFew()
    {
        Assert.Equal([@"C:\fake\02.heic"], CoverPhotos.Pick([Photo(1, ".mov"), Photo(2)]));
    }
}
