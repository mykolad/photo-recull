using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml.Media;

namespace PhotoRecull.App.Services;

// Library's cover photos, kept on disk: a card shows without reading its photo again,
// and still shows once the photo is gone. Settings can clear them.
internal static class ThumbnailCache
{
    private const int CoverPixels = 360;

    // OneDrive's online-only files would be downloaded just to draw a card.
    private const FileAttributes NotOnThisPc = FileAttributes.Offline
        | (FileAttributes)0x00040000   // FILE_ATTRIBUTE_RECALL_ON_OPEN
        | (FileAttributes)0x00400000;  // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS

    public static string Folder => Path.Combine(AppDataPaths.Root, "thumbnails");

    // Clear bumps it, so a cover already being drawn isn't saved after the clear.
    private static readonly Lock WriteLock = new();
    private static int _generation;

    // Taken before a set of covers starts loading: a clear after it, while they load,
    // keeps every one of them from being saved.
    public static int Generation => Volatile.Read(ref _generation);

    public static async Task<ImageSource?> LoadAsync(string photoPath, int generation)
    {
        // All off the UI thread: a network drive that's gone can take a while to say so.
        var (encoded, saveAs) = await Task.Run(() => Find(photoPath));
        if (encoded is null && saveAs is not null)
        {
            var drawn = await Task.Run(() => Thumbnails.EncodeAsync(photoPath, CoverPixels));
            if (drawn is null)
                return null;
            await Task.Run(() => Save(photoPath, saveAs, drawn, generation));
            encoded = drawn;
        }
        return encoded is null ? null : await Thumbnails.ToImageAsync(encoded);
    }

    // A cover is saved under the photo's path and version (time written, size), so a
    // photo replaced at the same path is drawn again. One that's gone, or only in the
    // cloud, keeps the cover drawn last. SaveAs is set when the photo is to be drawn.
    private static (byte[]? Encoded, string? SaveAs) Find(string photoPath)
    {
        string pathKey = KeyOf(photoPath);
        var photo = new FileInfo(photoPath);
        bool exists;
        try
        {
            exists = photo.Exists;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            exists = false;
        }
        if (exists)
        {
            var current = Path.Combine(Folder, $"{pathKey}-{VersionKeyOf(photo)}.jpg");
            if (ReadOrNull(current) is { } encoded)
                return (encoded, null);
            if (IsOnThisPc(photo))
                return (null, current);
        }
        return (CoversOf(pathKey).Select(ReadOrNull).FirstOrDefault(e => e is not null), null);
    }

    private static void Save(string photoPath, string saveAs, byte[] encoded, int generation)
    {
        lock (WriteLock)
        {
            if (generation != _generation)
                return;
            foreach (var older in CoversOf(KeyOf(photoPath)))
                TryDelete(older);
            TryWrite(saveAs, encoded);
        }
    }

    public static long SizeBytes()
    {
        try
        {
            return Directory.Exists(Folder)
                ? new DirectoryInfo(Folder).EnumerateFiles().Sum(f => f.Length)
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    // Cards draw them again from the photos that are still there.
    public static void Clear()
    {
        lock (WriteLock)
        {
            _generation++;
            if (!Directory.Exists(Folder))
                return;
            foreach (var file in Directory.EnumerateFiles(Folder))
                TryDelete(file);
        }
    }

    private static string KeyOf(string photoPath) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(photoPath.ToUpperInvariant())))[..32];

    private static string VersionKeyOf(FileInfo photo) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{photo.LastWriteTimeUtc.Ticks}:{photo.Length}")))[..16];

    private static IEnumerable<string> CoversOf(string pathKey)
    {
        try
        {
            return Directory.Exists(Folder) ? Directory.GetFiles(Folder, pathKey + "-*.jpg") : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsOnThisPc(FileInfo photo)
    {
        try
        {
            return (photo.Attributes & NotOnThisPc) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static byte[]? ReadOrNull(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // One in use is left for next time.
        }
    }

    private static void TryWrite(string path, byte[] encoded)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, encoded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The card still shows this time; it's just read again next time.
        }
    }
}
