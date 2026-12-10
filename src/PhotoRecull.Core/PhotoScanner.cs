using System.Globalization;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Exif.Makernotes;
using MetadataExtractor.Formats.QuickTime;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Core;

public record ScanProgress(int FilesChecked, int FilesTotal, string CurrentFile);

public record PhotoFile(
    string Path,
    string FileName,
    DateTimeOffset? Timestamp,
    bool IsIphone,
    string? TimestampSource   // "filename", "exif", "video", or null if unknown
)
{
    // Includes the Live Photo video, when there is one.
    public long SizeBytes { get; init; }

    // A Live Photo's motion part (IMG_1234.MOV next to IMG_1234.HEIC). Google
    // Photos shows the pair as one item, so it's kept or removed with its photo.
    public string? LivePhotoVideoPath { get; init; }

    // A video's capture time, or EXIF without sub-seconds, is to the second; a
    // OneDrive file name or EXIF with sub-seconds is to the millisecond, even when
    // that happens to be .000.
    public bool TimestampInWholeSeconds { get; init; }

    // No time zone was saved with the capture time (some cameras, older iPhones),
    // so Timestamp is that clock time in the PC's time zone, as a best guess,
    // keeping that offset. PhotoMatcher never lets a wrong guess remove a photo.
    public bool TimestampOffsetGuessed { get; init; }

    // A guessed time from an online-only OneDrive name (see ClassifyFile): Timestamp is
    // the name's time in UTC, which may be that moment or the clock time in some zone.
    public bool GuessedTimestampMayBeUtc { get; init; }


    // Make and model from the photo's metadata ("Google Pixel 8"), when it has them.
    public string? Camera { get; init; }

    // iPhone, Android phone, other camera or unknown. A PhotoFile made without one
    // (a staged photo, a test) is an iPhone's when IsIphone says so.
    public CameraGroup Group
    {
        get => _group ?? (IsIphone ? CameraGroup.Iphone : CameraGroup.Unknown);
        init => _group = value;
    }
    private readonly CameraGroup? _group;
}

/// <summary>
/// Scans a local folder for photos, identifies iPhone-origin files, and
/// extracts their capture timestamps.
/// </summary>
public static class PhotoScanner
{
    // Matches OneDrive iOS camera upload format: 20260411_073333208_iOS.heic
    // Groups: year, month, day, hour, min, sec, ms, extension
    private static readonly Regex IosCameraRegex = new(
        @"^(\d{4})(\d{2})(\d{2})_(\d{2})(\d{2})(\d{2})(\d{3})_iOS\.(\w+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> StillExtensions = [".heic", ".jpg", ".jpeg", ".png"];

    private static readonly HashSet<string> VideoExtensions = [".mp4", ".mov"];

    public static bool IsPhotoOrVideo(string path)
    {
        var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return StillExtensions.Contains(extension) || VideoExtensions.Contains(extension);
    }

    public static bool IsVideo(string path) => VideoExtensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    public static List<PhotoFile> ScanFolder(
        string folderPath, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!System.IO.Directory.Exists(folderPath))
            throw new DirectoryNotFoundException(CoreText.Strings.Format("Scan_FolderNotFound", folderPath));

        // Listing a large or network folder can take a while on its own, so a
        // cancel is honored between entries rather than only once reading starts.
        var photoFiles = new List<string>();
        foreach (var file in System.IO.Directory.EnumerateFiles(folderPath, "*", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsPhotoOrVideo(file))
                photoFiles.Add(file);
        }
        return ReadPhotos(photoFiles, progress, cancellationToken: cancellationToken);
    }

    // downloadDays: an online-only OneDrive photo whose name is from these days is read,
    // which downloads it, for its exact capture time; others are matched by their name.
    public static List<PhotoFile> ReadPhotos(
        IReadOnlyList<string> photoFiles, IProgress<ScanProgress>? progress = null,
        (DateOnly First, DateOnly Last)? downloadDays = null, CancellationToken cancellationToken = default)
    {
        var liveVideoByStill = LivePhotoVideoByStill(photoFiles, cancellationToken);
        var liveVideos = liveVideoByStill.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var filesToRead = photoFiles.Where(f => !liveVideos.Contains(f)).ToList();

        var results = new List<PhotoFile>();
        for (int i = 0; i < filesToRead.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = filesToRead[i];

            progress?.Report(new ScanProgress(FilesChecked: i + 1, FilesTotal: filesToRead.Count, CurrentFile: file));
            long sizeBytes;
            bool leaveInCloud;
            try
            {
                var info = new FileInfo(file);
                sizeBytes = info.Length;
                // A video is never read for its time (see ClassifyFile), so where it is doesn't matter.
                leaveInCloud = IsOnlineOnly(info.Attributes) && !IsVideo(file) && !IsNamedWithin(System.IO.Path.GetFileName(file), downloadDays);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // OneDrive (or the user) removed or renamed it since the folder was
                // listed; it's no longer there to keep or remove, so skip it.
                continue;
            }
            var liveVideo = liveVideoByStill.GetValueOrDefault(file);
            if (liveVideo is not null)
                sizeBytes += SizeOrZeroIfGone(liveVideo);
            var fileName = System.IO.Path.GetFileName(file);
            var (group, timestamp, source, inWholeSeconds, offsetGuessed, camera) = ClassifyFile(file, fileName, leaveInCloud);
            results.Add(new PhotoFile(file, fileName, timestamp, group == CameraGroup.Iphone, source)
            {
                Group = group,
                SizeBytes = sizeBytes,
                LivePhotoVideoPath = liveVideo,
                TimestampInWholeSeconds = inWholeSeconds,
                TimestampOffsetGuessed = offsetGuessed,
                GuessedTimestampMayBeUtc = offsetGuessed && source == "filename",

                Camera = camera,
            });
        }

        return results;
    }

    // iPhone gives a Live Photo's still and video the same name, and stamps both
    // with the same content identifier. A name alone isn't enough: a video
    // recorded separately can share a still's name, and must be kept or removed
    // on its own.
    public static Dictionary<string, string> LivePhotoVideoByStill(
        IReadOnlyList<string> photoFiles, CancellationToken cancellationToken = default)
    {
        var liveVideoByStill = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sameNamedPairs = photoFiles
            .GroupBy(f => System.IO.Path.ChangeExtension(f, null), StringComparer.OrdinalIgnoreCase)
            .Select(g => (
                Stills: g.Where(f => StillExtensions.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())).ToList(),
                Videos: g.Where(f => System.IO.Path.GetExtension(f).Equals(".mov", StringComparison.OrdinalIgnoreCase)).ToList()))
            .Where(pair => pair.Stills.Count == 1 && pair.Videos.Count == 1);
        foreach (var (stills, videos) in sameNamedPairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Reading an online-only file would download it. OneDrive names a photo with its
            // capture time to the millisecond, so two of its files with one name are one
            // Live Photo; other names are read, as the scan reads them anyway.
            if ((IsOnlineOnly(stills[0]) || IsOnlineOnly(videos[0])) && IosCameraRegex.IsMatch(System.IO.Path.GetFileName(stills[0])))
            {
                liveVideoByStill[stills[0]] = videos[0];
                continue;
            }
            if (LivePhotoContentIdentifier(stills[0]) is { } identifier && identifier == LivePhotoContentIdentifier(videos[0]))
                liveVideoByStill[stills[0]] = videos[0];
        }
        return liveVideoByStill;
    }

    private static string? LivePhotoContentIdentifier(string path)
    {
        try
        {
            var dirs = ImageMetadataReader.ReadMetadata(path);
            var identifier = dirs.OfType<AppleMakernoteDirectory>().FirstOrDefault()?.GetString(AppleMakernoteDirectory.TagContentIdentifier)
                ?? dirs.OfType<QuickTimeMetadataHeaderDirectory>().FirstOrDefault()?.GetString(QuickTimeMetadataHeaderDirectory.TagContentIdentifier);
            return string.IsNullOrEmpty(identifier) ? null : identifier;
        }
        catch
        {
            return null;
        }
    }

    private static long SizeOrZeroIfGone(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return 0;
        }
    }

    internal static (CameraGroup Group, DateTimeOffset? Timestamp, string? Source, bool InWholeSeconds, bool OffsetGuessed, string? Camera) ClassifyFile(
        string path, string fileName, bool leaveInCloud)
    {
        // A OneDrive iPhone upload's name has its capture time: UTC when the photo saved
        // a time zone, but the clock time as if it were UTC when it didn't (screenshots,
        // images saved from other apps). Its own metadata says which, so it's read, unless
        // it's left in the cloud: online-only and from outside the scan's days, where
        // reading would download it for nothing. A video's name is its
        // recording start, which a Live Photo's video shares with its still only by name.
        var match = IosCameraRegex.Match(fileName);
        if (match.Success)
        {
            if (!leaveInCloud && !IsVideo(path))
            {
                var fromMetadata = ClassifyByMetadata(path, fileName);
                if (fromMetadata.Timestamp.HasValue)
                {
                    fromMetadata.Group = CameraGroup.Iphone;
                    return fromMetadata;
                }
            }
            // Online-only, the name is UTC or the clock time in some time zone, so it's
            // matched like a photo whose time zone is a guess: at any offset, UTC's included.
            // Also when reading failed to download it (offline, say).
            bool isNameTimeAGuess = leaveInCloud || (!IsVideo(path) && IsOnlineOnly(path));
            var ts = ParseFilenameTimestamp(match);
            return (CameraGroup.Iphone, ts, "filename", false, isNameTimeAGuess, null);
        }

        return ClassifyByMetadata(path, fileName);
    }

    // OneDrive's Files On-Demand: the file's contents are in the cloud, and reading them
    // downloads it (RecallOnDataAccess, RecallOnOpen, or Offline on older Windows).
    // The name's date is UTC or the clock time where the photo was taken, so within a
    // day of the photo's own day.
    internal static bool IsNamedWithin(string fileName, (DateOnly First, DateOnly Last)? days)
    {
        if (days is not var (first, last) || IosCameraRegex.Match(fileName) is not { Success: true } match)
            return false;
        var nameDay = DateOnly.FromDateTime(ParseFilenameTimestamp(match).UtcDateTime);
        return nameDay >= first.AddDays(-1) && nameDay <= last.AddDays(1);
    }

    private static bool IsOnlineOnly(string path)
    {
        try
        {
            return IsOnlineOnly(File.GetAttributes(path));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    internal static bool IsOnlineOnly(FileAttributes attributes) =>
        ((int)attributes & (RecallOnDataAccess | RecallOnOpen | (int)FileAttributes.Offline)) != 0;

    private const int RecallOnOpen = 0x40000;
    private const int RecallOnDataAccess = 0x400000;



    // EXIF, or a video's QuickTime metadata: make and model, and the capture time.
    private static (CameraGroup Group, DateTimeOffset? Timestamp, string? Source, bool InWholeSeconds, bool OffsetGuessed, string? Camera) ClassifyByMetadata(
        string path, string fileName)
    {
        try
        {
            var dirs = ImageMetadataReader.ReadMetadata(path);
            if (dirs.OfType<QuickTimeMetadataHeaderDirectory>().FirstOrDefault() is { } quickTime)
                return ClassifyVideo(quickTime, fileName);

            var ifd0 = dirs.OfType<ExifIfd0Directory>().FirstOrDefault();
            var subIfd = dirs.OfType<ExifSubIfdDirectory>().FirstOrDefault();

            var make = ifd0?.GetString(ExifDirectoryBase.TagMake)?.Trim();
            var model = ifd0?.GetString(ExifDirectoryBase.TagModel)?.Trim();
            var group = CameraGroups.Of(make, model, fileName);
            var subSecond = subIfd?.GetString(ExifDirectoryBase.TagSubsecondTimeOriginal);
            var offset = subIfd?.GetString(ExifDirectoryBase.TagTimeZoneOriginal);
            DateTimeOffset? timestamp = subIfd is null
                ? null
                : ExifCaptureTime(subIfd.GetString(ExifDirectoryBase.TagDateTimeOriginal), subSecond, offset);
            bool offsetGuessed = timestamp.HasValue && !TryParseOffset(offset, out _);
            if (offsetGuessed)
            {
                var clockTime = timestamp!.Value.DateTime;
                timestamp = new DateTimeOffset(clockTime, TimeZoneInfo.Local.GetUtcOffset(clockTime));
            }
            string? source = timestamp.HasValue ? "exif" : null;

            return (group, timestamp, source, string.IsNullOrEmpty(subSecond), offsetGuessed, CameraName(make, model));
        }
        catch
        {
            return (CameraGroups.Of(null, null, fileName), null, null, false, false, null);
        }
    }

    // Apple's creation date is when recording started, which is what Google Photos
    // shows; the reader returns it in local time. The movie header's date isn't
    // a fallback: it's when the file was written, so a long video's end, which
    // would match nothing and make a kept video look deleted. Without a start
    // time the video is skipped and left alone.
    private static (CameraGroup Group, DateTimeOffset? Timestamp, string? Source, bool InWholeSeconds, bool OffsetGuessed, string? Camera) ClassifyVideo(
        QuickTimeMetadataHeaderDirectory quickTime, string fileName)
    {
        var make = quickTime.GetString(QuickTimeMetadataHeaderDirectory.TagMake)?.Trim();
        var model = quickTime.GetString(QuickTimeMetadataHeaderDirectory.TagModel)?.Trim();
        var group = CameraGroups.Of(make, model, fileName);
        DateTimeOffset? timestamp = quickTime.TryGetDateTime(QuickTimeMetadataHeaderDirectory.TagCreationDate, out var started)
            ? new DateTimeOffset(started).ToUniversalTime()
            : null;
        return (group, timestamp, timestamp.HasValue ? "video" : null, true, false, CameraName(make, model));
    }

    // "Google" and "Pixel 8" → "Google Pixel 8"; a model that already starts with
    // its make ("Canon EOS R6") stays as it is.
    private static string? CameraName(string? make, string? model) =>
        (make, model) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) when model.StartsWith(make, StringComparison.OrdinalIgnoreCase) => model,
            ({ Length: > 0 }, { Length: > 0 }) => $"{make} {model}",
            (_, { Length: > 0 }) => model,
            ({ Length: > 0 }, _) => make,
            _ => null,
        };

    /// <summary>
    /// The OneDrive filename encodes UTC time: 20260411_073333208_iOS.heic
    /// → 2026-04-11 07:33:33.208 UTC. A screenshot's is its clock time instead
    /// (see ClassifyFile).
    /// </summary>
    private static DateTimeOffset ParseFilenameTimestamp(Match m)
    {
        int year  = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int month = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        int day   = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        int hour  = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
        int min   = int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture);
        int sec   = int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture);
        int ms    = int.Parse(m.Groups[7].Value, CultureInfo.InvariantCulture);

        return new DateTimeOffset(year, month, day, hour, min, sec, ms, TimeSpan.Zero);
    }

    /// <summary>
    /// Combines DateTimeOriginal ("2026:04:11 10:33:33"), SubSecTimeOriginal
    /// ("208") and OffsetTimeOriginal ("+03:00" or "-04:00") into a UTC time.
    /// </summary>
    public static DateTimeOffset? ExifCaptureTime(string? dateTimeOriginal, string? subSecond, string? offset)
    {
        if (!DateTime.TryParseExact(dateTimeOriginal, "yyyy:MM:dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return null;

        // Digits of a second's fraction: "2" is 200 ms, "208" is 208 ms.
        if (subSecond is { Length: > 0 } && subSecond.All(char.IsAsciiDigit))
            dt = dt.AddMilliseconds(int.Parse(subSecond.PadRight(3, '0')[..3], CultureInfo.InvariantCulture));

        var utcOffset = TryParseOffset(offset, out var parsed) ? parsed : TimeSpan.Zero;
        return new DateTimeOffset(dt, utcOffset).ToUniversalTime();
    }

    // "+03:00" or "-04:00".
    private static bool TryParseOffset(string? offset, out TimeSpan utcOffset)
    {
        utcOffset = TimeSpan.Zero;
        if (offset is null || !TimeSpan.TryParseExact(
            offset.TrimStart('+', '-'), @"hh\:mm", CultureInfo.InvariantCulture, out var magnitude))
            return false;
        utcOffset = offset.StartsWith('-') ? -magnitude : magnitude;
        return true;
    }
}
