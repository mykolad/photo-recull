using System.Diagnostics;

namespace PhotoRecull.Core;

public static class FileExplorer
{
    /// <summary>
    /// Opens the file's folder in File Explorer with the file selected. Returns true if
    /// File Explorer was started.
    /// </summary>
    public static bool ShowInFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
