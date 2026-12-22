using System.Text.Json.Serialization;
using PhotoRecull.Core.Library;

namespace PhotoRecull.Core.Settings;

// A folder a cleanup repeats the Google Photos culls in, and what it's called.
public record TargetSettings(string Name, string FolderPath)
{
    // Which photos a cleanup considers. Settings saved before there was a choice
    // have only OnlyIphonePhotos: on is iPhone photos, off is all photos.
    public PhotoFilter? Photos { get; init; }

    // Kept beside Photos for settings saved before it, and so a version from before
    // reads a newer setting as close as it can (phones read as all photos).
    public bool OnlyIphonePhotos { get; init; } = true;

    [JsonIgnore]
    public PhotoFilter PhotoFilter => Photos ?? (OnlyIphonePhotos ? PhotoFilter.IphoneOnly : PhotoFilter.All);

    public TargetSettings WithPhotoFilter(PhotoFilter filter) =>
        this with { Photos = filter, OnlyIphonePhotos = filter == PhotoFilter.IphoneOnly };
}

public record AppSettings
{
    // null means the system default browser; otherwise a value BrowserLauncher accepts.
    public string? SignInBrowser { get; init; }

    public List<TargetSettings> Targets { get; init; } = [];

    // The folder with the Google Takeout export new cleanups read; null to select the photos
    // kept in Google Photos.
    public string? TakeoutFolder { get; init; }

    public bool ShowCaptureTimesInUtc { get; init; }

    public ReviewFilter ReviewFilter { get; init; }

    // Only used by builds without a built-in Google OAuth client (forks, local
    // development); Store builds have one baked in.
    public string? DeveloperCredentialsPath { get; init; }

    public DateTimeOffset? SetupCompletedAt { get; init; }
}
