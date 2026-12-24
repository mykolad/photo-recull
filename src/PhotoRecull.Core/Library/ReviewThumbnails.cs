using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PhotoRecull.Core.Library;

/// <summary>
/// The thumbnails of a cleanup's review, on disk while the cleanup is under review, so that
/// scrolling shows them at once without holding them in memory. A folder per cleanup.
/// </summary>
public sealed class ReviewThumbnails
{
    // How often each cleanup's thumbnails were deleted since the app started: one still being
    // drawn when they are isn't saved after it.
    private static readonly Lock WriteLock = new();
    private static readonly Dictionary<(string Folder, Guid CleanupId), int> Deletions = [];

    private readonly string _folder;
    private readonly (string Folder, Guid CleanupId) _key;
    private readonly int _deletionsBefore;

    public ReviewThumbnails(string folder, Guid cleanupId)
    {
        _folder = Path.Combine(folder, cleanupId.ToString("N"));
        _key = (folder, cleanupId);
        lock (WriteLock)
        {
            Deletions.TryAdd(_key, 0);
            _deletionsBefore = Deletions[_key];
        }
    }

    /// <summary>The thumbnail of this version of the photo, or null.</summary>
    public byte[]? Find(FileInfo photo)
    {
        try
        {
            var file = PathFor(photo);
            return File.Exists(file) ? File.ReadAllBytes(file) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool Has(FileInfo photo) => File.Exists(PathFor(photo));

    /// <summary>Not saving one isn't worth failing over: it's drawn again when it's next shown.</summary>
    public void Save(FileInfo photo, byte[] encoded)
    {
        // One cut off mid-write would stay broken.
        var file = PathFor(photo);
        var unfinished = $"{file}.{Guid.NewGuid():N}.tmp";
        lock (WriteLock)
        {
            if (Deletions[_key] != _deletionsBefore)
                return;
            try
            {
                Directory.CreateDirectory(_folder);
                File.WriteAllBytes(unfinished, encoded);
                File.Move(unfinished, file, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(unfinished);
            }
        }
    }

    /// <summary>
    /// Cleanups no longer under review don't need theirs. Which are is read only once no review
    /// can open or save, so one opened since the caller last looked keeps its own.
    /// </summary>
    public static void DeleteAllExcept(string folder, Func<IReadOnlySet<Guid>> readCleanupsUnderReview)
    {
        lock (WriteLock)
        {
            var cleanupsUnderReview = readCleanupsUnderReview();
            foreach (var key in Deletions.Keys.Where(k => k.Folder == folder && !cleanupsUnderReview.Contains(k.CleanupId)).ToList())
                Deletions[key]++;
            // Only renamed here: deleting thousands of files would keep a review from opening.
            ForEachFolderIn(folder, ofCleanup =>
            {
                if (Guid.TryParseExact(Path.GetFileName(ofCleanup), "N", out var id) && !cleanupsUnderReview.Contains(id))
                    Directory.Move(ofCleanup, $"{ofCleanup}.{Guid.NewGuid():N}{ToDeleteSuffix}");
            });
        }
        ForEachFolderIn(folder, ofCleanup =>
        {
            if (ofCleanup.EndsWith(ToDeleteSuffix, StringComparison.Ordinal))
                Directory.Delete(ofCleanup, recursive: true);
        });
    }

    private const string ToDeleteSuffix = ".deleted";

    // One in use is left for the next time.
    private static void ForEachFolderIn(string folder, Action<string> act)
    {
        foreach (var inside in Directory.Exists(folder) ? Directory.GetDirectories(folder) : [])
        {
            try
            {
                act(inside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    // By version too: a photo replaced at the same path is drawn again.
    private string PathFor(FileInfo photo)
    {
        var version = string.Create(CultureInfo.InvariantCulture,
            $"{photo.FullName.ToUpperInvariant()}:{photo.LastWriteTimeUtc.Ticks}:{photo.Length}");
        return Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version)))[..32] + ".jpg");
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
