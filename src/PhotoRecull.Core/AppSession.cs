using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PhotoRecull.Core;

/// <summary>A run of the app that ended by itself. ExceptionText is empty when nothing caught it.</summary>
public sealed record CrashedSession(DateTimeOffset StartedAt, int ProcessId, string AppVersion, string ExceptionText);

/// <summary>
/// Tells, the next time the app starts, that it crashed: a file is there from its start to its
/// normal end. A crash outside .NET, as in WinUI, ends the app without running any of its
/// code, so nothing can be said or logged at the time.
/// </summary>
public sealed class AppSession(string dataFolder)
{
    // A report's details travel in a link, which browsers and mail apps limit.
    private const int MaxExceptionLength = 1500;

    private readonly string _file = Path.Combine(dataFolder, "session.txt");

    /// <summary>Notes the start, and gives the run before it when that one crashed.</summary>
    public CrashedSession? Start(DateTimeOffset now, int processId, string appVersion, DateTimeOffset windowsStartedAt)
    {
        try
        {
            var crashed = ReadIfCrashed(windowsStartedAt);
            Directory.CreateDirectory(dataFolder);
            File.WriteAllLines(_file, [now.ToString("O", CultureInfo.InvariantCulture), processId.ToString(CultureInfo.InvariantCulture), appVersion]);
            return crashed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Notes the exception that's ending the app.</summary>
    public void RecordCrash(Exception exception)
    {
        try
        {
            File.AppendAllText(_file, TextOf(exception) + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next start still tells that it crashed, only not how.
        }
    }

    /// <summary>The app closed as it should, or Windows is closing it.</summary>
    public void End()
    {
        try
        {
            File.Delete(_file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private CrashedSession? ReadIfCrashed(DateTimeOffset windowsStartedAt)
    {
        if (!File.Exists(_file))
            return null;
        var lines = File.ReadAllLines(_file);
        if (lines.Length < 3
            || !DateTimeOffset.TryParseExact(lines[0], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startedAt)
            || !int.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out int processId))
            return null;
        var exceptionText = string.Join("\n", lines[3..]).Trim();
        // Windows started again since: more likely a power cut than a crash.
        if (exceptionText.Length == 0 && startedAt < windowsStartedAt)
            return null;
        return new CrashedSession(startedAt, processId, lines[2], exceptionText);
    }

    /// <summary>
    /// The exception as a report may carry it: types, codes and methods. Never the message,
    /// which can name a file, nor source paths.
    /// </summary>
    public static string TextOf(Exception exception)
    {
        var text = new StringBuilder();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            text.Append(current == exception ? "" : "caused by ")
                .Append(current.GetType().FullName)
                .Append(CultureInfo.InvariantCulture, $" (0x{current.HResult:X8})\n")
                .Append(new StackTrace(current, fNeedFileInfo: false).ToString().ReplaceLineEndings("\n"));
        }
        return text.Length <= MaxExceptionLength ? text.ToString().TrimEnd() : text.ToString(0, MaxExceptionLength) + "…";
    }
}
