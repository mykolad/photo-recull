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
        foreach (var (from, to) in _folders)
        {
            if (path.Equals(from, StringComparison.OrdinalIgnoreCase))
                return to;
            var inside = Path.EndsInDirectorySeparator(from) ? from : from + Path.DirectorySeparatorChar;
            if (path.StartsWith(inside, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(to, path[inside.Length..]);
        }
        return path;
    }
}
