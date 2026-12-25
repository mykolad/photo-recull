using PhotoRecull.Core;
using PhotoRecull.Core.Library;

namespace PhotoRecull.Tests;

public class PhotosPerCamerasTests
{
    private static PhotoFile Photo(string path) => new(path, Path.GetFileName(path), DateTimeOffset.UnixEpoch, IsIphone: true, TimestampSource: "exif");

    private readonly PhotoFile _original = Photo(@"C:\OneDrive\IMG_1.HEIC");
    private readonly PhotoFile _edited = Photo(@"C:\NAS\IMG_1.JPG");
    private readonly PhotoFile _another = Photo(@"C:\NAS\IMG_2.HEIC");

    private PhotosPerCameras Photos => new(cameras => cameras == PhotoFilter.All
        ? [[_original, _edited], [_another]]
        : [[_original], [_another]]);

    [Fact]
    public void Undo_ReachesACopyTheChosenCamerasDontShow()
    {
        Assert.Equal([_original.Path, _edited.Path], Photos.EveryCopyOf([_original.Path.ToUpperInvariant()]), StringComparer.OrdinalIgnoreCase);
        Assert.Equal([_another.Path], Photos.EveryCopyOf([_another.Path]));
    }

    [Fact]
    public void ACopyOfACopy_UnderAnotherChoice_IsACopyToo()
    {
        var photos = new PhotosPerCameras(cameras => cameras switch
        {
            PhotoFilter.All => [[_edited, _another]],
            PhotoFilter.Phones => [[_original, _edited]],
            _ => [],
        });

        Assert.Equal([_original.Path, _edited.Path, _another.Path], photos.EveryCopyOf([_original.Path]));
    }

    [Fact]
    public void EachChoice_CountsPhotosNotCopies()
    {
        Assert.Equal(2, Photos.CountFor(PhotoFilter.All));
        Assert.Equal(2, Photos.CountFor(PhotoFilter.IphoneOnly));
        Assert.Equal(2, Photos.CountFor(PhotoFilter.All, MediaFilter.Photos));
        Assert.Equal(0, Photos.CountFor(PhotoFilter.All, MediaFilter.Videos));
    }
}
