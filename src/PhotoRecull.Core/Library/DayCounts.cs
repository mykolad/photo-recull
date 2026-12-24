namespace PhotoRecull.Core.Library;

// How many photos each day of a cleanup's range has on the backups, counted from its
// scan: Library's "Photos by day" draws these and never reads a folder itself.
public static class DayCounts
{
    // Per capture day in the range (as the scan's range filter reads it), the most photos
    // any one backup has: a photo is on each backup it's backed up to, so the busiest
    // backup counts it once. Every day of the range is there, 0 when it has none.
    public static Dictionary<DateOnly, int> Of(
        IEnumerable<IEnumerable<PhotoFile>> photosPerBackup, DateOnly from, DateOnly to, TimeZoneInfo zone)
    {
        var counts = new Dictionary<DateOnly, int>();
        for (var day = from; day <= to; day = day.AddDays(1))
            counts[day] = 0;
        foreach (var backup in photosPerBackup)
        {
            var perDay = backup
                .Where(p => p.Timestamp.HasValue)
                .GroupBy(p => DateRangeFilter.CaptureDay(p.Timestamp!.Value, zone))
                .Where(g => counts.ContainsKey(g.Key));
            foreach (var day in perDay)
                counts[day.Key] = Math.Max(counts[day.Key], day.Count());
        }
        return counts;
    }
}
