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

    public static async Task<ImageSource?> LoadAsync(string photoPath)
    {
        var cached = Path.Combine(Folder, KeyOf(photoPath) + ".jpg");
        var encoded = await Task.Run(() => ReadOrNull(cached));
        if (encoded is null)
        {
            // Off the UI thread: a network drive that's gone can take a while to say so.
            if (!await Task.Run(() => IsOnThisPc(photoPath)))
                return null;
            encoded = await Thumbnails.EncodeAsync(photoPath, CoverPixels);
            if (encoded is null)
                return null;
            await Task.Run(() => TryWrite(cached, encoded));
        }
        return await Thumbnails.ToImageAsync(encoded);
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
        if (!Directory.Exists(Folder))
            return;
        foreach (var file in Directory.EnumerateFiles(Folder))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // One in use is left for next time.
            }
        }
    }

    private static string KeyOf(string photoPath) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(photoPath.ToUpperInvariant())))[..32];

    private static bool IsOnThisPc(string path)
    {
        try
        {
            return (File.GetAttributes(path) & NotOnThisPc) == 0;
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
