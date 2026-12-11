using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml.Media;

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

    public static async Task KeepAsync(IEnumerable<string> photoPaths)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            foreach (var path in photoPaths)
                if (await Thumbnails.EncodeAsync(path, Pixels) is { } encoded)
                    await File.WriteAllBytesAsync(FileFor(path), encoded);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only History's pictures are lost.
        }
    }

    // The photo where it is now, or the one kept before it was deleted.
    public static async Task<ImageSource?> LoadAsync(string path)
    {
        if (await Thumbnails.LoadAsync(path, Pixels) is { } image)
            return image;
        try
        {
            var kept = FileFor(path);
            return File.Exists(kept) ? await Thumbnails.ToImageAsync(await File.ReadAllBytesAsync(kept)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
