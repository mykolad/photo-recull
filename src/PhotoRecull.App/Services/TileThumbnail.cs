using Microsoft.UI.Xaml.Media;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;

namespace PhotoRecull.App.Services;

// A tile's picture in a long timeline. Read by the tile's Image binding when the tile is
// laid out, which is exactly when decoding should start: tiles never shown never decode.
// Only the last few hundred shown are held, or scrolling through a whole library would
// hold all of it; one let go is loaded again when its tile is next laid out. Used on the
// UI thread only.
internal sealed class TileThumbnail(string path, Action loaded, ReviewThumbnails? saved = null)
{
    public const int LongestSidePixels = 320;

    // More than fit in a window with the rows laid out just outside it.
    private const int MaxHeld = 300;

    // The pictures alone: holding the tiles would keep a closed review, and its page, alive.
    private static readonly LinkedList<HeldPicture> HeldNewestFirst = [];

    private sealed class HeldPicture(ImageSource image)
    {
        // Null once let go.
        public ImageSource? Image { get; set; } = image;
    }

    private LinkedListNode<HeldPicture>? _held;
    private DroppableWork? _loading;
    private bool _isWantedAgain;

    public ImageSource? Image
    {
        get
        {
            if (_held?.Value.Image is { } image)
            {
                HeldNewestFirst.Remove(_held);
                HeldNewestFirst.AddFirst(_held);
                return image;
            }
            if (_loading is null)
            {
                _ = LoadAsync();
            }
            else
            {
                _isWantedAgain = true;
                Thumbnails.LoadNext(_loading);
            }
            return null;
        }
    }

    // No picture when it can't be decoded, or when so many newer tiles were shown meanwhile
    // that it was dropped: either way the next time the tile is laid out tries again.
    private async Task LoadAsync()
    {
        _isWantedAgain = false;
        _loading = new DroppableWork();
        var image = await Thumbnails.LoadForTileAsync(path, LongestSidePixels, _loading, saved);
        _loading = null;
        if (image is null)
        {
            // Laid out again when it had just been dropped, but this didn't know yet.
            if (_isWantedAgain)
                _ = LoadAsync();
            return;
        }
        _held = HeldNewestFirst.AddFirst(new HeldPicture(image));
        loaded();
        // A tile still on screen keeps showing its picture: only this reference goes.
        while (HeldNewestFirst.Count > MaxHeld && HeldNewestFirst.Last is { } oldest)
        {
            HeldNewestFirst.RemoveLast();
            oldest.Value.Image = null;
        }
    }
}
