using PhotoRecull.Core;

namespace PhotoRecull.Tests;

// What "Report a problem" fills in, and the GitHub and email links it opens.
public class ProblemReportTests
{
    private static readonly ProblemReport Report = new(
        "1.0.0",
        IsStoreBuild: true,
        "Windows 11 (10.0.26100)",
        "uk-UA",
        [(TargetLocation.OneDrive, PhotoFilter.IphoneOnly), (TargetLocation.NetworkFolder, PhotoFilter.All)]);

    [Fact]
    public void Details_name_the_build_windows_language_and_folder_kinds()
    {
        Assert.Equal(
            "PhotoRecull 1.0.0 (Microsoft Store)\n"
            + "Windows 11 (10.0.26100)\n"
            + "Language: uk-UA\n"
            + "Backup folders: OneDrive (iPhone photos), network folder (all photos)",
            Report.Details);
    }

    [Fact]
    public void Details_without_folders_or_from_source()
    {
        var report = Report with { IsStoreBuild = false, Targets = [] };
        Assert.StartsWith("PhotoRecull 1.0.0 (open source)\n", report.Details, StringComparison.Ordinal);
        Assert.EndsWith("Backup folders: none", report.Details, StringComparison.Ordinal);
    }

    [Fact]
    public void Details_end_with_the_last_crash()
    {
        var report = Report with { LastCrash = "1.0.0, 2026-12-17: Microsoft.UI.Xaml.dll 3.3.0.0, 0xc000027b at 0x3d1a49" };
        Assert.EndsWith("\nLast crash: 1.0.0, 2026-12-17: Microsoft.UI.Xaml.dll 3.3.0.0, 0xc000027b at 0x3d1a49", report.Details, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ReportTopic.Bug, "bug.yml")]
    [InlineData(ReportTopic.Translation, "translation.yml")]
    [InlineData(ReportTopic.Idea, "idea.yml")]
    public void GitHub_link_opens_the_topics_form_with_the_details(ReportTopic topic, string template)
    {
        var url = new Uri(Report.GitHubUrl(topic));
        Assert.Equal("https://github.com/mykolad/photo-recull/issues/new", url.GetLeftPart(UriPartial.Path));
        var query = Query(url);
        Assert.Equal(template, query["template"]);
        Assert.Equal(Report.Details, query["details"]);
        Assert.True(File.Exists(Path.Combine(RepoRoot(), ".github", "ISSUE_TEMPLATE", template)), $"No issue form {template}");
    }

    [Fact]
    public void GitHub_link_for_a_translation_fills_in_the_language()
    {
        Assert.Equal("uk-UA", Query(new Uri(Report.GitHubUrl(ReportTopic.Translation)))["language"]);
        Assert.False(Query(new Uri(Report.GitHubUrl(ReportTopic.Bug))).ContainsKey("language"));
    }

    // The forms' field ids are what the link's query parameters fill in.
    [Theory]
    [InlineData("bug.yml", "details")]
    [InlineData("translation.yml", "details")]
    [InlineData("translation.yml", "language")]
    [InlineData("idea.yml", "details")]
    public void Issue_forms_have_the_fields_the_link_fills_in(string template, string id)
    {
        var form = File.ReadAllText(Path.Combine(RepoRoot(), ".github", "ISSUE_TEMPLATE", template));
        Assert.Contains($"id: {id}\n", form.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Email_link_goes_to_support_with_a_subject_and_the_details()
    {
        var url = Report.MailtoUrl(ReportTopic.Translation);
        Assert.StartsWith("mailto:photorecull-support@googlegroups.com?", url, StringComparison.Ordinal);
        var query = Query(new Uri(url));
        Assert.Equal("PhotoRecull: a translation", query["subject"]);
        Assert.Equal("\r\n\r\n\r\n---\r\n" + Report.Details.Replace("\n", "\r\n", StringComparison.Ordinal), query["body"]);
        // Spaces as %20, not +, which some mail apps show as it is.
        Assert.DoesNotContain("+", url, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10, 0, 26100, "Windows 11 (10.0.26100)")]
    [InlineData(10, 0, 22000, "Windows 11 (10.0.22000)")]
    [InlineData(10, 0, 19045, "Windows 10 (10.0.19045)")]
    public void Windows_version(int major, int minor, int build, string expected) =>
        Assert.Equal(expected, ProblemReport.WindowsVersionText(new Version(major, minor, build, 0)));

    [Theory]
    [InlineData("1.0.0", "1.0.0")]
    [InlineData("1.0.0+0123abcdef456789", "1.0.0+0123abc")]
    [InlineData("1.2.3-beta+abc", "1.2.3-beta+abc")]
    [InlineData("1.0.0+", "1.0.0")]
    public void Version_keeps_a_short_commit(string informational, string expected) =>
        Assert.Equal(expected, ProblemReport.VersionText(informational));

    private static Dictionary<string, string> Query(Uri url) =>
        url.Query.TrimStart('?').Split('&')
            .Select(part => part.Split('=', 2))
            .ToDictionary(kv => kv[0], kv => Uri.UnescapeDataString(kv[1]));

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "PhotoRecull.slnx")))
                return dir.FullName;
        throw new DirectoryNotFoundException("PhotoRecull.slnx not found above the test's folder.");
    }
}
