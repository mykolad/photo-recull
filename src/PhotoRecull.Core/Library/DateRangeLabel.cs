using System.Globalization;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Core.Library;

public static class DateRangeLabel
{
    // The patterns are translations too: German writes "6. Juli 2026".
    public static string Format(DateOnly from, DateOnly to, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        var dayMonthYear = CoreText.Strings.Get("Pattern_DayMonthYear", culture);
        if (from == to)
            return from.ToString(dayMonthYear, culture);
        var first = from.Year == to.Year ? CoreText.Strings.Get("Pattern_DayMonth", culture) : dayMonthYear;
        return CoreText.Strings.FormatIn(culture, "Date_Range", from.ToString(first, culture), to.ToString(dayMonthYear, culture));
    }

    /// <summary>One day, written as a range's ends are: "6 Jul 2026", German "6. Juli 2026".</summary>
    public static string FormatDay(DateOnly day, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        return day.ToString(CoreText.Strings.Get("Pattern_DayMonthYear", culture), culture);
    }

    public static string FormatUntilToday(DateOnly from, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        return CoreText.Strings.FormatIn(culture, "Date_RangeUntilToday", from.ToString(CoreText.Strings.Get("Pattern_DayMonthYear", culture), culture));
    }
}
