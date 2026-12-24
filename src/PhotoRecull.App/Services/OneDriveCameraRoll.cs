using Microsoft.Win32;

namespace PhotoRecull.App.Services;

// Where the OneDrive phone app puts photos on this PC: suggested in Setup when it's there.
internal static class OneDriveCameraRoll
{
    public static string FindOrEmpty() =>
        OneDriveFolders()
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder => CameraRollIn(folder!))
            .FirstOrDefault(cameraRoll => cameraRoll is not null) ?? "";

    // In Pictures, which OneDrive names in the account's language: "Фотографії\Camera Roll".
    private static string? CameraRollIn(string oneDriveFolder)
    {
        try
        {
            return new[] { Path.Combine(oneDriveFolder, "Pictures") }
                .Concat(Directory.Exists(oneDriveFolder) ? Directory.EnumerateDirectories(oneDriveFolder) : [])
                .Select(folder => Path.Combine(folder, "Camera Roll"))
                .FirstOrDefault(Directory.Exists);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The personal account first: %OneDrive% can be a work account's folder.
    private static IEnumerable<string?> OneDriveFolders()
    {
        yield return Environment.GetEnvironmentVariable("OneDriveConsumer");
        yield return PersonalFolderInRegistry();
        yield return Environment.GetEnvironmentVariable("OneDrive");
    }

    private static string? PersonalFolderInRegistry()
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
