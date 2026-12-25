namespace PhotoRecull.Core.Storage;

// Where folders of one PC are on another, for the paths in a library restored there.
public sealed class MovedFolders
{
    private readonly List<(string From, string To)> _folders;

    public MovedFolders(IEnumerable<KeyValuePair<string, string>> folders) =>
        _folders = folders
            .Select(f => (From: Path.TrimEndingDirectorySeparator(f.Key), To: Path.TrimEndingDirectorySeparator(f.Value)))
            .Where(f => f.From.Length > 0 && !f.From.Equals(f.To, StringComparison.OrdinalIgnoreCase))
            // The closest folder decides for what's inside it.
            .OrderByDescending(f => f.From.Length)
            .ToList();

    public bool IsEmpty => _folders.Count == 0;

    public string PathNow(string path)
    {
        if (FolderOf(path) is not { } folder)
            return path;
        return path.Length <= folder.From.Length ? folder.To
            : Path.Combine(folder.To, path[folder.From.Length..].TrimStart(Path.DirectorySeparatorChar));
    }

    // From where the folders are now to where they were.
    public MovedFolders Reversed() => new(_folders.Select(f => KeyValuePair.Create(f.To, f.From)));

    // The moves that can be taken back and made again with each of the paths ending up where
    // it is now, so no two of them ever become one. A folder that was missing here and has
    // since been used is one that can't.
    public static Dictionary<string, string> ThatCanBeTakenBack(IReadOnlyDictionary<string, string> folders, IReadOnlyCollection<string> paths)
    {
        var kept = new MovedFolders(folders);
        while (!kept.IsEmpty)
        {
            var back = kept.Reversed();
            if (paths.FirstOrDefault(p => !kept.PathNow(back.PathNow(p)).Equals(p, StringComparison.OrdinalIgnoreCase)) is not { } lost)
                break;
            var inTheWay = kept.FolderOf(back.PathNow(lost));
            kept = new MovedFolders(kept._folders.Where(f => f != inTheWay).Select(f => KeyValuePair.Create(f.From, f.To)));
        }
        return kept._folders.ToDictionary(f => f.From, f => f.To, StringComparer.OrdinalIgnoreCase);
    }

    private (string From, string To)? FolderOf(string path)
    {
        foreach (var folder in _folders)
            if (IsSameOrInside(path, folder.From))
                return folder;
        return null;
    }

    // As the paths are written: they can be another PC's.
    internal static bool IsSameOrInside(string path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            && (path.Length == folder.Length || Path.EndsInDirectorySeparator(folder) || path[folder.Length] == Path.DirectorySeparatorChar);
}
