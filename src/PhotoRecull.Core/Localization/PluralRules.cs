using System.Globalization;

namespace PhotoRecull.Core.Localization;

/// <summary>A plural form, as Unicode CLDR names them; each language uses some of them.</summary>
public enum PluralCategory
{
    Zero,
    One,
    Two,
    Few,
    Many,
    Other,
}

/// <summary>
/// Which plural form a count takes in a language, after Unicode CLDR's rules for whole
/// numbers: English has "1 photo" and "2 photos", Ukrainian "1 фото", "3 фото" and
/// "5 фото" with the noun changing in each, Japanese only one form. A translation gives a
/// string for each form its language needs (<see cref="RequiredCategories"/>).
/// </summary>
public static class PluralRules
{
    public static PluralCategory Select(long count, CultureInfo culture)
    {
        long n = Math.Abs(count);
        long mod10 = n % 10, mod100 = n % 100;
        return RuleFor(LanguageOf(culture)) switch
        {
            Rule.Single => PluralCategory.Other,
            Rule.OneIsOne => n == 1 ? PluralCategory.One : PluralCategory.Other,
            Rule.ZeroAndOneAreOne => n <= 1 ? PluralCategory.One : PluralCategory.Other,
            Rule.RomanceMillions =>
                n == 1 ? PluralCategory.One
                : n != 0 && n % 1_000_000 == 0 ? PluralCategory.Many
                : PluralCategory.Other,
            Rule.FrenchMillions =>
                n <= 1 ? PluralCategory.One
                : n % 1_000_000 == 0 ? PluralCategory.Many
                : PluralCategory.Other,
            Rule.EastSlavic =>
                mod10 == 1 && mod100 != 11 ? PluralCategory.One
                : mod10 is >= 2 and <= 4 && mod100 is not (>= 12 and <= 14) ? PluralCategory.Few
                : PluralCategory.Many,
            Rule.Polish =>
                n == 1 ? PluralCategory.One
                : mod10 is >= 2 and <= 4 && mod100 is not (>= 12 and <= 14) ? PluralCategory.Few
                : PluralCategory.Many,
            Rule.Arabic =>
                n == 0 ? PluralCategory.Zero
                : n == 1 ? PluralCategory.One
                : n == 2 ? PluralCategory.Two
                : mod100 is >= 3 and <= 10 ? PluralCategory.Few
                : mod100 is >= 11 and <= 99 ? PluralCategory.Many
                : PluralCategory.Other,
            Rule.Hebrew =>
                n == 1 ? PluralCategory.One
                : n == 2 ? PluralCategory.Two
                : PluralCategory.Other,
            _ => PluralCategory.Other,
        };
    }

    /// <summary>
    /// The forms a translation into this language must give. <see cref="PluralCategory.Other"/>
    /// is always one of them: it's the fallback for a form a translation leaves out, such as
    /// the "many" Spanish uses only for whole millions.
    /// </summary>
    public static IReadOnlyList<PluralCategory> RequiredCategories(CultureInfo culture) => RuleFor(LanguageOf(culture)) switch
    {
        Rule.Single => [PluralCategory.Other],
        Rule.EastSlavic or Rule.Polish => [PluralCategory.One, PluralCategory.Few, PluralCategory.Many, PluralCategory.Other],
        Rule.Arabic => [PluralCategory.Zero, PluralCategory.One, PluralCategory.Two, PluralCategory.Few, PluralCategory.Many, PluralCategory.Other],
        Rule.Hebrew => [PluralCategory.One, PluralCategory.Two, PluralCategory.Other],
        _ => [PluralCategory.One, PluralCategory.Other],
    };

    private enum Rule
    {
        Single,           // Japanese, Chinese, Korean: one form.
        OneIsOne,         // English, German, Dutch, Estonian, Nordic languages: 1, and the rest.
        ZeroAndOneAreOne, // Brazilian Portuguese: 0 and 1, and the rest.
        RomanceMillions,  // Spanish, Italian, European Portuguese: 1, whole millions, the rest.
        FrenchMillions,   // French: 0 and 1, whole millions, the rest.
        EastSlavic,       // Ukrainian: 1, 21, 31…; 2–4, 22–24…; the rest.
        Polish,           // Polish: 1; 2–4, 22–24…; the rest.
        Arabic,
        Hebrew,
    }

    // A pseudo-language (qps-ploc) is English made to look foreign, so it counts as English.
    private static string LanguageOf(CultureInfo culture)
    {
        var name = culture.Name;
        if (name.StartsWith("qps-", StringComparison.OrdinalIgnoreCase))
            return "en";
        return name.Equals("pt-PT", StringComparison.OrdinalIgnoreCase) ? "pt-PT" : culture.TwoLetterISOLanguageName;
    }

    private static Rule RuleFor(string language) => language switch
    {
        "ja" or "zh" or "ko" => Rule.Single,
        "pt" => Rule.ZeroAndOneAreOne,
        "pt-PT" or "es" or "it" => Rule.RomanceMillions,
        "fr" => Rule.FrenchMillions,
        "uk" => Rule.EastSlavic,
        "pl" => Rule.Polish,
        "ar" => Rule.Arabic,
        "he" => Rule.Hebrew,
        _ => Rule.OneIsOne,
    };
}
