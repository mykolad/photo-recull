using System.Text;
using System.Text.RegularExpressions;

namespace PhotoRecull.Tests;

/// <summary>
/// Makes English look like a longer foreign language, to show what gets cut off or
/// overlaps before any real translation exists: "Stage 3 photos" becomes
/// "[Šţåĝé 3 þĥöţöš ~~~~~~]". Placeholders such as {0:N0} stay as they are, and a date
/// pattern (a Pattern_ key) is left untouched so it still formats a date.
/// </summary>
internal static partial class PseudoLocalizer
{
    private const string Plain = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Accented = "åƀçđéƒĝĥîĵķļɱñöþǫŕšţûṽŵẋýžÅƁÇĐÉƑĜĤÎĴĶĻṀÑÖÞǪŔŠŢÛṼŴẊÝŽ";

    public static string Transform(string key, string english)
    {
        if (key.StartsWith("Pattern_", StringComparison.Ordinal))
            return english;

        var text = new StringBuilder();
        int last = 0;
        foreach (Match placeholder in Placeholder().Matches(english))
        {
            Accent(english[last..placeholder.Index], text);
            text.Append(placeholder.Value);
            last = placeholder.Index + placeholder.Length;
        }
        Accent(english[last..], text);

        // Short strings grow most in real languages: a 5-letter button can double in German.
        int visible = Placeholder().Replace(english, "").Length;
        int padding = visible <= 10 ? Math.Max(2, visible) : visible <= 20 ? visible * 6 / 10 : visible * 4 / 10;
        return $"[{text} {new string('~', padding)}]";
    }

    private static void Accent(string plain, StringBuilder into)
    {
        foreach (var c in plain)
        {
            int i = Plain.IndexOf(c, StringComparison.Ordinal);
            into.Append(i >= 0 ? Accented[i] : c);
        }
    }

    [GeneratedRegex(@"\{\d+(?:,-?\d+)?(?::[^}]*)?\}")]
    private static partial Regex Placeholder();
}
