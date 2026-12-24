using Microsoft.Win32;

namespace PhotoRecull.App.Services;

// Where the OneDrive app syncs to on this PC.
internal static class OneDriveFolders
{
    // The personal account first: %OneDrive% can be a work account's folder.
    public static IEnumerable<string> All() =>
        new[] { Personal(), Environment.GetEnvironmentVariable("OneDrive") }
            .OfType<string>().Where(folder => !string.IsNullOrWhiteSpace(folder));

    // By account, so the same one can be told on another PC.
    public static Dictionary<string, string> ByAccount()
    {
        var folders = new Dictionary<string, string>();
        if (Personal() is { Length: > 0 } personal)
            folders["Personal"] = personal;
#if DEBUG
        if (IsPretend)
            return folders;
#endif
        if (Environment.GetEnvironmentVariable("OneDriveCommercial") is { Length: > 0 } work)
            folders["Work"] = work;
        return folders;
    }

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
            using var account = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts\Personal");
            return account?.GetValue("UserFolder") as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }
}
