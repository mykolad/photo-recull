namespace PhotoRecull.Core.Library;

// For a photo that goes: the photo that stays closest to it in time on the same
// day. The likeliest reason a photo goes is that a moment later (or earlier) a
// better one was kept, so this is what Review shows as the reason.
public sealed class ClosestKept<T>
{
    private readonly TimeZoneInfo _dayTimeZone;
    private readonly Dictionary<DateOnly, List<(DateTimeOffset Taken, T Photo)>> _keptByDay;

    public ClosestKept(IEnumerable<T> kept, Func<T, DateTimeOffset?> takenAt, TimeZoneInfo dayTimeZone)
    {
        _dayTimeZone = dayTimeZone;
        _keptByDay = kept
            .Select(photo => (Taken: takenAt(photo), Photo: photo))
            .Where(k => k.Taken is not null)
            .Select(k => (Taken: k.Taken!.Value, k.Photo))
            .GroupBy(k => DateRangeFilter.CaptureDay(k.Taken, dayTimeZone))
            .ToDictionary(day => day.Key, day => day.OrderBy(k => k.Taken).ToList());
    }

    // Offset is the kept photo's time minus this one's: negative when it was taken
    // earlier. Null when nothing was kept that day.
    public (T Photo, TimeSpan Offset)? Find(DateTimeOffset taken)
    {
        if (!_keptByDay.TryGetValue(DateRangeFilter.CaptureDay(taken, _dayTimeZone), out var sameDay))
            return null;
        int later = LowerBound(sameDay, taken);
        var nearest = later == sameDay.Count
            ? sameDay[^1]
            : later == 0 || sameDay[later].Taken - taken < taken - sameDay[later - 1].Taken
                ? sameDay[later]
                : sameDay[later - 1];
        return (nearest.Photo, nearest.Taken - taken);
    }

    private static int LowerBound(List<(DateTimeOffset Taken, T Photo)> sorted, DateTimeOffset taken)
    {
        int low = 0, high = sorted.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (sorted[middle].Taken < taken)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }
}
