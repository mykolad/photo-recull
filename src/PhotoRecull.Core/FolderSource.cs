namespace PhotoRecull.Core;

/// <summary>
/// What a library folder says you kept, split by how far its capture times can be
/// trusted: <see cref="Timestamps"/> with their time zone, matched one-to-one like a
/// pick; <see cref="ClockTimesWithoutZone"/>, whose time zone isn't known, which only
/// ever keep a photo; and the photos with no capture time at all, whose copies can't be
/// recognised.
///
/// <see cref="VideoTimestamps"/> and <see cref="VideoClockTimesWithoutZone"/> are the
/// recording starts of the Live Photos' videos, paired with their stills in the library.
/// A backup can hold such a video under another name, as an item of its own; these only
/// keep backup videos, so they never keep a burst frame in a still's place.
///
/// <see cref="NameTimesThatMayBeUtc"/>: online-only OneDrive photos' name times, which
/// are in <see cref="ClockTimesWithoutZone"/> too, as moments in UTC: a backup photo
/// without a time zone can be one of them in some zone. Like the clock times, they only
/// ever keep (pass them in timestampsAtAnyOffset).
/// </summary>
public record KeptPhotos(
    List<DateTimeOffset> Timestamps,
    List<DateTime> ClockTimesWithoutZone,
    List<string> WithoutCaptureTime,
    List<DateTimeOffset> VideoTimestamps,
    List<DateTime> VideoClockTimesWithoutZone,
    List<DateTimeOffset> NameTimesThatMayBeUtc);

/// <summary>
/// A folder that holds the library you keep, in place of Google Photos: the folder iCloud
/// for Windows keeps in sync with iCloud Photos, an Immich or Synology Photos library, or
/// any folder you curate. Its photos are read with the same scanner as the backups', so
/// both sides read capture times the same way. Every photo in it counts as kept, from any
/// camera.
/// </summary>
public static class FolderSource
{
    public static KeptPhotos ReadKeptPhotos(
        string folder, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException(
                $"Can't open {folder}. Check the path, and that its drive or NAS is connected.");

        // The whole library, whatever range is being cleaned up: a kept photo filed in an
        // album folder named after another month still keeps its copies. Reading more can
        // only keep more.
        var photos = PhotoScanner.ReadPhotos(FolderTarget.ListLibraryFiles(folder, cancellationToken), progress, cancellationToken: cancellationToken);

        var timestamps = new List<DateTimeOffset>();
        var clockTimes = new List<DateTime>();
        var withoutTime = new List<string>();
        var videoTimestamps = new List<DateTimeOffset>();
        var videoClockTimes = new List<DateTime>();
        var nameTimesThatMayBeUtc = new List<DateTimeOffset>();
        void Add(PhotoFile photo, List<DateTimeOffset> zoned, List<DateTime> clocks, List<DateTimeOffset>? nameTimes)
        {
            if (photo.Timestamp is not { } timestamp)
                withoutTime.Add(photo.Path);
            else if (photo.TimestampOffsetGuessed)
            {
                // A guessed timestamp keeps the guessed offset, so its DateTime is the clock time.
                clocks.Add(DateTime.SpecifyKind(timestamp.DateTime, DateTimeKind.Unspecified));
                if (photo.GuessedTimestampMayBeUtc)
                    nameTimes?.Add(timestamp);
            }
            else
                zoned.Add(timestamp);
        }

        foreach (var photo in photos)
        {
            Add(photo, timestamps, clockTimes, nameTimesThatMayBeUtc);
            // A Live Photo's video, paired with its still here, can be an item of its own
            // in a backup that renamed it: its recording start keeps that copy too, even
            // when the still has no capture time.
            if (photo.LivePhotoVideoPath is { } video
                && PhotoScanner.ReadPhotos([video], cancellationToken: cancellationToken).FirstOrDefault() is { } videoPart)
                Add(videoPart, videoTimestamps, videoClockTimes, null);
        }
        return new KeptPhotos(timestamps, clockTimes, withoutTime, videoTimestamps, videoClockTimes, nameTimesThatMayBeUtc);
    }

    /// <summary>
    /// Whether two folders are the same, or one is inside the other, once links (junctions,
    /// symbolic links) anywhere along either path are followed: a library inside the backup
    /// would match every photo with itself.
    /// </summary>
    public static bool FoldersOverlap(string first, string second)
    {
        var a = WithLinksResolved(first);
        var b = WithLinksResolved(second);
        return FileActions.IsSameOrInside(a, b) || FileActions.IsSameOrInside(b, a)
            || FileActions.IsSameOrInside(first, second) || FileActions.IsSameOrInside(second, first);
    }

    // The folder's real path: each part of it that's a link is replaced by where it leads.
    private static string WithLinksResolved(string folder)
    {
        var full = Path.GetFullPath(folder);
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (var part in full[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                var info = new DirectoryInfo(current);
                if (info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                    current = Path.GetFullPath(target.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A part that can't be read is compared as written.
            }
        }
        return current;
    }
}
