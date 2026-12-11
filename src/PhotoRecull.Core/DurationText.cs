using System.Globalization;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Core;

// Short durations between two photos: "37 s", "2 min 37 s", "1 h 5 min". Unit
// abbreviations don't change with the number in the languages we have, so each
// combination is one pattern rather than a plural.
//
// The spaces become no-break spaces, so a duration never splits across lines.
public static class DurationText
{
    public static string Format(TimeSpan duration, CultureInfo? culture = null) =>
        FormatWithSpaces(duration, culture).Replace(' ', '\u00A0');

    private static string FormatWithSpaces(TimeSpan duration, CultureInfo? culture)
    {
        var text = CoreText.Strings;
        long seconds = (long)Math.Round(duration.Duration().TotalSeconds);
        return seconds switch
        {
            < 1 => text.Get("Duration_UnderASecond", culture),
            < 60 => text.FormatIn(culture, "Duration_Seconds", seconds),
            < 3600 => text.FormatIn(culture, "Duration_MinutesSeconds", seconds / 60, seconds % 60),
            _ => text.FormatIn(culture, "Duration_HoursMinutes", seconds / 3600, seconds % 3600 / 60),
        };
    }
}
