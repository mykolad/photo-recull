using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Tests;

// The translations, read as files, so the app's are checked here too, on any OS:
// every language has the strings English has, with the same placeholders and the plural
// forms it needs; every key the code and XAML ask for exists; and the pseudo-languages
// are up to date. Set PHOTORECULL_UPDATE_PSEUDO=1 to rewrite them after changing English.
public partial class LocalizationFilesTests
{
    private static readonly string[] PseudoLanguages = ["qps-ploc", "qps-plocm"];
    private static readonly string[] PluralSuffixes = Enum.GetValues<PluralCategory>().Select(c => "_" + StringTable.Suffix(c)).ToArray();

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "PhotoRecull.slnx")))
                return dir.FullName;
        throw new DirectoryNotFoundException("PhotoRecull.slnx not found above the test's folder.");
    }

    // Each project's English Strings.resx: Core's, and the app's once it has one.
    public static TheoryData<string> EnglishFiles()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "Strings.resx", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            data.Add(Path.GetRelativePath(RepoRoot(), file));
        return data;
    }

    private static Dictionary<string, (string Value, string? Comment)> Read(string path) =>
        XDocument.Load(path).Root!.Elements("data").ToDictionary(
            d => (string)d.Attribute("name")!,
            d => ((string?)d.Element("value") ?? "", (string?)d.Element("comment")));

    private static IEnumerable<(string Language, string Path)> Translations(string english)
    {
        var dir = Path.GetDirectoryName(english)!;
        foreach (var file in Directory.EnumerateFiles(dir, "Strings.*.resx"))
            yield return (Path.GetFileNameWithoutExtension(file)["Strings.".Length..], file);
    }

    private static (string Base, string? Suffix) SplitPlural(string key)
    {
        foreach (var suffix in PluralSuffixes)
            if (key.EndsWith(suffix, StringComparison.Ordinal))
                return (key[..^suffix.Length], suffix);
        return (key, null);
    }

    private static string[] Placeholders(string value) =>
        PlaceholderPattern().Matches(value).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal).ToArray();

    [Theory]
    [MemberData(nameof(EnglishFiles))]
    public void EveryEnglishString_HasAComment(string englishFile)
    {
        var missing = Read(Path.Combine(RepoRoot(), englishFile)).Where(e => string.IsNullOrWhiteSpace(e.Value.Comment)).Select(e => e.Key).ToList();
        Assert.True(missing.Count == 0, $"Say where these appear and what they do, for translators: {string.Join(", ", missing)}");
    }

    [Theory]
    [MemberData(nameof(EnglishFiles))]
    public void EnglishPlurals_HaveOneAndOther(string englishFile)
    {
        var keys = Read(Path.Combine(RepoRoot(), englishFile)).Keys.ToHashSet();
        foreach (var key in keys)
        {
            var (baseKey, suffix) = SplitPlural(key);
            if (suffix is null)
                continue;
            Assert.Contains($"{baseKey}_one", keys);
            Assert.Contains($"{baseKey}_other", keys);
        }
    }

    [Theory]
    [MemberData(nameof(EnglishFiles))]
    public void EveryTranslation_MatchesEnglish(string englishFile)
    {
        var english = Read(Path.Combine(RepoRoot(), englishFile));
        var englishPlurals = english.Keys.Select(SplitPlural).Where(k => k.Suffix is not null).Select(k => k.Base).ToHashSet();

        foreach (var (language, path) in Translations(Path.Combine(RepoRoot(), englishFile)))
        {
            var culture = CultureInfo.GetCultureInfo(language);
            var translated = Read(path);
            var problems = new List<string>();

            foreach (var (key, (value, _)) in translated)
            {
                var (baseKey, suffix) = SplitPlural(key);
                var englishKey = suffix is null ? key : $"{baseKey}_other";
                if (suffix is not null ? !englishPlurals.Contains(baseKey) : !english.ContainsKey(key))
                    problems.Add($"{key} isn't in English");
                else if (!Placeholders(value).SequenceEqual(Placeholders(english[englishKey].Value)))
                    problems.Add($"{key} has placeholders {string.Join(",", Placeholders(value))}, English {string.Join(",", Placeholders(english[englishKey].Value))}");
                if (key.StartsWith("Pattern_", StringComparison.Ordinal) && !IsDatePattern(value, culture))
                    problems.Add($"{key} isn't a date pattern");
            }
            foreach (var key in english.Keys.Where(k => SplitPlural(k).Suffix is null))
                if (!translated.ContainsKey(key))
                    problems.Add($"{key} is missing");
            foreach (var baseKey in englishPlurals)
                foreach (var category in PluralRules.RequiredCategories(culture))
                    if (!translated.ContainsKey($"{baseKey}_{StringTable.Suffix(category)}"))
                        problems.Add($"{baseKey}_{StringTable.Suffix(category)} is missing");

            Assert.True(problems.Count == 0, $"{Path.GetFileName(path)}:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        }
    }

    private static bool IsDatePattern(string pattern, CultureInfo culture)
    {
        try
        {
            var text = new DateTime(2026, 7, 6).ToString(pattern, culture);
            return text.Contains('6', StringComparison.Ordinal) && text != pattern;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    [Theory]
    [MemberData(nameof(EnglishFiles))]
    public void PseudoLanguages_AreUpToDate(string englishFile)
    {
        var path = Path.Combine(RepoRoot(), englishFile);
        var english = XDocument.Load(path);
        foreach (var language in PseudoLanguages)
        {
            // English with each value transformed, and no comments: those are for translators.
            var pseudo = new XDocument(english.Declaration, new XElement(english.Root!.Name,
                english.Root.Elements("resheader"),
                english.Root.Elements("data").Select(data => new XElement("data",
                    data.Attributes(),
                    new XElement("value", PseudoLocalizer.Transform((string)data.Attribute("name")!, (string?)data.Element("value") ?? ""))))));
            var expected = pseudo.Declaration + Environment.NewLine + pseudo.ToString().ReplaceLineEndings("\n") + "\n";
            var pseudoPath = Path.Combine(Path.GetDirectoryName(path)!, $"Strings.{language}.resx");
            if (Environment.GetEnvironmentVariable("PHOTORECULL_UPDATE_PSEUDO") == "1")
                File.WriteAllText(pseudoPath, expected.ReplaceLineEndings("\n"));
            Assert.True(File.Exists(pseudoPath) && File.ReadAllText(pseudoPath).ReplaceLineEndings("\n") == expected.ReplaceLineEndings("\n"),
                $"{Path.GetFileName(pseudoPath)} is out of date: run the tests once with PHOTORECULL_UPDATE_PSEUDO=1.");
        }
    }

    [Fact]
    public void APseudoLanguage_IsBuiltAndLoads()
    {
        var pseudo = CultureInfo.GetCultureInfo("qps-ploc");
        Assert.StartsWith("[", Core.Library.ReviewTimeline.DayCaption(3, 0, pseudo), StringComparison.Ordinal);
        Assert.Equal("6 Jul 2026", Core.Library.DateRangeLabel.Format(new(2026, 7, 6), new(2026, 7, 6), CultureInfo.GetCultureInfo("en-GB")));
    }

    // Keys the code asks for by name: Get("Key"), Format("Key", …), Plural("Key", n),
    // FormatIn(culture, "Key", …), and {l:Loc Key=Key} in XAML. Each must be in the
    // English file of its project, Core's or the app's.
    [Fact]
    public void EveryKeyTheCodeUses_Exists()
    {
        var root = RepoRoot();
        var problems = new List<string>();
        foreach (var project in new[] { "PhotoRecull.Core", "PhotoRecull.App" })
        {
            var projectDir = Path.Combine(root, "src", project);
            var englishPath = Path.Combine(projectDir, "Localization", "Strings.resx");
            var keys = File.Exists(englishPath) ? Read(englishPath).Keys.ToHashSet() : [];

            foreach (var file in Directory.EnumerateFiles(projectDir, "*.*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var source = File.ReadAllText(file);
                var used = file.EndsWith(".xaml", StringComparison.Ordinal)
                    ? XamlKey().Matches(source).Select(m => (m.Groups[1].Value, false))
                    : CodeKey().Matches(source).Select(m => (m.Groups[2].Value, m.Groups[1].Value.StartsWith("Plural", StringComparison.Ordinal)));
                foreach (var (key, isPlural) in used)
                    if (!keys.Contains(isPlural ? $"{key}_other" : key))
                        problems.Add($"{Path.GetRelativePath(root, file)}: {key}");
            }
        }
        Assert.True(problems.Count == 0, $"Not in Strings.resx:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    [GeneratedRegex(@"\{(\d+)(?:,-?\d+)?(?::[^}]*)?\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"\b(Get|Format|FormatIn|Plural|PluralIn)\((?:[A-Za-z_.]+,\s*)?""([A-Za-z0-9_]+)""")]
    private static partial Regex CodeKey();

    [GeneratedRegex(@"\{l:Loc\s+Key=([A-Za-z0-9_]+)\}")]
    private static partial Regex XamlKey();
}
