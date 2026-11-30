using System.Globalization;
using System.Reflection;
using System.Resources;

namespace PhotoRecull.Core.Localization;

/// <summary>
/// The text of one assembly's <c>Strings.resx</c>, in the user's language.
///
/// Words come in <see cref="CultureInfo.CurrentUICulture"/> (Windows' display language,
/// or the one <c>PHOTORECULL_UI_LANGUAGE</c> sets); numbers in the strings are written in
/// <see cref="CultureInfo.CurrentCulture"/>'s regional format, as Windows does. A method
/// given a culture uses it for both. A key with no translation falls back to English, so
/// a half-translated language still shows every string.
///
/// A count's string has one key per plural form, <c>Key_one</c>, <c>Key_few</c>,
/// <c>Key_other</c> and so on (see <see cref="PluralRules"/>), with the count as
/// <c>{0}</c>.
/// </summary>
public sealed class StringTable(string baseName, Assembly assembly)
{
    private readonly ResourceManager _resources = new(baseName, assembly);

    // Only asks whether a language has its own strings, never falls back. The main manager
    // caches English under each language it fell back from, so it can't tell.
    private readonly ResourceManager _ownStrings = new(baseName, assembly);

    public string Get(string key, CultureInfo? culture = null) =>
        _resources.GetString(key, culture ?? CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"No string {key} in {_resources.BaseName}.");

    public string Format(string key, params object?[] args) => FormatIn(null, key, args);

    public string FormatIn(CultureInfo? culture, string key, params object?[] args) =>
        string.Format(culture ?? CultureInfo.CurrentCulture, Get(key, culture), args);

    /// <summary>The string for <paramref name="count"/>'s plural form; the count is <c>{0}</c>, then <paramref name="args"/>.</summary>
    public string Plural(string key, long count, params object?[] args) => PluralIn(null, key, count, args);

    public string PluralIn(CultureInfo? culture, string key, long count, params object?[] args)
    {
        // The forms follow the language the text is in: a language with no translation of
        // this string shows English, so it takes English's forms ("1 stays", not "1 stay").
        var language = LanguageOf($"{key}_{Suffix(PluralCategory.Other)}", culture ?? CultureInfo.CurrentUICulture);
        var category = PluralRules.Select(count, language);
        var template = _resources.GetString($"{key}_{Suffix(category)}", language)
            ?? Get($"{key}_{Suffix(PluralCategory.Other)}", language);
        return string.Format(culture ?? CultureInfo.CurrentCulture, template, [count, .. args]);
    }

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    // The nearest of the culture and its parents (uk-UA, then uk) that has the string;
    // English when only Strings.resx, which is English, has it.
    private CultureInfo LanguageOf(string key, CultureInfo requested)
    {
        for (var culture = requested; !culture.Equals(CultureInfo.InvariantCulture); culture = culture.Parent)
            if (_ownStrings.GetResourceSet(culture, createIfNotExists: true, tryParents: false)?.GetString(key) is not null)
                return culture;
        return English;
    }

    public static string Suffix(PluralCategory category) => category.ToString().ToLowerInvariant();
}

/// <summary>Core's own user-facing text: <c>Localization/Strings.resx</c>.</summary>
internal static class CoreText
{
    public static readonly StringTable Strings = new("PhotoRecull.Core.Localization.Strings", typeof(CoreText).Assembly);
}
