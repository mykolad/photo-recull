using System.Globalization;

namespace PhotoRecull.Core.Localization;

/// <summary>
/// The culture to write words in: day and month names, as in "Mon 6 Jul". They're text,
/// so they follow the app's language (<see cref="CultureInfo.CurrentUICulture"/>), like
/// the strings around them, where numbers follow the regional format (CurrentCulture).
/// </summary>
public static class DisplayLanguage
{
    public static CultureInfo Culture => CultureInfo.CurrentUICulture;
}
