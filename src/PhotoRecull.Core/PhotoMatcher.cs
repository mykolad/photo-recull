using PhotoRecull.Core.Localization;

namespace PhotoRecull.Core;

public record MatchResult(
    List<PhotoFile> Matched,
    List<PhotoFile> Unmatched,
    List<PhotoFile> Skipped    // no capture time, or not an iPhone's when only those count (see WhySkipped)
);

/// <summary>
/// Matches a target's photos against the timestamps of photos currently in
/// Google Photos.
///
/// Matching is ONE-TO-ONE: each Google photo can keep at most one target
/// file. This is essential for bursts — if you shot several frames within a
/// couple of seconds and later kept only one in Google Photos, only the
/// target frame nearest that Google timestamp is kept; the others become
/// removal candidates. A naive "any file within tolerance matches" would keep
/// the whole burst.
///
/// Google timestamps are supplied as a sequence (not a set) so duplicates are
/// preserved: if two kept frames share the same whole-second time, both
/// target files are kept.
/// </summary>
public static class PhotoMatcher
{
    // Time zones are whole hours or, in a few places, 15-minute steps, from
    // UTC-12 to UTC+14.
    private static readonly TimeSpan OffsetStep = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan EarliestOffset = TimeSpan.FromHours(-12);
    private static readonly TimeSpan LatestOffset = TimeSpan.FromHours(14);

    // photos says which cameras' photos take part (a target's PhotoFilter, iPhone
    // photos by default); the others are skipped and left alone. A photo whose time
    // zone had to be guessed (TimestampOffsetGuessed)
    // doesn't take part in the one-to-one matching: it stays whenever any Google
    // photo in timestampsAtAnyOffset (the whole pick, by default the same
    // timestamps) could be it, in its guessed time zone or any other. Without a
    // time zone, which photo of a moment was kept can't be told, so a wrong guess,
    // or another camera's photo of the same moment, can only ever keep a photo.
    // A burst from such a camera stays whole when one of its frames was kept.
    //
    // keptClockTimesWithoutZone: kept photos whose time zone isn't known (a library
    // folder's photos from some cameras or older iPhones), as their clock times. They
    // only ever keep: a photo stays whenever one of them could be it, in any time zone
    // for a photo whose time zone is known, or at the same clock time for one whose
    // time zone was guessed too.
    public static MatchResult Match(
        IEnumerable<DateTimeOffset> googleTimestamps,
        List<PhotoFile> targetPhotos,
        int toleranceSeconds = 2,
        PhotoFilter photos = PhotoFilter.IphoneOnly,
        IEnumerable<DateTimeOffset>? timestampsAtAnyOffset = null,
        IEnumerable<DateTime>? keptClockTimesWithoutZone = null,
        IEnumerable<DateTimeOffset>? keptVideoTimestamps = null,
        IEnumerable<DateTime>? keptVideoClockTimesWithoutZone = null)
    {
        var matched   = new List<PhotoFile>();
        var unmatched = new List<PhotoFile>();
        var skipped   = new List<PhotoFile>();

        var known = new List<PhotoFile>();
        var guessed = new List<PhotoFile>();
        var atEitherReading = new List<PhotoFile>();
        foreach (var p in targetPhotos)
        {
            if (!p.Timestamp.HasValue || !photos.Includes(p))
                skipped.Add(p);
            else if (p.TimestampOffsetGuessed)
                guessed.Add(p);
            else if (p.TimestampIfNameIsClockTime is not null)
                atEitherReading.Add(p);
            else
                known.Add(p);
        }

        // Sort candidates by time for binary search + stable tie-breaking.
        var google = googleTimestamps.ToList();
        known.Sort((a, b) => a.Timestamp!.Value.CompareTo(b.Timestamp!.Value));
        var candTimes = known.Select(c => c.Timestamp!.Value).ToArray();
        var claimed = new bool[known.Count];

        double tol = toleranceSeconds;

        // Kept Live Photo videos go first, and claim only the target's videos: a photo's
        // time that claimed a video nearer to it than its own copy would otherwise leave
        // that copy unclaimed.
        var videoIndices = Enumerable.Range(0, known.Count).Where(i => PhotoScanner.IsVideo(known[i].Path)).ToArray();
        if (keptVideoTimestamps is not null && videoIndices.Length > 0)
        {
            var videoTimes = videoIndices.Select(i => candTimes[i]).ToArray();
            var videoClaimed = new bool[videoIndices.Length];
            foreach (var v in keptVideoTimestamps.OrderBy(t => t))
            {
                int idx = NearestAvailable(videoTimes, videoClaimed, v, tol);
                if (idx >= 0)
                {
                    videoClaimed[idx] = true;
                    claimed[videoIndices[idx]] = true;
                }
            }
        }

        // Each Google photo claims its nearest still-available target file
        // within tolerance. Processing Google timestamps in order keeps the
        // assignment stable.
        foreach (var g in google.OrderBy(t => t))
        {
            int idx = NearestAvailable(candTimes, claimed, g, tol);
            if (idx >= 0)
                claimed[idx] = true;
        }

        var keptClocks = SortedClockTimes(keptClockTimesWithoutZone);
        var keptVideoClocks = SortedClockTimes(keptVideoClockTimesWithoutZone);

        for (int i = 0; i < known.Count; i++)
        {
            bool kept = claimed[i] || CouldBeKeptClockTime(known[i], keptClocks, tol)
                || (PhotoScanner.IsVideo(known[i].Path) && CouldBeKeptClockTime(known[i], keptVideoClocks, tol));
            (kept ? matched : unmatched).Add(known[i]);
        }

        var anyOffset = (timestampsAtAnyOffset ?? google).Select(t => t.UtcDateTime).Order().ToArray();
        var anyOffsetVideos = (keptVideoTimestamps ?? []).Select(t => t.UtcDateTime).Order().ToArray();

        // A OneDrive name that may be UTC or the clock time (see TimestampIfNameIsClockTime):
        // which moment it is can't be told, so like a guessed time zone it doesn't claim a
        // kept photo; it stays when one could be it at either reading.
        foreach (var photo in atEitherReading)
        {
            bool isVideo = PhotoScanner.IsVideo(photo.Path);
            DateTime[] readings = [photo.Timestamp!.Value.UtcDateTime, photo.TimestampIfNameIsClockTime!.Value.UtcDateTime];
            bool kept = readings.Any(utc => IsNear(anyOffset, utc, tol) || (isVideo && IsNear(anyOffsetVideos, utc, tol)))
                || CouldBeKeptClockTime(photo, keptClocks, tol)
                || (isVideo && CouldBeKeptClockTime(photo, keptVideoClocks, tol));
            (kept ? matched : unmatched).Add(photo);
        }

        if (guessed.Count > 0)
        {
            foreach (var photo in guessed)
            {
                bool isVideo = PhotoScanner.IsVideo(photo.Path);
                bool kept = CouldBeAtAnyOffset(photo, anyOffset, tol) || HasSameClockTime(photo, keptClocks, tol)
                    || (isVideo && (CouldBeAtAnyOffset(photo, anyOffsetVideos, tol) || HasSameClockTime(photo, keptVideoClocks, tol)));
                (kept ? matched : unmatched).Add(photo);
            }
        }

        return new MatchResult(matched, unmatched, skipped);
    }

    private static DateTime[] SortedClockTimes(IEnumerable<DateTime>? clockTimes) =>
        (clockTimes ?? []).Select(c => DateTime.SpecifyKind(c, DateTimeKind.Unspecified)).Order().ToArray();

    // photos as the target had it when the photos were matched.
    public static string WhySkipped(PhotoFile photo, PhotoFilter photos = PhotoFilter.IphoneOnly)
    {
        if (photo.Timestamp is null)
            return PhotoScanner.IsVideo(photo.Path) ? CoreText.Strings.Get("Skipped_NoRecordingStart") : CoreText.Strings.Get("Skipped_NoCaptureTime");
        if (photos.Includes(photo))
            return CoreText.Strings.Get("Skipped_NoTimeZoneNearEdge");
        if (photos == PhotoFilter.Phones)
            return photo.Camera is { } phoneCamera ? CoreText.Strings.Format("Skipped_NotPhoneCamera", phoneCamera) : CoreText.Strings.Get("Skipped_NotPhone");
        return photo.Camera is { } camera ? CoreText.Strings.Format("Skipped_NotIphoneCamera", camera) : CoreText.Strings.Get("Skipped_NotIphone");
    }

    // The photo's clock time is where it was taken; a Google photo is it in some
    // time zone when the two are a whole number of 15-minute steps apart, within
    // the range of real time zones, give or take the tolerance.
    private static bool CouldBeAtAnyOffset(PhotoFile photo, DateTime[] googleUtc, double tol)
    {
        // A guessed timestamp keeps the guessed offset, so its DateTime is the clock time.
        var clockTime = DateTime.SpecifyKind(photo.Timestamp!.Value.DateTime, DateTimeKind.Utc);
        var tolerance = TimeSpan.FromSeconds(tol);
        // One lookup per time zone, rather than every picked photo in the 26 hours.
        for (var offset = EarliestOffset; offset <= LatestOffset; offset += OffsetStep)
        {
            var utc = clockTime - offset;
            int i = LowerBound(googleUtc, utc - tolerance);
            if (i < googleUtc.Length && googleUtc[i] <= utc + tolerance)
                return true;
        }
        return false;
    }

    // A photo whose time zone is known could be a kept photo without one when, in some
    // real time zone, its moment reads as that photo's clock time.
    private static bool CouldBeKeptClockTime(PhotoFile photo, DateTime[] keptClocks, double tol)
    {
        if (keptClocks.Length == 0)
            return false;
        var utc = DateTime.SpecifyKind(photo.Timestamp!.Value.UtcDateTime, DateTimeKind.Unspecified);
        var tolerance = TimeSpan.FromSeconds(tol);
        for (var offset = EarliestOffset; offset <= LatestOffset; offset += OffsetStep)
        {
            var clock = utc + offset;
            int i = LowerBound(keptClocks, clock - tolerance);
            if (i < keptClocks.Length && keptClocks[i] <= clock + tolerance)
                return true;
        }
        return false;
    }

    private static bool IsNear(DateTime[] sortedUtc, DateTime utc, double tol)
    {
        var tolerance = TimeSpan.FromSeconds(tol);
        int i = LowerBound(sortedUtc, utc - tolerance);
        return i < sortedUtc.Length && sortedUtc[i] <= utc + tolerance;
    }

    // Two photos without a time zone are the same photo's copies when their clock times
    // agree: a copy keeps the photo's own metadata.
    private static bool HasSameClockTime(PhotoFile photo, DateTime[] keptClocks, double tol)
    {
        if (keptClocks.Length == 0)
            return false;
        // A guessed timestamp keeps the guessed offset, so its DateTime is the clock time.
        var clock = DateTime.SpecifyKind(photo.Timestamp!.Value.DateTime, DateTimeKind.Unspecified);
        var tolerance = TimeSpan.FromSeconds(tol);
        int i = LowerBound(keptClocks, clock - tolerance);
        return i < keptClocks.Length && keptClocks[i] <= clock + tolerance;
    }

    /// <summary>
    /// Index of the unclaimed candidate whose timestamp is closest to
    /// <paramref name="target"/> and within <paramref name="tol"/> seconds,
    /// or -1 if none qualifies.
    /// </summary>
    private static int NearestAvailable(
        DateTimeOffset[] times, bool[] claimed, DateTimeOffset target, double tol)
    {
        // First candidate with time >= target - tol.
        int lo = LowerBound(times, target.AddSeconds(-tol));

        int best = -1;
        double bestDiff = double.MaxValue;
        for (int i = lo; i < times.Length; i++)
        {
            double diff = (times[i] - target).TotalSeconds;
            if (diff > tol) break;               // past the tolerance window
            if (claimed[i]) continue;
            double abs = Math.Abs(diff);
            if (abs < bestDiff) { bestDiff = abs; best = i; }
        }
        return best;
    }

    // First index i where times[i] >= value (times is ascending).
    private static int LowerBound<T>(T[] times, T value) where T : IComparable<T>
    {
        int lo = 0, hi = times.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (times[mid].CompareTo(value) < 0) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
