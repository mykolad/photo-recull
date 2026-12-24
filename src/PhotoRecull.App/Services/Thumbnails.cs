using System.Runtime.InteropServices.WindowsRuntime;
using ImageMagick;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace PhotoRecull.App.Services;

// iPhone photos are HEIC, which Windows can only decode with optional codecs
// installed, so photos are decoded here with Magick.NET; videos use the shell's
// thumbnails. Decoding is CPU-bound, so only a few run at once, and results (videos'
// too) are cached for the session so scrolling back doesn't decode again.
internal static class Thumbnails
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov" };
    private static readonly SemaphoreSlim DecodeSlots = new(Math.Max(2, Environment.ProcessorCount / 2));
    // Keyed by the file's version too, so a photo replaced at the same path (and
    // scanned again) never shows the previous file's picture.
    private static readonly Dictionary<(string Path, DateTime LastWriteUtc, long Length, int Size), byte[]> EncodedCache = [];
    // The version each path had when last shown, for the picture of a file gone since.
    // Small (a path and a version each), so it outlives the pictures' cache.
    private static readonly Dictionary<string, (DateTime LastWriteUtc, long Length)> LastSeenVersion = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxCachedThumbnails = 600;

    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    public static async Task<ImageSource?> LoadAsync(string path, int longestSidePixels) =>
        await EncodeAsync(path, longestSidePixels) is { } encoded ? await ToImageAsync(encoded) : null;

    // The thumbnail as JPEG (or the shell's format for a video), or null.
    public static async Task<byte[]?> EncodeAsync(string path, int longestSidePixels)
    {
        try
        {
            return await LoadEncodedAsync(path, longestSidePixels);
        }
        catch (Exception)
        {
            // A thumbnail is never worth failing over: unreadable files, codecs
            // Windows lacks for a video, or shell errors just leave the tile blank.
            return null;
        }
    }

    public static async Task<ImageSource?> ToImageAsync(byte[] encoded)
    {
        try
        {
            var bitmap = new BitmapImage();
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(encoded.AsBuffer());
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<byte[]?> LoadEncodedAsync(string path, int longestSidePixels)
    {
        var file = new FileInfo(path);
        // Moved or deleted since it was shown (Done shows what was just acted on): the
        // picture already decoded for the version last shown, at the size closest to
        // the one asked for.
        if (!file.Exists)
            return CachedForLastSeenVersion(path, longestSidePixels);
        var cacheKey = (path, file.LastWriteTimeUtc, file.Length, longestSidePixels);
        lock (EncodedCache)
        {
            LastSeenVersion[path] = (file.LastWriteTimeUtc, file.Length);
            if (EncodedCache.TryGetValue(cacheKey, out var cached))
                return cached;
        }

        var encoded = IsVideo(path)
            ? await LoadVideoThumbnailAsync(path, longestSidePixels)
            : await DecodePhotoThumbnailAsync(path, longestSidePixels);
        if (encoded is null)
            return null;
        lock (EncodedCache)
        {
            if (EncodedCache.Count >= MaxCachedThumbnails)
                EncodedCache.Clear();
            EncodedCache[cacheKey] = encoded;
        }
        return encoded;
    }

    private static async Task<byte[]> DecodePhotoThumbnailAsync(string path, int longestSidePixels)
    {
        await DecodeSlots.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                // Opened so that a thumbnail still being read never blocks moving or deleting
                // the photo: Move back can be pressed while the large preview is loading.
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var image = new MagickImage(file);
                image.AutoOrient();
                image.Thumbnail(new MagickGeometry((uint)longestSidePixels, (uint)longestSidePixels));
                image.Format = MagickFormat.Jpeg;
                image.Quality = 82;
                return image.ToByteArray();
            });
        }
        finally
        {
            DecodeSlots.Release();
        }
    }

    private static byte[]? CachedForLastSeenVersion(string path, int longestSidePixels)
    {
        lock (EncodedCache)
        {
            if (!LastSeenVersion.TryGetValue(path, out var version))
                return null;
            return EncodedCache
                .Where(entry => string.Equals(entry.Key.Path, path, StringComparison.OrdinalIgnoreCase)
                    && (entry.Key.LastWriteUtc, entry.Key.Length) == version)
                .OrderBy(entry => Math.Abs(entry.Key.Size - longestSidePixels))
                .Select(entry => entry.Value)
                .FirstOrDefault();
        }
    }

    private static async Task<byte[]?> LoadVideoThumbnailAsync(string path, int longestSidePixels)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, (uint)longestSidePixels);
        if (thumbnail is null || thumbnail.Size == 0)
            return null;
        var bytes = new byte[thumbnail.Size];
        using var reader = new DataReader(thumbnail.GetInputStreamAt(0));
        await reader.LoadAsync((uint)thumbnail.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
