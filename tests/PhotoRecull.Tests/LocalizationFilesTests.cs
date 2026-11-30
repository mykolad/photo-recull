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

    // The format items, whole ("0", "0:N0", "1,-5"), skipping escaped braces: a translation
    // must keep each one as English has it. "{{0}}" would show a literal {0}; "{0:C}" the
    // count as money. The string is a valid format by now (FormatProblem).
    internal static string[] Placeholders(string value)
    {
        var items = new List<string>();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] is '{' or '}' && i + 1 < value.Length && value[i + 1] == value[i])
            {
                i++;
                continue;
            }
            if (value[i] != '{')
                continue;
            int end = value.IndexOf('}', i);
            if (end < 0)
                break;
            items.Add(value[(i + 1)..end]);
            i = end;
        }
        return items.Distinct().Order(StringComparer.Ordinal).ToArray();
    }

    [Theory]
    [InlineData("{0} stays", "0")]
    [InlineData("{{0}} stays", "")]
    [InlineData("{0:C} stays", "0:C")]
    [InlineData("{1} of {0:N0}, {{x}}", "0:N0|1")]
    public void Placeholders_AreWholeAndUnescaped(string value, string expected) =>
        Assert.Equal(expected.Length == 0 ? [] : expected.Split('|'), Placeholders(value));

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
                else if (FormatProblem(key, value) is { } problem)
                    problems.Add($"{key}: {problem}");
                else if (!Placeholders(value).SequenceEqual(Placeholders(english[englishKey].Value)))
                    problems.Add($"{key} has placeholders {string.Join(",", Placeholders(value))}, English {string.Join(",", Placeholders(english[englishKey].Value))}");
                if (key.StartsWith("Pattern_", StringComparison.Ordinal) && DatePatternProblem(value, english[key].Value, culture) is { } dateProblem)
                    problems.Add($"{key}: {dateProblem}");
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

    [Theory]
    [MemberData(nameof(EnglishFiles))]
    public void EveryEnglishString_IsAValidFormat(string englishFile)
    {
        var problems = Read(Path.Combine(RepoRoot(), englishFile))
            .Select(e => FormatProblem(e.Key, e.Value.Value) is { } problem ? $"{e.Key}: {problem}" : null)
            .OfType<string>().ToList();
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // A string is given to string.Format, which throws on a stray brace: "{0} {" would
    // pass a placeholder count, then fail when shown. A date pattern isn't formatted so.
    internal static string? FormatProblem(string key, string value)
    {
        if (key.StartsWith("Pattern_", StringComparison.Ordinal))
            return null;
        try
        {
            System.Text.CompositeFormat.Parse(value);
            return null;
        }
        catch (FormatException ex)
        {
            return $"not a valid format ({ex.Message})";
        }
    }

    [Theory]
    [InlineData("Buy for {0} {")]
    [InlineData("Buy for {0")]
    [InlineData("Buy for }")]
    public void FormatProblem_CatchesAStrayBrace(string value) =>
        Assert.NotNull(FormatProblem("Purchase_BuyForPrice", value));

    [Theory]
    [InlineData("Buy for {0}")]
    [InlineData("{0:N0} photos, {{literal}}")]
    public void FormatProblem_AcceptsAValidFormat(string value) =>
        Assert.Null(FormatProblem("Purchase_BuyForPrice", value));

    // A translated date pattern may reorder and punctuate, but must still show what
    // English's shows: the day, the month (by name or number) and, if English has it, the year.
    internal static string? DatePatternProblem(string pattern, string englishPattern, CultureInfo culture)
    {
        var date = new DateTime(2026, 7, 9); // No 9 in the month or the year, so a 9 is the day.
        string text;
        try
        {
            text = date.ToString(pattern, culture);
        }
        catch (FormatException)
        {
            return "not a date pattern";
        }
        var english = date.ToString(englishPattern, CultureInfo.InvariantCulture);
        var months = new[]
        {
            culture.DateTimeFormat.GetAbbreviatedMonthName(7), culture.DateTimeFormat.GetMonthName(7),
            culture.DateTimeFormat.AbbreviatedMonthGenitiveNames[6], culture.DateTimeFormat.MonthGenitiveNames[6], "07", "7",
        }.Where(m => m.Length > 0);
        if (english.Contains('9', StringComparison.Ordinal) && !text.Contains('9', StringComparison.Ordinal))
            return "the day is missing";
        if (english.Contains("Jul", StringComparison.Ordinal) && !months.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase)))
            return "the month is missing";
        if (english.Contains("2026", StringComparison.Ordinal) && !text.Contains("2026", StringComparison.Ordinal))
            return "the year is missing";
        return null;
    }

    [Theory]
    [InlineData("d. MMM yyyy", "d MMM yyyy", "de", null)]
    [InlineData("yyyy年M月d日", "d MMM yyyy", "ja", null)]
    [InlineData("d MMMM yyyy", "d MMM yyyy", "uk", null)]
    [InlineData("MMM yyyy", "d MMM yyyy", "de", "the day is missing")]
    [InlineData("d yyyy", "d MMM yyyy", "de", "the month is missing")]
    [InlineData("d. MMM", "d MMM yyyy", "de", "the year is missing")]
    [InlineData("d. MMM", "d MMM", "de", null)]
    public void DatePatternProblem_ChecksTheDaysMonthAndYear(string pattern, string english, string language, string? expected) =>
        Assert.Equal(expected, DatePatternProblem(pattern, english, CultureInfo.GetCultureInfo(language)));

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
    // English file of its project, Core's or the app's. A lookup whose key isn't written
    // out (a variable, a condition) can't be checked, so it fails too: write each key out.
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
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                         // The XAML markup extension: its keys are the XAML's, checked there.
                         .Where(f => Path.GetFileName(f) != "Loc.cs"))
            {
                var (used, uncheckable) = KeysUsedIn(File.ReadAllText(file), isXaml: file.EndsWith(".xaml", StringComparison.Ordinal));
                foreach (var (key, isPlural) in used)
                    if (!keys.Contains(isPlural ? $"{key}_other" : key))
                        problems.Add($"{Path.GetRelativePath(root, file)}: {key} isn't in Strings.resx");
                foreach (var call in uncheckable)
                    problems.Add($"{Path.GetRelativePath(root, file)}: {call} doesn't write its key out");
            }
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // The keys a source file looks up, and the lookups whose key it doesn't write out.
    // A lookup is a call on a StringTable: AppText.Strings, CoreText.Strings, or a local
    // named text that holds one.
    internal static (List<(string Key, bool IsPlural)> Used, List<string> Uncheckable) KeysUsedIn(string source, bool isXaml)
    {
        if (isXaml)
            return (XamlKey().Matches(source).Select(m => (m.Groups[1].Value, false)).ToList(), []);
        var used = new List<(string, bool)>();
        var uncheckable = new List<string>();
        foreach (Match call in LookupCall().Matches(source))
        {
            var literal = KeyArgument().Match(source, call.Index + call.Length);
            if (literal.Success && literal.Index == call.Index + call.Length)
                used.Add((literal.Groups[1].Value, call.Groups[1].Value.StartsWith("Plural", StringComparison.Ordinal)));
            else
                uncheckable.Add(source.Substring(call.Index, Math.Min(60, source.Length - call.Index)).Split('\n')[0]);
        }
        return (used, uncheckable);
    }

    [Theory]
    [InlineData("text.Get(\"A\")", "A", false)]
    [InlineData("AppText.Strings.Format(\"A\", price)", "A", false)]
    [InlineData("text.FormatIn(culture, \"A\", number)", "A", false)]
    [InlineData("CoreText.Strings.PluralIn(culture, \"A\", count)", "A", true)]
    [InlineData("text.Plural(\"A\", count)", "A", true)]
    public void KeysUsedIn_FindsWrittenOutKeys(string source, string key, bool isPlural)
    {
        var (used, uncheckable) = KeysUsedIn(source, isXaml: false);
        Assert.Equal([(key, isPlural)], used);
        Assert.Empty(uncheckable);
    }

    [Theory]
    [InlineData("text.Get(isVideo ? \"A\" : \"B\")")]
    [InlineData("CoreText.Strings.FormatIn(culture, UnitKeys[unit], number)")]
    [InlineData("AppText.Strings.Get(key)")]
    public void KeysUsedIn_FlagsKeysItCantSee(string source)
    {
        var (used, uncheckable) = KeysUsedIn(source, isXaml: false);
        Assert.Empty(used);
        Assert.Single(uncheckable);
    }

    [Fact]
    public void KeysUsedIn_ReadsXaml() =>
        Assert.Equal([("Shell_Library", false)], KeysUsedIn("<Item Content=\"{l:Loc Key=Shell_Library}\" />", isXaml: true).Used);

    [Fact]
    public void PluralsOfAnUntranslatedLanguage_FollowEnglish()
    {
        // No Japanese or French strings yet: the text is English, and so are its forms
        // (French would put 0 with 1).
        Assert.Equal("1 stays", Core.Library.ReviewTimeline.DayCaption(1, 0, CultureInfo.GetCultureInfo("ja")));
        Assert.Equal("0 stay", Core.Library.ReviewTimeline.DayCaption(0, 0, CultureInfo.GetCultureInfo("fr")));
    }

    [Fact]
    public void Ukrainian_TakesItsThreeForms()
    {
        var uk = CultureInfo.GetCultureInfo("uk");
        Assert.Equal("21 залишається", Core.Library.ReviewTimeline.DayCaption(21, 0, uk));
        Assert.Equal("22 залишаються", Core.Library.ReviewTimeline.DayCaption(22, 0, uk));
        Assert.Equal("25 залишаються", Core.Library.ReviewTimeline.DayCaption(25, 0, uk));
    }

    [Fact]
    public void PluralsOfAnUntranslatedLanguage_FollowEnglish_AfterAnotherStringFellBackToEnglish()
    {
        // A lookup that falls back to English leaves English cached under Korean's name; the
        // check for Korean strings must not take it for them.
        var korean = CultureInfo.GetCultureInfo("ko");
        Assert.Equal("1.5 KB", Core.FileSizeText.Format(1536, korean));
        Assert.Equal("1 stays", Core.Library.ReviewTimeline.DayCaption(1, 0, korean));
    }

    [GeneratedRegex(@"\b(?:Strings|text)\.(Get|Format|FormatIn|Plural|PluralIn)\(")]
    private static partial Regex LookupCall();

    // After the call's opening bracket: an optional culture argument, then the key.
    [GeneratedRegex(@"\G(?:[A-Za-z_][A-Za-z0-9_.]*,\s*)?""([A-Za-z0-9_]+)""")]
    private static partial Regex KeyArgument();

    [GeneratedRegex(@"\{l:Loc\s+Key=([A-Za-z0-9_]+)\}")]
    private static partial Regex XamlKey();
}
