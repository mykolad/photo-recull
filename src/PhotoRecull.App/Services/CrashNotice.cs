using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using PhotoRecull.Core;

namespace PhotoRecull.App.Services;

// What the app says about a crash the next time it starts, and puts in a problem report.
internal static partial class CrashNotice
{
    private static readonly AppSession Session = new(AppDataPaths.Root);
    private static bool _isRecorded;

    // What a report says about the crash, or null when the last run ended normally. Windows'
    // event log can take a moment to read, so it's read off the UI thread.
    public static Task<string?> LastCrash { get; private set; } = Task.FromResult<string?>(null);

    public static void StartSession()
    {
        var windowsStartedAt = DateTimeOffset.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        var crashed = Session.Start(DateTimeOffset.Now, Environment.ProcessId, AppInfo.Version, windowsStartedAt);
        if (crashed is not null)
            LastCrash = Task.Run<string?>(() => Describe(crashed));
        // Windows opens the app again after a crash, if it had run for a minute: not after a
        // hang the user ended, an update or a restart of the PC.
        _ = RegisterApplicationRestart(null, RestartNoHang | RestartNoPatch | RestartNoReboot);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception)
                Record(exception);
        };
    }

    public static void EndSession() => Session.End();

    // The same exception can pass both XAML's handler and .NET's.
    public static void Record(Exception exception)
    {
        if (_isRecorded)
            return;
        _isRecorded = true;
        Session.RecordCrash(exception);
        AppendToCrashLog(exception);
    }

    // In full, with messages: it stays on this PC.
    private static void AppendToCrashLog(Exception exception)
    {
        try
        {
            File.AppendAllText(Path.Combine(AppDataPaths.Root, "crash.log"),
                $"{DateTimeOffset.Now:O}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Describe(CrashedSession crashed)
    {
        var what = crashed.ExceptionText.Length > 0 ? crashed.ExceptionText : FaultFromEventLog(crashed) ?? "no details";
        return string.Create(CultureInfo.InvariantCulture, $"{crashed.AppVersion}, {crashed.StartedAt:yyyy-MM-dd}: {what}");
    }

    // Windows notes every crash there: "Microsoft.UI.Xaml.dll 3.3.0.0, 0xc000027b at 0x3d1a49".
    private static string? FaultFromEventLog(CrashedSession crashed)
    {
        try
        {
            var query = new EventLogQuery("Application", PathType.LogName, string.Create(CultureInfo.InvariantCulture,
                $"*[System[Provider[@Name='Application Error'] and TimeCreated[@SystemTime>='{crashed.StartedAt.UtcDateTime:O}']] and EventData[Data[@Name='ProcessId']='0x{crashed.ProcessId:x}']]"));
            using var reader = new EventLogReader(query);
            using var record = reader.ReadEvent();
            if (record is null)
                return null;
            var data = XElement.Parse(record.ToXml()).Descendants()
                .Where(e => e.Name.LocalName == "Data" && e.Attribute("Name") is not null)
                .ToDictionary(e => e.Attribute("Name")!.Value, e => e.Value);
            return $"{data["ModuleName"]} {data["ModuleVersion"]}, 0x{data["ExceptionCode"]} at 0x{data["FaultingOffset"].TrimStart('0')}";
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or KeyNotFoundException or System.Xml.XmlException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- Windows closing the app

    private const uint EndSessionMessage = 0x0016; // WM_ENDSESSION
    private static readonly SubclassProcedure EndSessionProcedure = OnWindowMessage;

    // Signing out, shutting down or an update ends the app without closing its window.
    public static void WatchForEndOfWindowsSession(IntPtr window) =>
        SetWindowSubclass(window, EndSessionProcedure, 1, 0);

    private static IntPtr OnWindowMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint data)
    {
        bool isEnding = message == EndSessionMessage && wParam != IntPtr.Zero;
        if (isEnding)
            EndSession();
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private delegate IntPtr SubclassProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr window, SubclassProcedure procedure, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private const int RestartNoHang = 2;
    private const int RestartNoPatch = 4;
    private const int RestartNoReboot = 8;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegisterApplicationRestart(string? commandLine, int flags);
}
