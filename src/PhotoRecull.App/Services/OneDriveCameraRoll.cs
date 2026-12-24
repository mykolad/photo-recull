namespace PhotoRecull.App.Services;

// Where the OneDrive phone app puts photos on this PC: suggested in Setup when it's there.
internal static class OneDriveCameraRoll
{
    public static string FindOrEmpty() =>
        OneDriveFolders.All()
            .Select(CameraRollIn)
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
}
