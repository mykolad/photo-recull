using System.Globalization;
using System.Xml.Linq;

namespace PhotoRecull.Core;

/// <summary>What Windows notes in its event log about an app that crashed ("Application Error").</summary>
public static class CrashEvent
{
    // Some Windows versions name the values, all give them in this order.
    private const int AppName = 0;
    private const int ModuleName = 3;
    private const int ModuleVersion = 4;
    private const int ExceptionCode = 6;
    private const int FaultOffset = 7;
    private const int ProcessStartedAt = 9;

    /// <summary>
    /// "Microsoft.UI.Xaml.dll 3.3.0.0, 0xc000027b at 0x3d1a49", or null when the event is
    /// another process's: the app's name and the moment the process started tell them apart,
    /// where Windows gives a process ID again.
    /// </summary>
    public static string? FaultOf(string eventXml, string appName, DateTimeOffset processStartedAt)
    {
        var values = XElement.Parse(eventXml).Descendants().Where(e => e.Name.LocalName == "Data").Select(e => e.Value).ToList();
        if (values.Count <= ProcessStartedAt
            || !values[AppName].Equals(appName, StringComparison.OrdinalIgnoreCase)
            || Hex(values[ProcessStartedAt]) != processStartedAt.ToFileTime()
            || Hex(values[FaultOffset]) is not { } offset
            || Hex(values[ExceptionCode]) is not { } code)
            return null;
        return string.Create(CultureInfo.InvariantCulture, $"{values[ModuleName]} {values[ModuleVersion]}, 0x{code:x8} at 0x{offset:x}");
    }

    // With or without 0x, by Windows version.
    private static long? Hex(string value) =>
        long.TryParse(value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value,
            NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long number) ? number : null;
}
