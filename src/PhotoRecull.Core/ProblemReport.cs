using System.Text;

namespace PhotoRecull.Core;

/// <summary>What a report is about; each has its own GitHub issue form and email subject.</summary>
public enum ReportTopic
{
    Bug,
    Translation,
    Idea,
}

/// <summary>Where a backup folder is, as a report names it: never its path.</summary>
public enum TargetLocation
{
    OneDrive,
    NetworkFolder,
    ThisPc,
}

/// <summary>
/// The details a problem report fills in, and the links that open it on GitHub or in the
/// user's mail app. PhotoRecull sends nothing itself: both open outside the app, showing
/// what's filled in, and the user sends it there or not.
/// </summary>
/// <remarks>
/// Only what helps find a bug and can't identify anyone: the app's version and build, the
/// Windows version, the display language, each backup folder's kind and photo choice, and how
/// the app's last run crashed, if it did.
/// Never a path, a file name, photo metadata, the Google account or anything from the
/// database. The details stay in English whatever the app's language, for the maintainer.
/// </remarks>
public sealed record ProblemReport(
    string AppVersion,
    bool IsStoreBuild,
    string WindowsVersion,
    string Language,
    IReadOnlyList<(TargetLocation Location, PhotoFilter Photos)> Targets)
{
    /// <summary>How the app's last run crashed, if it did: codes and method names.</summary>
    public string? LastCrash { get; init; }

    public const string SupportEmail = "photorecull-support@googlegroups.com";

    private const string NewIssueUrl = "https://github.com/mykolad/photo-recull/issues/new";

    public string Details
    {
        get
        {
            var targets = Targets.Count == 0
                ? "none"
                : string.Join(", ", Targets.Select(t => $"{LocationText(t.Location)} ({PhotosText(t.Photos)})"));
            return string.Join("\n",
                $"PhotoRecull {AppVersion} ({(IsStoreBuild ? "Microsoft Store" : "open source")})",
                WindowsVersion,
                $"Language: {Language}",
                $"Backup folders: {targets}")
                + (LastCrash is null ? "" : $"\nLast crash: {LastCrash}");
        }
    }

    /// <summary>
    /// GitHub's new-issue page with the topic's issue form, and the details in its "details"
    /// field. An issue form fills a field from the query parameter named after its <c>id</c>.
    /// </summary>
    public string GitHubUrl(ReportTopic topic)
    {
        var url = new StringBuilder(NewIssueUrl)
            .Append("?template=").Append(TemplateFile(topic))
            .Append("&details=").Append(Uri.EscapeDataString(Details));
        if (topic == ReportTopic.Translation)
            url.Append("&language=").Append(Uri.EscapeDataString(Language));
        return url.ToString();
    }

    /// <summary>
    /// A mailto: link to the support address: the subject says what it's about, and the body
    /// leaves room to write above the details.
    /// </summary>
    public string MailtoUrl(ReportTopic topic)
    {
        // Mail apps read line breaks in a mailto: body as CRLF (RFC 6068).
        var body = "\r\n\r\n\r\n---\r\n" + Details.Replace("\n", "\r\n", StringComparison.Ordinal);
        return $"mailto:{SupportEmail}?subject={Uri.EscapeDataString(Subject(topic))}&body={Uri.EscapeDataString(body)}";
    }

    /// <summary>"Windows 11 (10.0.26100)": Windows 11 still reports itself as 10.0, from build 22000.</summary>
    public static string WindowsVersionText(Version version) =>
        $"Windows {(version.Major == 10 && version.Build >= 22000 ? 11 : version.Major)} ({version.Major}.{version.Minor}.{version.Build})";

    /// <summary>
    /// "1.0.0" from an assembly's informational version, keeping the first 7 characters of
    /// the commit a source build adds ("1.0.0+0123abc"), so a report says which code it ran.
    /// </summary>
    public static string VersionText(string informationalVersion)
    {
        var plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        if (plus < 0)
            return informationalVersion;
        var commit = informationalVersion[(plus + 1)..];
        return informationalVersion[..plus] + (commit.Length == 0 ? "" : "+" + commit[..Math.Min(7, commit.Length)]);
    }

    private static string TemplateFile(ReportTopic topic) => topic switch
    {
        ReportTopic.Translation => "translation.yml",
        ReportTopic.Idea => "idea.yml",
        _ => "bug.yml",
    };

    private static string Subject(ReportTopic topic) => topic switch
    {
        ReportTopic.Translation => "PhotoRecull: a translation",
        ReportTopic.Idea => "PhotoRecull: an idea",
        _ => "PhotoRecull: a problem",
    };

    private static string LocationText(TargetLocation location) => location switch
    {
        TargetLocation.OneDrive => "OneDrive",
        TargetLocation.NetworkFolder => "network folder",
        _ => "folder on this PC",
    };

    private static string PhotosText(PhotoFilter photos) => photos switch
    {
        PhotoFilter.Phones => "iPhone and Android photos",
        PhotoFilter.All => "all photos",
        _ => "iPhone photos",
    };
}
