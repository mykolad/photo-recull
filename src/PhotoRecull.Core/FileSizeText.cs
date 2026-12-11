using System.Globalization;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Core;

public static class FileSizeText
{
    // Binary units (1 KB = 1024 bytes), as File Explorer counts them. Each unit's text is
    // a translation: French writes Ko, Mo, Go.
    private const int LargestUnit = 4;

    public static string Format(long bytes, CultureInfo? culture = null)
    {
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < LargestUnit)
        {
            size /= 1024;
            unit++;
        }
        var format = unit == 0 || size >= 100 ? "0" : size >= 10 ? "0.#" : "0.##";
        var number = size.ToString(format, culture ?? CultureInfo.CurrentCulture);
        var text = CoreText.Strings;
        // Each key written out, so the test that checks keys exist can find it.
        return unit switch
        {
            0 => text.FormatIn(culture, "Size_Bytes", number),
            1 => text.FormatIn(culture, "Size_Kilobytes", number),
            2 => text.FormatIn(culture, "Size_Megabytes", number),
            3 => text.FormatIn(culture, "Size_Gigabytes", number),
            _ => text.FormatIn(culture, "Size_Terabytes", number),
        };
    }

    // A size counting up to finalBytes keeps one unit and one number of decimals all
    // the way, so the figure doesn't jump: GB from 1 GB, MB below.
    public static string FormatCountingUp(long bytes, long finalBytes, CultureInfo? culture = null)
    {
        const double Megabyte = 1024 * 1024;
        const double Gigabyte = Megabyte * 1024;
        var text = CoreText.Strings;
        return finalBytes >= Gigabyte
            ? text.FormatIn(culture, "Size_Gigabytes", (bytes / Gigabyte).ToString("0.00", culture ?? CultureInfo.CurrentCulture))
            : text.FormatIn(culture, "Size_Megabytes", (bytes / Megabyte).ToString("0.0", culture ?? CultureInfo.CurrentCulture));
    }
}
