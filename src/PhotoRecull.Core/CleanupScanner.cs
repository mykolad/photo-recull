namespace PhotoRecull.Core;

public sealed record TargetScanResult(ISyncTarget Target, int PhotoFilesFound, MatchResult Match)
{
    public int MatchablePhotosInRange => Match.Matched.Count + Match.Unmatched.Count;
}

/// <summary>A target's photos, matched for each choice of cameras.</summary>
/// <remarks>
/// Each choice is matched on its own, without the other cameras' photos: an edited copy with
/// the same time as an iPhone photo could otherwise take its match, and the original go.
/// </remarks>
public sealed class TargetScan(IReadOnlyDictionary<PhotoFilter, TargetScanResult> results)
{
    // Photos and videos are matched together, so leaving one of them out changes nothing
    // about which of the others stay.
    public TargetScanResult For(PhotoFilter cameras, MediaFilter media = MediaFilter.PhotosAndVideos)
    {
        var result = results[cameras];
        if (media == MediaFilter.PhotosAndVideos)
            return result;
        return result with
        {
            Match = result.Match with
            {
                Matched = result.Match.Matched.FindAll(p => media.Includes(p)),
                Unmatched = result.Match.Unmatched.FindAll(p => media.Includes(p)),
                Skipped = result.Match.Skipped.FindAll(p => media.Includes(p)),
            },
        };
    }
}

public static class CleanupScanner
{
    // Each target is matched against the pick independently: a photo kept in
    // Google Photos keeps one copy on every target. Picked photos outside the
    // range are left out, as the Range screen promises; otherwise a pick from
    // just before midnight could keep a target photo from just after it. A photo
    // whose time zone is a guess is still kept by any picked photo it could be,
    // and never removed when it could be from outside the range.
    public static TargetScan ScanAndMatch(
        ISyncTarget target,
        IReadOnlyCollection<DateTimeOffset> pickedTimestamps,
        DateOnly firstDay,
        DateOnly lastDay,
        TimeZoneInfo captureDayTimeZone,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var allPhotos = target.Scan(firstDay, lastDay, progress, cancellationToken);
        var photosInRange = DateRangeFilter.KeepPhotosCapturedInRange(allPhotos, firstDay, lastDay, captureDayTimeZone);
        var pickedInRange = pickedTimestamps.Where(t =>
        {
            var day = DateRangeFilter.CaptureDay(t, captureDayTimeZone);
            return day >= firstDay && day <= lastDay;
        }).ToList();

        return new TargetScan(Enum.GetValues<PhotoFilter>().ToDictionary(cameras => cameras, cameras =>
        {
            var match = DateRangeFilter.SetAsideGuessedPhotosNearTheEdges(
                PhotoMatcher.Match(pickedInRange, photosInRange, photos: cameras, timestampsAtAnyOffset: pickedTimestamps),
                firstDay, lastDay, captureDayTimeZone);
            return new TargetScanResult(target, allPhotos.Count, match);
        }));
    }
}
