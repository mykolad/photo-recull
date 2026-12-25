using System.Text.Json;
using System.Text.Json.Serialization;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Settings;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.Tests;

// Which photos a target's cleanup considers: iPhone photos, iPhone and Android, or all.
public class CameraFilterTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-cameras-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    // As AppStateDatabase reads settings.
    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    private static readonly DateTimeOffset Taken = new(2026, 10, 25, 9, 23, 5, TimeSpan.Zero);

    private static PhotoFile Photo(string name, CameraGroup group, string? camera = null) =>
        new(name, name, Taken, IsIphone: group == CameraGroup.Iphone, TimestampSource: "exif") { Group = group, Camera = camera };

    [Theory]
    [InlineData("Apple", "iPhone 16 Pro", "IMG_0001.HEIC", CameraGroup.Iphone)]
    [InlineData("Apple", "iPad Pro (11-inch)", "IMG_0001.HEIC", CameraGroup.OtherCamera)]
    [InlineData("Google", "Pixel 8", "PXL_20260411_103333208.jpg", CameraGroup.Android)]
    [InlineData("samsung", "SM-S921B", "20260411_103333.jpg", CameraGroup.Android)]
    [InlineData("Xiaomi", "23078PND5G", "IMG_20260411_103333.jpg", CameraGroup.Android)]
    [InlineData("SONY", "XQ-DQ54", "DSC_0001.JPG", CameraGroup.Android)]
    [InlineData("SONY", "ILCE-7M4", "DSC00001.JPG", CameraGroup.OtherCamera)]
    [InlineData("Canon", "Canon EOS R6", "IMG_0001.JPG", CameraGroup.OtherCamera)]
    [InlineData(null, null, "PXL_20260411_103333208.jpg", CameraGroup.Android)]
    [InlineData(null, null, "IMG_20260411_103333.jpg", CameraGroup.Android)]
    [InlineData(null, null, "20260411_103333.mp4", CameraGroup.Android)]
    [InlineData(null, null, "Screenshot 2026-04-11.png", CameraGroup.Unknown)]
    [InlineData(null, null, "IMG_0001.JPG", CameraGroup.Unknown)]
    public void CameraGroups_TellPhonesFromCameras(string? make, string? model, string fileName, CameraGroup expected) =>
        Assert.Equal(expected, CameraGroups.Of(make, model, fileName));

    [Fact]
    public void APhotoFileWithoutAGroup_IsAnIphonesWhenIsIphoneSaysSo()
    {
        Assert.Equal(CameraGroup.Iphone, new PhotoFile("a.heic", "a.heic", Taken, IsIphone: true, TimestampSource: null).Group);
        Assert.Equal(CameraGroup.Unknown, new PhotoFile("a.jpg", "a.jpg", Taken, IsIphone: false, TimestampSource: null).Group);
    }

    [Theory]
    [InlineData(PhotoFilter.IphoneOnly, "iphone")]
    [InlineData(PhotoFilter.AndroidOnly, "pixel")]
    [InlineData(PhotoFilter.Phones, "iphone,pixel")]
    [InlineData(PhotoFilter.All, "iphone,pixel,canon,scan")]
    public void Match_ConsidersOnlyTheChosenCameras(PhotoFilter filter, string considered)
    {
        var iphone = Photo("iphone", CameraGroup.Iphone);
        var pixel = Photo("pixel", CameraGroup.Android, "Google Pixel 8");
        var canon = Photo("canon", CameraGroup.OtherCamera, "Canon EOS R6");
        var scan = Photo("scan", CameraGroup.Unknown);

        var result = PhotoMatcher.Match([], [iphone, pixel, canon, scan], photos: filter);

        Assert.Equal(considered.Split(','), result.Unmatched.Select(p => p.Path));
        Assert.Equal(4 - considered.Split(',').Length, result.Skipped.Count);
    }

    [Fact]
    public void WhySkipped_SaysWhichCamerasTheFolderIsSetTo()
    {
        var canon = Photo("canon", CameraGroup.OtherCamera, "Canon EOS R6");
        Assert.Equal("Not taken with an iPhone or Android phone (Canon EOS R6)", PhotoMatcher.WhySkipped(canon, PhotoFilter.Phones));
        Assert.Equal("Not taken with an iPhone (Canon EOS R6)", PhotoMatcher.WhySkipped(canon, PhotoFilter.IphoneOnly));
        Assert.Equal("Not taken with an iPhone or Android phone", PhotoMatcher.WhySkipped(Photo("scan", CameraGroup.Unknown), PhotoFilter.Phones));
    }

    [Fact]
    public void ACleanupsCameras_AreIphoneAndAndroidUntilAnotherChoiceIsSaved()
    {
        var database = new AppStateDatabase(Path.Combine(_folder, "photorecull.db"));
        var cleanup = new Cleanup(Guid.NewGuid(), new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), CleanupState.ReadyToAct, 1, Taken, Taken);
        database.SaveCleanup(cleanup);
        Assert.Equal(PhotoFilter.Phones, Assert.Single(database.LoadCleanups()).Cameras);

        database.SaveCleanup(cleanup with { Cameras = PhotoFilter.All, Media = MediaFilter.Videos });
        Assert.Equal(PhotoFilter.All, Assert.Single(database.LoadCleanups()).Cameras);
        Assert.Equal(MediaFilter.Videos, Assert.Single(database.LoadCleanups()).Media);
    }

    [Fact]
    public void FoldersSavedWithACameraChoice_StillLoad()
    {
        const string json = """{"Name":"NAS","FolderPath":"D:\\Photos","Photos":"All","OnlyIphonePhotos":false}""";

        Assert.Equal(new TargetSettings("NAS", @"D:\Photos"), JsonSerializer.Deserialize<TargetSettings>(json, JsonOptions));
    }
}
