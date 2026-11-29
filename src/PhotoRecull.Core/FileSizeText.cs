using System.Globalization;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Core;

public static class FileSizeText
{
    // Binary units (1 KB = 1024 bytes), as File Explorer counts them. Each unit's text is
    // a translation: French writes Ko, Mo, Go.
    private static readonly string[] UnitKeys = ["Size_Bytes", "Size_Kilobytes", "Size_Megabytes", "Size_Gigabytes", "Size_Terabytes"];

    public static string Format(long bytes, CultureInfo? culture = null)
    {
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < UnitKeys.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        var format = unit == 0 || size >= 100 ? "0" : size >= 10 ? "0.#" : "0.##";
        return CoreText.Strings.FormatIn(culture, UnitKeys[unit], size.ToString(format, culture ?? CultureInfo.CurrentCulture));
    }
}
