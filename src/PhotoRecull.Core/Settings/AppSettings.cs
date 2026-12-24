namespace PhotoRecull.Core.Settings;

// A folder a cleanup repeats the Google Photos culls in, and what it's called.
public record TargetSettings(string Name, string FolderPath);

public record AppSettings
{
    // null means the system default browser; otherwise a value BrowserLauncher accepts.
    public string? SignInBrowser { get; init; }

    public List<TargetSettings> Targets { get; init; } = [];

    // The folder with the Google Takeout export new cleanups read; null to select the photos
    // kept in Google Photos.
    public string? TakeoutFolder { get; init; }

    public bool ShowCaptureTimesInUtc { get; init; }

    // Only used by builds without a built-in Google OAuth client (forks, local
    // development); Store builds have one baked in.
    public string? DeveloperCredentialsPath { get; init; }

    public DateTimeOffset? SetupCompletedAt { get; init; }
}
