using System.Globalization;

namespace PhotoRecull.Core.Localization;

/// <summary>
/// A .NET calendar's Windows.Globalization identifier, the name WinUI's date controls
/// take: a Thai regional format counts Buddhist years (2569 for 2026), where the app's
/// language alone would show Gregorian ones.
/// </summary>
public static class WindowsCalendar
{
    public static string IdentifierOf(Calendar calendar) => calendar switch
    {
        ThaiBuddhistCalendar => "ThaiCalendar",
        JapaneseCalendar => "JapaneseCalendar",
        KoreanCalendar => "KoreanCalendar",
        TaiwanCalendar => "TaiwanCalendar",
        HijriCalendar => "HijriCalendar",
        UmAlQuraCalendar => "UmAlQuraCalendar",
        HebrewCalendar => "HebrewCalendar",
        PersianCalendar => "PersianCalendar",
        JulianCalendar => "JulianCalendar",
        _ => "GregorianCalendar",
    };
}
