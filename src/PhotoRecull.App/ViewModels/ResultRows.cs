using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.Services;
using PhotoRecull.Core;

namespace PhotoRecull.App.ViewModels;

// A photo on the Done screen: faded while it's still failing (busy, or left to retry).
public sealed partial class DonePhotoViewModel(PhotoFile photo) : ObservableObject
{
    private const int ThumbnailPixels = 128;
    private bool _thumbnailRequested;

    public string Path => photo.Path;

    [ObservableProperty]
    public partial bool HasFailed { get; set; }

    // Deleted: it fades out while the freed size counts up.
    [ObservableProperty]
    public partial bool IsGone { get; set; }

    // Read by the Image binding when the photo is first laid out, so only shown photos decode.
    public ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailRequested)
            {
                _thumbnailRequested = true;
                _ = LoadThumbnailAsync();
            }
            return _thumbnail;
        }
    }
    private ImageSource? _thumbnail;

    private async Task LoadThumbnailAsync()
    {
        _thumbnail = await Thumbnails.LoadAsync(photo.Path, ThumbnailPixels);
        OnPropertyChanged(nameof(Thumbnail));
    }
}

public sealed record ResultFailureRow(string FileName, string TargetName, string Reason);
