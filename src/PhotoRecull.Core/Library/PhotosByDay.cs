namespace PhotoRecull.Core.Library;

// A day on "Photos by day": the cleanup covering it and the photos its scan found that
// day, or neither when no scanned cleanup covers it (not cleaned up yet, so not counted).
// Count is null for a cleanup scanned before days were counted.
public sealed record StripDay(DateOnly Day, Cleanup? CoveredBy, int? Count)
{
    public bool IsCovered => CoveredBy is not null;
}

public sealed record StripYear(int Year, IReadOnlyList<StripDay> Days);

public static class PhotosByDay
{
    // The days no scanned cleanup covers, as the strip leaves them flat: a cleanup only
    // picked doesn't count yet. Measured from the first cleanup's start, scanned or not.
    public static List<NotCleanedGap> NotCleanedGaps(IReadOnlyCollection<Cleanup> cleanups, DateOnly today) =>
        cleanups.Count == 0 ? [] : LibraryTimeline.FindNotCleanedGaps(
            cleanups.Where(c => c.State is not CleanupState.Picked), today, cleanups.Min(c => c.From));

    // One row per year, newest first, from the first cleanup's year (or this year) to this
    // year. A day is covered by a cleanup that was scanned (Ready to clean up or later);
    // where ranges overlap, the one picked later wins.
    public static List<StripYear> Rows(
        IReadOnlyCollection<Cleanup> cleanups, IReadOnlyDictionary<Guid, Dictionary<DateOnly, int>> dayCounts, DateOnly today)
    {
        var scanned = cleanups
            .Where(c => c.State is not CleanupState.Picked)
            .OrderBy(c => c.PickedAt)
            .ToList();
        var coveredBy = new Dictionary<DateOnly, Cleanup>();
        foreach (var cleanup in scanned)
            for (var day = cleanup.From; day <= cleanup.To; day = day.AddDays(1))
                coveredBy[day] = cleanup;

        int firstYear = cleanups.Count == 0 ? today.Year : Math.Min(today.Year, cleanups.Min(c => c.From.Year));
        var rows = new List<StripYear>();
        for (int year = today.Year; year >= firstYear; year--)
        {
            var days = new List<StripDay>();
            for (var day = new DateOnly(year, 1, 1); day.Year == year; day = day.AddDays(1))
            {
                var cleanup = coveredBy.GetValueOrDefault(day);
                int? count = cleanup is not null && dayCounts.TryGetValue(cleanup.Id, out var counts) && counts.TryGetValue(day, out var n) ? n : null;
                days.Add(new StripDay(day, cleanup, count));
            }
            rows.Add(new StripYear(year, days));
        }
        return rows;
    }
}
