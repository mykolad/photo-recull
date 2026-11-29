using System.Globalization;

namespace PhotoRecull.App.Localization;

/// <summary>
/// The language the app shows: Windows' display language, unless
/// <c>PHOTORECULL_UI_LANGUAGE</c> names another. That's for trying a translation, or a
/// pseudo-language, without changing Windows: <c>qps-ploc</c> shows longer, accented
/// English, to see what gets cut off; <c>qps-plocm</c> also mirrors the layout, as a
/// right-to-left language would.
/// </summary>
internal static class AppLanguage
{
    private static readonly string[] RightToLeftLanguages = ["ar", "he", "fa", "ur"];

    /// <summary>Sets the language for every thread; call it first thing, before any window.</summary>
    public static void Apply()
    {
        var requested = Environment.GetEnvironmentVariable("PHOTORECULL_UI_LANGUAGE");
        if (string.IsNullOrWhiteSpace(requested))
            return;
        try
        {
            var culture = CultureInfo.GetCultureInfo(requested.Trim());
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = culture;
        }
        catch (CultureNotFoundException)
        {
            // Not a language name: Windows' language it is.
        }
    }

    public static bool IsRightToLeft
    {
        get
        {
            var culture = CultureInfo.CurrentUICulture;
            return culture.Name.Equals("qps-plocm", StringComparison.OrdinalIgnoreCase)
                || culture.TextInfo.IsRightToLeft
                || RightToLeftLanguages.Contains(culture.TwoLetterISOLanguageName);
        }
    }
}
