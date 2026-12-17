using System.Reflection;
using System.Runtime.InteropServices;
using PhotoRecull.Core;
using PhotoRecull.Core.Localization;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.Services;

/// <summary>Which PhotoRecull this is, for Settings and for a problem report.</summary>
internal static class AppInfo
{
    /// <summary>The Store build is the packaged, paid one; every other build is the open-source app.</summary>
    public static bool IsStoreBuild => StoreLicense.IsStoreBuild;

    /// <summary>
    /// The package's version in the Store build, which is the version the Store shows; the
    /// assembly's otherwise, with the commit a source build was made from.
    /// </summary>
    public static string Version { get; } = ReadVersion();

    public static ProblemReport CreateProblemReport()
    {
        var targets = AppServices.Database.LoadSettings().Targets
            .Select(t => (Location(t.FolderPath), t.PhotoFilter))
            .ToList();
        return new ProblemReport(
            Version,
            IsStoreBuild,
            ProblemReport.WindowsVersionText(Environment.OSVersion.Version),
            DisplayLanguage.Culture.Name,
            targets)
        {
            LastCrash = CrashNotice.LastCrash is { IsCompletedSuccessfully: true, Result: var lastCrash } ? lastCrash : null,
        };
    }

    private static TargetLocation Location(string folderPath) =>
        SyncTargets.IsInOneDrive(folderPath) ? TargetLocation.OneDrive
        : FileActions.IsNetworkFolder(folderPath) ? TargetLocation.NetworkFolder
        : TargetLocation.ThisPc;

    private static string ReadVersion()
    {
        if (IsStoreBuild)
        {
            try
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
            // No package identity: a Store build run unpackaged, as when it's debugged.
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
            }
        }
        var informational = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return informational is null ? "unknown" : ProblemReport.VersionText(informational);
    }
}
