using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.Services;
using PhotoRecull.Core;

namespace PhotoRecull.App.ViewModels;

// A photo on the Done screen, with its copies on each backup: faded while any copy is
// still failing (busy, or left to retry).
public sealed partial class DonePhotoViewModel(IReadOnlyList<PhotoFile> copies) : ObservableObject
{
    private const int ThumbnailPixels = 128;
    private bool _thumbnailRequested;

    public IReadOnlyList<PhotoFile> Copies => copies;

    private PhotoFile Photo => copies[0];

    [ObservableProperty]
    public partial bool HasFailed { get; set; }

    // Deleted: it fades out while the freed size counts up.
    [ObservableProperty]
    public partial bool IsGone { get; set; }

    // No fading in a contrast theme; set again when the theme changes.
    [ObservableProperty]
    public partial bool IsContrastTheme { get; set; } = SystemLook.IsHighContrast;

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
        _thumbnail = await Thumbnails.LoadAsync(Photo.Path, ThumbnailPixels);
        OnPropertyChanged(nameof(Thumbnail));
    }
}

public sealed record ResultFailureRow(string FileName, string TargetName, string Reason);
