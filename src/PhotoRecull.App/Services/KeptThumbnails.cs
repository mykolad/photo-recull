using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.Core;

namespace PhotoRecull.App.Services;

// History shows a few photos of each run, but a delete takes them away and the
// thumbnail cache lasts only for the session, so those few are kept on disk first.
internal static class KeptThumbnails
{
    public const int Pixels = 88;

    // More than History shows, in case the first photos fail to delete.
    public const int KeptPerTarget = 5;

    private static string Folder => Path.Combine(AppDataPaths.Root, "RunThumbnails");

    private static string FileFor(string photoPath) =>
        Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(photoPath.ToUpperInvariant())))[..32]);

    // Off the UI thread: a slow NAS mustn't freeze the window.
    public static Task KeepAsync(IEnumerable<string> photoPaths)
    {
        var paths = photoPaths.ToList();
        return Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(Folder);
                // Reading an online-only photo would download all of it, just for History.
                foreach (var path in paths.Where(IsReadableHere))
                    if (await Thumbnails.EncodeAsync(path, Pixels) is { } encoded)
                        await File.WriteAllBytesAsync(FileFor(path), encoded);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Only History's pictures are lost.
            }
        });
    }

    // The photo where it is now, or the one kept before it was deleted.
    // Read on a worker thread; the image is made on the caller's (UI) thread.
    public static async Task<ImageSource?> LoadAsync(string path)
    {
        var encoded = await Task.Run(async () =>
            (IsReadableHere(path) ? await Thumbnails.EncodeAsync(path, Pixels) : null) ?? ReadKept(path));
        return encoded is null ? null : await Thumbnails.ToImageAsync(encoded);
    }

    // An unreachable NAS throws here rather than in the encoder.
    private static bool IsReadableHere(string path)
    {
        try
        {
            return !PhotoScanner.IsOnlineOnly(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static byte[]? ReadKept(string path)
    {
        try
        {
            var kept = FileFor(path);
            return File.Exists(kept) ? File.ReadAllBytes(kept) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
