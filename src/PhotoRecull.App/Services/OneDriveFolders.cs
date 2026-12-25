using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace PhotoRecull.App.Services;

// Where the OneDrive app syncs to on this PC.
internal static class OneDriveFolders
{
    private const string AccountsKey = @"Software\Microsoft\OneDrive\Accounts";

    // The personal account first: %OneDrive% can be a work account's folder.
    // A pretend one is the only one, even while it's missing.
    public static IEnumerable<string> All() =>
#if DEBUG
        IsPretend ? [Personal()!] :
#endif
        new[] { Personal(), Environment.GetEnvironmentVariable("OneDrive") }
            .OfType<string>().Where(folder => !string.IsNullOrWhiteSpace(folder));

    // A throwaway library never meets the backup of the user's own one.
    public static string? ForBackup() =>
#if DEBUG
        AppDataPaths.IsThrowaway && !IsPretend ? null :
#endif
        All().FirstOrDefault(Directory.Exists);

    // By account, so the same one can be told on another PC: two work accounts are never
    // taken for each other. One without an id is left out, and its folders are asked about.
    public static Dictionary<string, string> ByAccount()
    {
        var folders = new Dictionary<string, string>();
#if DEBUG
        if (IsPretend)
        {
            folders["Pretend"] = Personal()!;
            return folders;
        }
#endif
        try
        {
            using var accounts = Registry.CurrentUser.OpenSubKey(AccountsKey);
            foreach (var name in accounts?.GetSubKeyNames() ?? [])
            {
                using var account = accounts!.OpenSubKey(name);
                if (account?.GetValue("cid") is string { Length: > 0 } id && account.GetValue("UserFolder") is string { Length: > 0 } folder)
                    folders[Scrambled(id)] = folder;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Known by none, then.
        }
        return folders;
    }

    // Enough to compare: the backup doesn't need to hold the account's id itself.
    private static string Scrambled(string accountId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accountId.ToUpperInvariant())))[..16];

    private static string? Personal()
    {
#if DEBUG
        if (IsPretend)
            return Environment.GetEnvironmentVariable(PretendFolderVariable);
#endif
        return Environment.GetEnvironmentVariable("OneDriveConsumer") is { Length: > 0 } folder ? folder : PersonalInRegistry();
    }

#if DEBUG
    // Set to try the library's backup without the real OneDrive.
    private const string PretendFolderVariable = "PHOTORECULL_DEBUG_ONEDRIVE";

    private static bool IsPretend => Environment.GetEnvironmentVariable(PretendFolderVariable) is { Length: > 0 };
#endif

    private static string? PersonalInRegistry()
    {
        try
        {
            using var account = Registry.CurrentUser.OpenSubKey(AccountsKey + @"\Personal");
            return account?.GetValue("UserFolder") as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
