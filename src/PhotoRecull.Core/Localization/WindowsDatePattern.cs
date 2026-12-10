using System.Globalization;
using System.Text;

namespace PhotoRecull.Core.Localization;

/// <summary>
/// A .NET date format, such as a culture's short date "dd/MM/yyyy", as a Windows.Globalization
/// date pattern, such as "{day.integer(2)}/{month.integer(2)}/{year.full}". WinUI's date
/// controls take only the latter, and on their own write the date for the app's language
/// (en-US: 11/1/2026), not in Windows' regional format.
/// </summary>
public static class WindowsDatePattern
{
    public static string ShortDate(CultureInfo culture) =>
        FromDotNet(culture.DateTimeFormat.ShortDatePattern, culture.DateTimeFormat.DateSeparator);

    public static string FromDotNet(string pattern, string dateSeparator)
    {
        var windows = new StringBuilder();
        for (int i = 0; i < pattern.Length;)
        {
            char c = pattern[i];
            switch (c)
            {
                case 'd' or 'M' or 'y' or 'g':
                    int run = 1;
                    while (i + run < pattern.Length && pattern[i + run] == c)
                        run++;
                    windows.Append(Field(c, run));
                    i += run;
                    break;
                case '/':
                    AppendLiteral(windows, dateSeparator);
                    i++;
                    break;
                case '\'' or '"':
                    i = AppendQuoted(windows, pattern, i);
                    break;
                case '\\' when i + 1 < pattern.Length:
                    AppendLiteral(windows, pattern[i + 1].ToString());
                    i += 2;
                    break;
                default:
                    AppendLiteral(windows, c.ToString());
                    i++;
                    break;
            }
        }
        return windows.ToString();
    }

    private static string Field(char letter, int run) => (letter, run) switch
    {
        ('d', 1) => "{day.integer}",
        ('d', 2) => "{day.integer(2)}",
        ('d', 3) => "{dayofweek.abbreviated}",
        ('d', _) => "{dayofweek.full}",
        ('M', 1) => "{month.integer}",
        ('M', 2) => "{month.integer(2)}",
        ('M', 3) => "{month.abbreviated}",
        ('M', _) => "{month.full}",
        // .NET's "y" is the year's last two digits without a leading zero. Windows can't
        // leave the zero out, so 2006 is 06 rather than 6; its one-digit form would be 6 for 2026.
        ('y', 1 or 2) => "{year.abbreviated(2)}",
        ('y', _) => "{year.full}",
        _ => "{era.abbreviated}",
    };

    // Text up to the closing quote, in which a backslash escapes the next character, as
    // in 'o\'clock'. Returns where the pattern goes on after the closing quote.
    private static int AppendQuoted(StringBuilder windows, string pattern, int openingQuote)
    {
        char quote = pattern[openingQuote];
        var text = new StringBuilder();
        int i = openingQuote + 1;
        for (; i < pattern.Length && pattern[i] != quote; i++)
        {
            if (pattern[i] == '\\' && i + 1 < pattern.Length)
                i++;
            text.Append(pattern[i]);
        }
        AppendLiteral(windows, text.ToString());
        return i + 1;
    }

    // Braces open a field in a Windows pattern, so literal ones are fields of their own.
    private static void AppendLiteral(StringBuilder windows, string text)
    {
        foreach (char c in text)
            windows.Append(c switch
            {
                '{' => "{openbrace}",
                '}' => "{closebrace}",
                _ => c.ToString(),
            });
    }
}
