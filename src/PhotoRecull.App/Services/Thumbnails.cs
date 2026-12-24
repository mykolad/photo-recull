using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using ImageMagick;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace PhotoRecull.App.Services;

// iPhone photos are HEIC, which Windows can only decode with optional codecs
// installed, so photos are decoded here with Magick.NET; videos use the shell's
// thumbnails (see VideoThumbnail for when it has none). A whole photo is in memory while
// it's decoded (100 MB for 24 megapixels), so only a few run at once, and results (videos'
// too) are cached for the session so scrolling back doesn't decode again. A review's are on
// disk too, made ahead of scrolling.
internal static class Thumbnails
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov" };
    private static readonly HashSet<string> HeicExtensions = new(StringComparer.OrdinalIgnoreCase) { ".heic", ".heif" };
    private static readonly NewestFirstQueue DecodeQueue = new(
        atOnce: Math.Clamp(Environment.ProcessorCount / 4, 2, 4), maxDroppableWaiting: 200);
    // Keyed by the file's version too, so a photo replaced at the same path (and
    // scanned again) never shows the previous file's picture.
    private static readonly Dictionary<(string Path, DateTime LastWriteUtc, long Length, int Size), byte[]> EncodedCache = [];
    // A photo shown while it's being prepared waits for that one rather than being decoded twice.
    private static readonly Dictionary<(string Path, DateTime LastWriteUtc, long Length, int Size), Task<byte[]?>> BeingDecoded = [];
    // The version each path had when last shown, for the picture of a file gone since.
    // Small (a path and a version each), so it outlives the pictures' cache.
    private static readonly Dictionary<string, (DateTime LastWriteUtc, long Length)> LastSeenVersion = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxCachedThumbnails = 600;

    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    // The only thumbnails encoded as PNG (see LoadVideoThumbnailAsync).
    public static bool IsPlayerIcon(byte[] encoded) => encoded is [0x89, (byte)'P', (byte)'N', (byte)'G', ..];

    public static async Task<ImageSource?> LoadAsync(string path, int longestSidePixels) =>
        await EncodeAsync(path, longestSidePixels) is { } encoded ? await ToImageAsync(encoded) : null;

    // For a tile in a long timeline: null when it waited so long that many newer tiles were
    // shown, so it was most likely scrolled past.
    public static async Task<ImageSource?> LoadForTileAsync(string path, int longestSidePixels, DroppableWork request, ReviewThumbnails? saved) =>
        await EncodeAsync(path, longestSidePixels, request, saved) is { } encoded ? await ToImageAsync(encoded) : null;

    // Windows' HEIC decoder starts many threads for each photo and frees them late: four at
    // once are little faster than two, and take half as much memory again.
    private const int PreparedAtOnce = 2;

    // Saves the thumbnails a review will show, in the order given, whenever no tile on screen
    // waits for its own. Done is reported for each, made or not.
    public static async Task PrepareAsync(
        IReadOnlyList<string> paths, int longestSidePixels, ReviewThumbnails saved, IProgress<int> done, CancellationToken cancellationToken)
    {
        int doneCount = 0;
        await Parallel.ForEachAsync(paths, new ParallelOptions { MaxDegreeOfParallelism = PreparedAtOnce, CancellationToken = cancellationToken },
            async (path, _) =>
            {
                await DecodeQueue.RunInBackgroundAsync(async () =>
                {
                    if (!cancellationToken.IsCancellationRequested)
                        await PrepareOneAsync(path, longestSidePixels, saved);
                    return true;
                }, cancellationToken);
                done.Report(Interlocked.Increment(ref doneCount));
            });
    }

    private static async Task PrepareOneAsync(string path, int longestSidePixels, ReviewThumbnails saved)
    {
        try
        {
            var file = new FileInfo(path);
            // One only in the cloud would be downloaded: that waits until it's scrolled to.
            if (!file.Exists || !ThumbnailCache.IsOnThisPc(file) || saved.Has(file))
                return;
            var key = (path, file.LastWriteTimeUtc, file.Length, longestSidePixels);
            byte[]? shown;
            lock (EncodedCache)
                shown = EncodedCache.GetValueOrDefault(key);
            if (shown is null)
                await FindSavedOrDecodeOnceAsync(key, file, saved);
            else if (!IsPlayerIcon(shown))
                saved.Save(file, shown);
        }
        catch (Exception)
        {
            // As in EncodeAsync: its tile tries again.
        }
    }

    // The tile is laid out again while its picture still waits.
    public static void LoadNext(DroppableWork request) => DecodeQueue.MoveToFront(request);

    // The thumbnail as JPEG (or the shell's format for a video), or null.
    public static async Task<byte[]?> EncodeAsync(
        string path, int longestSidePixels, DroppableWork? droppable = null, ReviewThumbnails? saved = null)
    {
        try
        {
            return await LoadEncodedAsync(path, longestSidePixels, droppable, saved);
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

    // All of it waits its turn, looking the file up too: on a network drive that's gone even
    // that takes a while, and scrolling would pile up a lookup for every tile passed.
    private static Task<byte[]?> LoadEncodedAsync(string path, int longestSidePixels, DroppableWork? droppable, ReviewThumbnails? saved) =>
        DecodeQueue.RunAsync(() => FindOrDecodeAsync(path, longestSidePixels, saved), droppable);

    private static async Task<byte[]?> FindOrDecodeAsync(string path, int longestSidePixels, ReviewThumbnails? saved)
    {
        var (found, cacheKey) = FindInCache(path, longestSidePixels);
        if (found is not null || cacheKey is not { } key)
            return found;

        var encoded = await FindSavedOrDecodeOnceAsync(key, new FileInfo(path), saved);
        if (encoded is null)
            return null;
        lock (EncodedCache)
        {
            if (EncodedCache.Count >= MaxCachedThumbnails)
                EncodedCache.Clear();
            EncodedCache[key] = encoded;
        }
        return encoded;
    }

    private static async Task<byte[]?> FindSavedOrDecodeOnceAsync(
        (string Path, DateTime LastWriteUtc, long Length, int Size) key, FileInfo file, ReviewThumbnails? saved)
    {
        TaskCompletionSource<byte[]?> decoded;
        Task<byte[]?>? underWay;
        lock (BeingDecoded)
        {
            decoded = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!BeingDecoded.TryGetValue(key, out underWay))
                BeingDecoded[key] = decoded.Task;
        }
        if (underWay is not null)
            return await underWay;
        byte[]? encoded = null;
        try
        {
            encoded = saved?.Find(file);
            if (encoded is null)
            {
                encoded = await DecodeAsync(key.Path, key.Size);
                // The video's own picture may come later: once it's downloaded, or a codec installed.
                if (encoded is not null && !IsPlayerIcon(encoded))
                    saved?.Save(file, encoded);
            }
            return encoded;
        }
        finally
        {
            // Only once it's saved, so whoever comes next finds it there.
            lock (BeingDecoded)
                BeingDecoded.Remove(key);
            decoded.SetResult(encoded);
        }
    }

    // A null key: the file is gone, so there's nothing to decode.
    private static (byte[]? Encoded, (string Path, DateTime LastWriteUtc, long Length, int Size)? Key) FindInCache(string path, int longestSidePixels)
    {
        var file = new FileInfo(path);
        // Moved or deleted since it was shown (Done shows what was just acted on): the
        // picture already decoded for the version last shown, at the size closest to
        // the one asked for.
        if (!file.Exists)
            return (CachedForLastSeenVersion(path, longestSidePixels), null);
        var key = (path, file.LastWriteTimeUtc, file.Length, longestSidePixels);
        lock (EncodedCache)
        {
            LastSeenVersion[path] = (file.LastWriteTimeUtc, file.Length);
            return (EncodedCache.GetValueOrDefault(key), key);
        }
    }

    private static async Task<byte[]?> DecodeAsync(string path, int longestSidePixels) =>
        IsVideo(path) ? await LoadVideoThumbnailAsync(path, longestSidePixels)
        : (HeicExtensions.Contains(Path.GetExtension(path)) ? await SmallCopyInHeicOrNullAsync(path, longestSidePixels) : null)
            ?? DecodePhotoThumbnail(path, longestSidePixels);

    // iPhones save a small copy in each HEIC photo, which takes a twentieth of the time to
    // read. Null when it's smaller than asked for, or Windows can't read HEIC.
    private static async Task<byte[]?> SmallCopyInHeicOrNullAsync(string path, int longestSidePixels)
    {
        try
        {
            using var file = OpenWithoutBlockingMoves(path);
            var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
            using var smallCopy = await decoder.GetThumbnailAsync();
            using var image = new MagickImage(await ReadAsync(smallCopy));
            if (Math.Max(image.Width, image.Height) < longestSidePixels)
                return null;
            return ShrinkAndEncode(image, longestSidePixels, MagickFormat.Jpeg);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // A thumbnail still being read never blocks moving or deleting the photo: Move back can
    // be pressed while the large preview is loading.
    private static FileStream OpenWithoutBlockingMoves(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static byte[] DecodePhotoThumbnail(string path, int longestSidePixels)
    {
        using var file = OpenWithoutBlockingMoves(path);
        // A JPEG can be decoded at a fraction of its size, down to this one at the least:
        // far less memory and time. Twice the size asked for keeps the thumbnail sharp.
        var settings = new MagickReadSettings();
        settings.SetDefine(MagickFormat.Jpeg, "size", $"{longestSidePixels * 2}x{longestSidePixels * 2}");
        using var image = new MagickImage(file, settings);
        image.AutoOrient();
        return ShrinkAndEncode(image, longestSidePixels, MagickFormat.Jpeg);
    }

    private static byte[] ShrinkAndEncode(MagickImage image, int longestSidePixels, MagickFormat format)
    {
        image.Thumbnail(new MagickGeometry((uint)longestSidePixels, (uint)longestSidePixels));
        image.Format = format;
        image.Quality = 82;
        return image.ToByteArray();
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

    // Never on the UI thread (DecodeQueue sees to it): while it waits for the shell there,
    // Windows runs the thread's other work, and WinUI ends the app when its own turns up in
    // the middle of laying out a tile.
    private static async Task<byte[]?> LoadVideoThumbnailAsync(string path, int longestSidePixels)
    {
        Debug.Assert(DispatcherQueue.GetForCurrentThread() is null);
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, (uint)longestSidePixels);
        if (thumbnail is not { Type: ThumbnailType.Image } && ThumbnailCache.IsOnThisPc(new FileInfo(path))
            && await VideoThumbnail.LoadOrNullAsync(path, longestSidePixels) is { } picture)
        {
            using (picture)
                return ShrinkAndEncode(picture, longestSidePixels, MagickFormat.Jpeg);
        }
        if (thumbnail is null || thumbnail.Size == 0)
            return null;
        var bytes = await ReadAsync(thumbnail);
        // The shell gives it larger than asked for, and the icon it has for a video without a
        // picture as a bitmap of almost 1 MB.
        using var image = new MagickImage(bytes);
        return ShrinkAndEncode(image, longestSidePixels, thumbnail.Type == ThumbnailType.Icon ? MagickFormat.Png : MagickFormat.Jpeg);
    }

    private static async Task<byte[]> ReadAsync(IRandomAccessStream stream)
    {
        var bytes = new byte[stream.Size];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
