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
}
