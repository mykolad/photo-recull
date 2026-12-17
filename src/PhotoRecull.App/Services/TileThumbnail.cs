using Microsoft.UI.Xaml.Media;

namespace PhotoRecull.App.Services;

// A tile's picture in a long timeline. Read by the tile's Image binding when the tile is
// laid out, which is exactly when decoding should start: tiles never shown never decode.
// Only the last few hundred shown are held, or scrolling through a whole library would
// hold all of it; one let go is loaded again when its tile is next laid out. Used on the
// UI thread only.
internal sealed class TileThumbnail(string path, Action loaded)
{
    public const int LongestSidePixels = 320;

    // More than fit in a window with the rows laid out just outside it.
    private const int MaxHeld = 300;
    private static readonly LinkedList<TileThumbnail> HeldNewestFirst = [];

    private readonly Action _loaded = loaded;
    private LinkedListNode<TileThumbnail>? _held;
    private ImageSource? _image;
    private bool _isLoading;

    public ImageSource? Image
    {
        get
        {
            if (_held is not null)
            {
                HeldNewestFirst.Remove(_held);
                HeldNewestFirst.AddFirst(_held);
            }
            else if (!_isLoading)
            {
                _ = LoadAsync();
            }
            return _image;
        }
    }

    // Null when it can't be decoded, or when so many newer tiles were shown meanwhile that
    // it was dropped: either way the next time the tile is laid out tries again.
    private async Task LoadAsync()
    {
        _isLoading = true;
        _image = await Thumbnails.LoadForTileAsync(path, LongestSidePixels);
        _isLoading = false;
        if (_image is null)
            return;
        _held = HeldNewestFirst.AddFirst(this);
        _loaded();
        // A tile still on screen keeps showing its picture: only this reference goes.
        while (HeldNewestFirst.Count > MaxHeld && HeldNewestFirst.Last is { } oldest)
        {
            HeldNewestFirst.RemoveLast();
            oldest.Value._held = null;
            oldest.Value._image = null;
        }
    }
}
