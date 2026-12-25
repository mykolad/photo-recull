using System.Security.Cryptography;

namespace PhotoRecull.Core.Storage;

/// <summary>Replaces a file that OneDrive can replace too, at any moment.</summary>
/// <remarks>
/// What's replaced is set aside in the same step and looked at after, so nothing that came in
/// unseen is lost: it goes back, and so does one that comes in while that's being done.
/// </remarks>
public static class WatchedFile
{
    private const int Tries = 5;

    private static IReadOnlyList<string> SetAsideFor(string path) => [path + ".replaced.tmp", path + ".returned.tmp"];

    /// <summary>Everything made beside the file, but for the one kept.</summary>
    public static IReadOnlyList<string> CompanionsOf(string path) =>
        [path + ".tmp", .. SetAsideFor(path), .. Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".recovered-*")];

    /// <summary>Keeps what a save that was cut off had set aside: it may never have been looked at.</summary>
    public static void KeepLeftovers(string path)
    {
        foreach (var leftover in SetAsideFor(path).Where(File.Exists))
            Recover(leftover, path);
    }

    // Under a name of its own, so it takes nothing else's place.
    private static void Recover(string setAside, string path) =>
        File.Move(setAside, RecoveryNameFor(path));

    public static string RecoveryNameFor(string path) => Path.Combine(Path.GetDirectoryName(path)!,
        $"{Path.GetFileNameWithoutExtension(path)}.recovered-{Guid.NewGuid():N}{Path.GetExtension(path)}");

    /// <param name="made">The new file, in the same folder.</param>
    /// <param name="expected">The revision last seen at the path, or null for no file.</param>
    /// <param name="keepAs">Where the one replaced is kept, if it is.</param>
    /// <returns>False if another revision was there: that one stays.</returns>
    public static bool TryReplace(string path, string made, string? expected, Func<string, string> revisionIn, bool keepsReplaced, string keepAs)
    {
        if (!File.Exists(path))
        {
            // Not over one that arrives right now: that fails, and the next save sees it.
            if (expected is null)
                File.Move(made, path);
            else
                File.Delete(made);
            return expected is null;
        }
        var replaced = path + ".replaced.tmp";
        var ours = HashOf(made);
        File.Replace(made, path, replaced);
        bool isExpected;
        try
        {
            isExpected = revisionIn(replaced) == expected;
        }
        catch
        {
            // Not known to be the one seen, on a full disk, say: it goes back too.
            PutBack(path, replaced, ours);
            throw;
        }
        if (!isExpected)
        {
            PutBack(path, replaced, ours);
            return false;
        }
        if (keepsReplaced)
            File.Move(replaced, keepAs, overwrite: true);
        else
            File.Delete(replaced);
        return true;
    }

    private static void PutBack(string path, string toPutBack, string lastPutThere)
    {
        var aside = path + ".returned.tmp";
        while (true)
        {
            // Whichever of the two is in hand when something fails is kept.
            var inHand = toPutBack;
            try
            {
                var puttingBack = HashOf(toPutBack);
                Swap(toPutBack, path, aside);
                if (!File.Exists(aside))
                    return;
                inHand = aside;
                if (HashOf(aside) == lastPutThere)
                {
                    File.Delete(aside);
                    return;
                }
                // A newer one came in meanwhile, so that's the one that belongs there.
                (toPutBack, aside) = (aside, toPutBack);
                lastPutThere = puttingBack;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Recover(inHand, path);
                throw;
            }
        }
    }

    public static string HashOf(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // OneDrive can hold the file for a moment, or have taken it away.
    private static void Swap(string from, string path, string aside)
    {
        for (int tried = 1; ; tried++)
        {
            try
            {
                if (File.Exists(path))
                    File.Replace(from, path, aside);
                else
                    File.Move(from, path);
                return;
            }
            catch (Exception ex) when (tried < Tries && ex is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(200);
            }
        }
    }
}
