using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.Core.Library;

namespace PhotoRecull.App.Services;

// Library's cover photos and History's, kept on disk: they show without reading the
// photo again, and still show once the photo is gone. Settings can clear them.
internal static class ThumbnailCache
{
    private const int CoverPixels = 360;

    // OneDrive's online-only files would be downloaded just to draw a card.
    private const FileAttributes NotOnThisPc = FileAttributes.Offline
        | (FileAttributes)0x00040000   // FILE_ATTRIBUTE_RECALL_ON_OPEN
        | (FileAttributes)0x00400000;  // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS

    public static string Folder => Path.Combine(AppDataPaths.Root, "thumbnails");

    // Every photo's of the cleanups under review (see ReviewThumbnails).
    private static string ReviewFolder => Path.Combine(Folder, "review");

    public static ReviewThumbnails OfReview(Guid cleanupId) => new(ReviewFolder, cleanupId);

    public static void DeleteFinishedReviews() =>
        ReviewThumbnails.DeleteAllExcept(ReviewFolder, () => AppServices.Database.LoadCleanups()
            .Where(c => c.State is CleanupState.Picked or CleanupState.ReadyToAct).Select(c => c.Id).ToHashSet());

    // Clear bumps it, so a cover already being drawn isn't saved after the clear.
    private static readonly Lock WriteLock = new();
    private static int _generation;

    // Taken before a set of covers starts loading: a clear after it, while they load,
    // keeps every one of them from being saved.
    public static int Generation => Volatile.Read(ref _generation);

    // Off the UI thread: a network drive that's gone can take a while to say so.
    public static async Task<ImageSource?> LoadAsync(string photoPath, int generation) =>
        await Task.Run(() => FindOrDrawAsync(photoPath, generation)) is { } encoded
            ? await Thumbnails.ToImageAsync(encoded)
            : null;

    // More than History shows of a run, in case the first photos fail to delete.
    private const int KeptPerTarget = 5;

    // Before a delete takes the photos away: a few of each backup's, for History.
    public static Task KeepSomeAsync<T>(IEnumerable<T> photos, Func<T, object> targetOf, Func<T, string> pathOf)
    {
        var paths = photos.GroupBy(targetOf).SelectMany(g => g.Take(KeptPerTarget)).Select(pathOf).ToList();
        int generation = Generation;
        return Task.Run(async () =>
        {
            foreach (var path in paths)
                await FindOrDrawAsync(path, generation);
        });
    }

    private static async Task<byte[]?> FindOrDrawAsync(string photoPath, int generation)
    {
        var (encoded, saveAs) = Find(photoPath);
        if (encoded is null && saveAs is not null)
        {
            encoded = await Thumbnails.EncodeAsync(photoPath, CoverPixels);
            if (encoded is not null && !Thumbnails.IsPlayerIcon(encoded))
                Save(photoPath, saveAs, encoded, generation);
        }
        return encoded;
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
            var encoded = ReadOrNull(current);
            // An icon was saved before a video's own picture could be made: that's tried again.
            if (encoded is not null && !(Thumbnails.IsPlayerIcon(encoded) && IsOnThisPc(photo)))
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
                ? new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    // They're drawn again from the photos that are still there.
    public static void Clear()
    {
        lock (WriteLock)
        {
            _generation++;
            if (!Directory.Exists(Folder))
                return;
            foreach (var file in Directory.EnumerateFiles(Folder))
                TryDelete(file);
            ReviewThumbnails.DeleteAllExcept(ReviewFolder, () => new HashSet<Guid>());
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

    public static bool IsOnThisPc(FileInfo photo)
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
