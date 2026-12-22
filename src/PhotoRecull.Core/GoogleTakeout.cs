using System.IO.Compression;
using System.Text.Json;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Core;

/// <summary>How many files of one type an export holds: "HEIC", 5012.</summary>
public sealed record TakeoutFileType(string Name, int Count);

/// <summary>
/// Something of the export that couldn't be read: one photo's .json, or a whole .zip or
/// folder that wasn't available.
/// </summary>
public sealed record TakeoutProblem(string Name, string Reason, bool IsWholeSource);

/// <summary>What a Google Takeout export says Google Photos holds, and what was read to tell.</summary>
public sealed record TakeoutRead(List<DateTimeOffset> Timestamps, int SidecarsRead, int Trashed)
{
    /// <summary>The photos and videos in Google Photos' folder, by type, the most first.</summary>
    public IReadOnlyList<TakeoutFileType> PhotosAndVideos { get; init; } = [];

    /// <summary>The .json files in it: one per photo, and the albums' own.</summary>
    public int JsonFiles { get; init; }

    /// <summary>Everything else in it, by type: not a photo, a video or a .json, so skipped.</summary>
    public IReadOnlyList<TakeoutFileType> SkippedTypes { get; init; } = [];

    /// <summary>Files of other Google products in the same export: not looked at any further.</summary>
    public int OtherProductsFiles { get; init; }

    /// <summary>
    /// What couldn't be read. Any photo in it is missing from <see cref="Timestamps"/>, so its
    /// copies in a backup look deleted: never go on without the user's word.
    /// </summary>
    public IReadOnlyList<TakeoutProblem> Problems { get; init; } = [];

    public int FilesAnalyzed => PhotosAndVideos.Sum(t => t.Count) + JsonFiles + SkippedTypes.Sum(t => t.Count);
}

/// <summary>
/// Reads the capture times of every photo in a Google Takeout export of Google Photos, in
/// place of picking the photos you kept in the Photos Picker. Takeout writes a JSON sidecar
/// next to each photo and video; its <c>photoTakenTime</c> is the capture time in UTC, to the
/// second, as the Picker gives it. An export is a set of .zip files (read without
/// extracting), a folder with those files, or the folder they were extracted to.
///
/// Takeout is a snapshot: a photo deleted from Google Photos after the export still counts
/// as kept. That only ever keeps a copy, never removes one. For the same reason, anything
/// that could leave a photo out is a <see cref="TakeoutProblem"/>, to retry or to skip
/// knowingly: a .zip or folder that isn't available, a .json that can't be read, or a
/// sidecar whose capture time can't be. Other Google products' files in the same export hold
/// no photos, so theirs are no problem.
/// </summary>
public sealed class GoogleTakeout
{
    private readonly List<Source> _sources;

    /// <summary>
    /// Every .zip file and folder of the export; a folder is read with its subfolders, and
    /// with the .zip files right in it.
    /// </summary>
    public GoogleTakeout(IEnumerable<string> paths) => _sources = [.. paths.Select(path => new Source(path))];

    /// <summary>
    /// Reads what hasn't been read yet: the whole export the first time, then only the .zip
    /// files and folders that had a problem. Each of those is read again from its start, so
    /// one that broke off part-way never counts twice, or by half.
    /// </summary>
    /// <exception cref="FileNotFoundException">A file that's no .zip was chosen.</exception>
    public TakeoutRead Read(CancellationToken cancellationToken = default)
    {
        // Chosen by mistake, such as a .tgz: no retry would help. One that isn't there at all
        // can be a network drive that's gone for a moment, so that's a problem to retry.
        foreach (var path in _sources.Select(s => s.Path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsZip(path) && File.Exists(path))
                throw new FileNotFoundException(CoreText.Strings.Format("Takeout_NotAnExport", path), path);
        }

        AddZipsInFolders(cancellationToken);
        var isPhotosFolder = PhotosFolders();
        foreach (var source in _sources.Where(s => s.Contents is null || s.Contents.ProblemsIn(isPhotosFolder).Any()).ToList())
        {
            // Here too: one on a drive that's gone fails before its first file, each slowly.
            cancellationToken.ThrowIfCancellationRequested();
            source.Contents = ReadSource(source.Path, cancellationToken);
        }
        return Combine();
    }

    // Only the ones right in a folder: further in, a .zip can be a file kept in Google Drive.
    private void AddZipsInFolders(CancellationToken cancellationToken)
    {
        foreach (var folder in _sources.Where(s => !s.HasZipsAdded).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (Directory.Exists(folder.Path))
                    _sources.AddRange(ZipsIn(folder.Path)
                        .Where(zip => !_sources.Exists(s => s.Path.Equals(zip, StringComparison.OrdinalIgnoreCase)))
                        .Select(zip => new Source(zip)));
                else if (!File.Exists(folder.Path))
                    continue;
                folder.HasZipsAdded = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Reading the folder tells what's wrong, and a retry looks for its .zip files again.
            }
        }
    }

    /// <summary>The .zip files right in a folder, by name.</summary>
    public static IReadOnlyList<string> ZipsIn(string folder) =>
        [.. Directory.EnumerateFiles(folder).Where(IsZip).Order(StringComparer.OrdinalIgnoreCase)];

    private TakeoutRead Combine()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var timestamps = new List<DateTimeOffset>();
        var contents = _sources.Select(s => s.Contents!).ToList();
        var isPhotosFolder = PhotosFolders();
        var sidecars = contents.SelectMany(c => c.Sidecars)
            .Where(s => s.TakenAt is not null && (s.ProductFolder == RightInTakeout || isPhotosFolder(s.ProductFolder)))
            .ToList();
        // An album's folder can hold its own copy of a photo and its sidecar: the same item,
        // with the same Google Photos link, counts once. Without a link every sidecar counts,
        // which can only keep more.
        foreach (var sidecar in sidecars.Where(s => !s.IsTrashed))
        {
            if (sidecar.Url is null || seen.Add(sidecar.Url))
                timestamps.Add(sidecar.TakenAt!.Value);
        }

        var types = contents.SelectMany(c => c.FileCounts)
            .Where(c => isPhotosFolder(c.Key.ProductFolder))
            .GroupBy(c => c.Key.Extension, c => c.Value, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Extension: g.Key, Count: g.Sum()))
            .OrderByDescending(t => t.Count).ThenBy(t => t.Extension, StringComparer.Ordinal)
            .ToList();
        static TakeoutFileType Named((string Extension, int Count) type) =>
            new(type.Extension.TrimStart('.').ToUpperInvariant(), type.Count);

        return new TakeoutRead(timestamps, sidecars.Count, sidecars.Count(s => s.IsTrashed))
        {
            PhotosAndVideos = [.. types.Where(t => PhotoScanner.IsPhotoOrVideo(t.Extension)).Select(Named)],
            JsonFiles = types.Where(t => IsJson(t.Extension)).Sum(t => t.Count),
            SkippedTypes = [.. types.Where(t => !PhotoScanner.IsPhotoOrVideo(t.Extension) && !IsJson(t.Extension)).Select(Named)],
            OtherProductsFiles = contents.SelectMany(c => c.FileCounts).Where(c => !isPhotosFolder(c.Key.ProductFolder)).Sum(c => c.Value),
            Problems = [.. contents.SelectMany(c => c.ProblemsIn(isPhotosFolder))],
        };
    }

    // Google Photos' folder is named in the export's language ("Google Фото"), so it's told
    // by what's in it: sidecars linking to Google Photos. Maps' folder has sidecars too, of
    // the photos added to places, without a link. Where none links, any folder with sidecars
    // could be it, or with .json files that can't be read: all of its sidecars may be
    // damaged. One .zip can hold only the damaged ones, so the whole export tells. A file
    // whose product can't be told could be Google Photos'.
    private Predicate<string> PhotosFolders()
    {
        var sidecars = _sources.SelectMany(s => s.Contents?.Sidecars ?? []).ToList();
        var linked = sidecars.Where(s => s.LinksToGooglePhotos).ToList();
        // Moved out of its place, so its name tells nothing about the other files. Renamed
        // "Takeout", its albums would even pass for products, and one album's damaged files
        // for another product's.
        if (linked.Exists(s => !s.IsWhereTakeoutPutsPhotos))
            return _ => true;
        var folders = linked.Select(s => s.ProductFolder).ToList();
        if (folders.Count == 0)
            folders = [.. sidecars.Select(s => s.ProductFolder),
                .. _sources.SelectMany(s => s.Contents?.Problems ?? []).Select(p => p.ProductFolder)];
        return new HashSet<string>(folders.Append(UnknownProduct), StringComparer.OrdinalIgnoreCase).Contains;
    }

    private const string UnknownProduct = "";

    // Takeout's own files, such as its index page; but a .json there can be in an album named
    // "Takeout", so that one counts as a photo's.
    private const string RightInTakeout = "/";

    // "Google Photos" of Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json. The last
    // "Takeout" counts, as an export can be extracted below a folder named so too.
    private static (string Folder, bool IsWhereTakeoutPutsPhotos) ProductFolderOf(string path)
    {
        var parts = path.Split('/', '\\');
        var folders = parts[..^1];
        int takeout = Array.FindLastIndex(folders, p => p.Equals("Takeout", StringComparison.OrdinalIgnoreCase));
        if (takeout < 0)
            return (UnknownProduct, false);
        int levelsBelow = parts.Length - 1 - takeout;
        return (levelsBelow >= 2 ? parts[takeout + 1] : RightInTakeout, levelsBelow == 3);
    }

    private sealed class Source(string path)
    {
        public string Path { get; } = path;
        public SourceContents? Contents { get; set; }
        public bool HasZipsAdded { get; set; }
    }

    private sealed class SourceContents
    {
        public List<Sidecar> Sidecars { get; } = [];
        public Dictionary<(string ProductFolder, string Extension), int> FileCounts { get; } = [];
        public List<(string ProductFolder, TakeoutProblem Problem)> Problems { get; } = [];

        public IEnumerable<TakeoutProblem> ProblemsIn(Predicate<string> isPhotosFolder) =>
            Problems.Where(p => p.ProductFolder == RightInTakeout || isPhotosFolder(p.ProductFolder)).Select(p => p.Problem);

        public static SourceContents Unavailable(string path, string reason) =>
            new() { Problems = { (UnknownProduct, new TakeoutProblem(path, reason, IsWholeSource: true)) } };
    }

    private static SourceContents ReadSource(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (IsZip(path) && !Directory.Exists(path))
                return ReadZip(path, cancellationToken);
            return ReadFolder(path, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return SourceContents.Unavailable(path, ex.Message);
        }
    }

    private static SourceContents ReadZip(string path, CancellationToken cancellationToken)
    {
        var contents = new SourceContents();
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool isFolder = entry.FullName.EndsWith('/');
            if (isFolder)
                continue;
            // An IOException is the .zip's own (the network drive is gone), so it ends the
            // read of this .zip: the entries after it would only fail too.
            AddFile(contents, entry.FullName, $"{Path.GetFileName(path)} › {entry.FullName}", entry.Open, isIOErrorForThisFileOnly: () => false);
        }
        return contents;
    }

    private static SourceContents ReadFolder(string path, CancellationToken cancellationToken)
    {
        var contents = new SourceContents();
        var everyFile = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 };
        foreach (var file in Directory.EnumerateFiles(path, "*", everyFile))
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool isReadAsZip = IsZip(file) && !Path.GetRelativePath(path, file).Contains(Path.DirectorySeparatorChar);
            if (isReadAsZip)
                continue;
            AddFile(contents, file, file, () => File.OpenRead(file), isIOErrorForThisFileOnly: () => Directory.Exists(path));
        }
        return contents;
    }

    private static void AddFile(SourceContents contents, string path, string name, Func<Stream> open, Func<bool> isIOErrorForThisFileOnly)
    {
        var (productFolder, isWhereTakeoutPutsPhotos) = ProductFolderOf(path);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var type = (productFolder, extension);
        contents.FileCounts[type] = contents.FileCounts.GetValueOrDefault(type) + 1;
        if (!IsJson(extension))
            return;
        try
        {
            using var json = open();
            if (ReadSidecar(json, productFolder, isWhereTakeoutPutsPhotos) is { } sidecar)
                contents.Sidecars.Add(sidecar);
        }
        catch (Exception ex) when (ex is InvalidDataException or UnauthorizedAccessException || (ex is IOException && isIOErrorForThisFileOnly()))
        {
            contents.Problems.Add((productFolder, new TakeoutProblem(name, ex.Message, IsWholeSource: false)));
        }
    }

    private static bool IsZip(string path) => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private static bool IsJson(string extension) => extension.Equals(".json", StringComparison.OrdinalIgnoreCase);

    // TakenAt: null without a capture time. It has nothing to match by, but its link still
    // tells which folder is Google Photos'.
    private sealed record Sidecar(string ProductFolder, bool IsWhereTakeoutPutsPhotos, DateTimeOffset? TakenAt, string? Url, bool IsTrashed)
    {
        public bool LinksToGooglePhotos { get; } =
            Uri.TryCreate(Url, UriKind.Absolute, out var link) && link.Host.Equals("photos.google.com", StringComparison.OrdinalIgnoreCase);
    }

    // Null for JSON that isn't a photo's sidecar: one with no photoTakenTime, such as an
    // album's metadata.json or Takeout's own files. JSON that can't be read, or a
    // photoTakenTime that can't, throws: that photo would otherwise be left out, and its
    // copies in the backups would look deleted.
    private static Sidecar? ReadSidecar(Stream json, string productFolder, bool isWhereTakeoutPutsPhotos)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(CoreText.Strings.Get("Takeout_InvalidJson"), ex);
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("photoTakenTime", out var taken))
                return null;
            if (taken.ValueKind != JsonValueKind.Object
                || !taken.TryGetProperty("timestamp", out var timestamp)
                || !TryReadSeconds(timestamp, out long seconds))
                throw new InvalidDataException(CoreText.Strings.Get("Takeout_UnreadableCaptureTime"));
            // Zero is Takeout's "no capture time".
            DateTimeOffset? takenAt = seconds == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(seconds);
            string? url = root.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String && u.GetString() is { Length: > 0 } link ? link : null;
            bool isTrashed = root.TryGetProperty("trashed", out var trashed) && trashed.ValueKind == JsonValueKind.True;
            return new Sidecar(productFolder, isWhereTakeoutPutsPhotos, takenAt, url, isTrashed);
        }
    }

    // Takeout writes the seconds as a string ("1695123456"); a number is read too. Before
    // 1970 they're negative. Out of DateTimeOffset's range counts as unreadable.
    private static bool TryReadSeconds(JsonElement value, out long seconds)
    {
        seconds = 0;
        bool read = value.ValueKind switch
        {
            JsonValueKind.String => long.TryParse(value.GetString(), System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out seconds),
            JsonValueKind.Number => value.TryGetInt64(out seconds),
            _ => false,
        };
        return read
            && seconds >= DateTimeOffset.MinValue.ToUnixTimeSeconds()
            && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds();
    }
}
