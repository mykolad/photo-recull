namespace PhotoRecull.Core;

/// <summary>
/// What a library folder says you kept, split by how far its capture times can be
/// trusted: <see cref="Timestamps"/> with their time zone, matched one-to-one like a
/// pick; <see cref="ClockTimesWithoutZone"/>, whose time zone isn't known, which only
/// ever keep a photo; and the photos with no capture time at all, whose copies can't be
/// recognised.
/// </summary>
public record KeptPhotos(
    List<DateTimeOffset> Timestamps,
    List<DateTime> ClockTimesWithoutZone,
    List<string> WithoutCaptureTime);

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
        string folder, DateOnly? firstDay, DateOnly? lastDay,
        IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        // The same reading as a target's: subfolders named after dates outside the days,
        // with two days' margin, are skipped, and the photos it returns from outside the
        // days are kept too, since keeping more is the safe side.
        var photos = new FolderTarget("Library", folder, onlyIphonePhotos: false)
            .Scan(firstDay, lastDay, progress, cancellationToken);

        var timestamps = new List<DateTimeOffset>();
        var clockTimes = new List<DateTime>();
        var withoutTime = new List<string>();
        foreach (var photo in photos)
        {
            if (photo.Timestamp is not { } timestamp)
                withoutTime.Add(photo.Path);
            else if (photo.TimestampOffsetGuessed)
                // A guessed timestamp keeps the guessed offset, so its DateTime is the clock time.
                clockTimes.Add(DateTime.SpecifyKind(timestamp.DateTime, DateTimeKind.Unspecified));
            else
                timestamps.Add(timestamp);
        }
        return new KeptPhotos(timestamps, clockTimes, withoutTime);
    }
}
