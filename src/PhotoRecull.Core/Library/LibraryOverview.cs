namespace PhotoRecull.Core.Library;

// The Next cleanup card's figures, from the stored cleanups alone: no file is read,
// so it works with OneDrive's online-only files and a network drive that's off.
// UncoveredDays runs from the day after the last covered day up to today.
// UsualIntervalDays: the average gap between the first runs of the last cleanups
// (up to six), once two or more have run.
public sealed record NextCleanupFacts(DateOnly? LastCoveredDay, int UncoveredDays, int? UsualIntervalDays)
{
    public DateOnly? StartFrom => LastCoveredDay?.AddDays(1);
    public bool IsFirst => LastCoveredDay is null;
    public bool IsCaughtUp => LastCoveredDay is not null && UncoveredDays == 0;

    // Whole weeks, at least one.
    public int? UsualIntervalWeeks => UsualIntervalDays is { } days ? Math.Max(1, (int)Math.Round(days / 7.0)) : null;

    // How far through the usual interval the uncovered days are, up to 1.
    public double? CadenceFill => UsualIntervalDays is { } days ? Math.Min(1, UncoveredDays / (double)days) : null;

    public bool IsLongerThanUsual => UncoveredDays > UsualIntervalDays;
}

// What one bar of the Freed card stands for: one cleanup's deletes in the year, or
// a month's once there are too many cleanups for a bar each.
public sealed record FreedBar(DateOnly From, DateOnly To, long Bytes, bool IsMonth)
{
    // Null for a month. Two cleanups can share days, so the dates don't tell whose bar it is.
    public Guid? CleanupId { get; init; }
}

public sealed record FreedByDelete(Guid CleanupId, DateTimeOffset RanAt, int PhotosRemoved, long FreedBytes);

public sealed record FreedInYear(int Year, long Bytes, int PhotosRemoved, int Cleanups, IReadOnlyList<FreedBar> Bars, long LastYearBytes);

public static class LibraryOverview
{
    private const int CleanupsForUsualInterval = 6;
    public const int MostBarsPerCleanup = 12;

    public static NextCleanupFacts NextCleanup(IReadOnlyCollection<Cleanup> cleanups, DateOnly today)
    {
        if (cleanups.Count == 0)
            return new(null, 0, null);
        var lastCovered = cleanups.Max(c => c.To);
        int uncovered = Math.Max(0, today.DayNumber - lastCovered.DayNumber);
        var firstRuns = cleanups
            .Where(c => c.FirstRunAt is not null)
            .Select(c => c.FirstRunAt!.Value)
            .Order()
            .TakeLast(CleanupsForUsualInterval)
            .ToList();
        int? usual = firstRuns.Count >= 2
            ? Math.Max(1, (int)Math.Round((firstRuns[^1] - firstRuns[0]).TotalDays / (firstRuns.Count - 1)))
            : null;
        return new(lastCovered, uncovered, usual);
    }

    // Freed space counts in the year it was freed, whatever the photos' dates; the
    // year and month are the user's own (zone, the PC's by default), as History shows.
    public static FreedInYear Freed(IEnumerable<FreedByDelete> deletesEverRun, IReadOnlyCollection<Cleanup> cleanups, int year, TimeZoneInfo? zone = null)
    {
        var deletes = deletesEverRun
            .Select(d => d with { RanAt = TimeZoneInfo.ConvertTime(d.RanAt, zone ?? TimeZoneInfo.Local) })
            .ToList();
        var thisYear = deletes.Where(r => r.RanAt.Year == year).ToList();
        var rangeOf = cleanups.ToDictionary(c => c.Id, c => (c.From, c.To));
        var perCleanup = thisYear
            .Where(r => r.FreedBytes > 0)
            .GroupBy(r => r.CleanupId)
            .Select(g => (Id: g.Key, Runs: g.ToList(), Range: rangeOf.GetValueOrDefault(g.Key)))
            .OrderBy(c => c.Runs.Min(r => r.RanAt))
            .ToList();
        var bars = perCleanup.Count <= MostBarsPerCleanup
            ? perCleanup.Select(c => new FreedBar(c.Range.From, c.Range.To, c.Runs.Sum(r => r.FreedBytes), IsMonth: false) { CleanupId = c.Id }).ToList()
            : thisYear
                .Where(r => r.FreedBytes > 0)
                .GroupBy(r => r.RanAt.Month)
                .OrderBy(g => g.Key)
                .Select(g => new FreedBar(new DateOnly(year, g.Key, 1), new DateOnly(year, g.Key, 1).AddMonths(1).AddDays(-1),
                    g.Sum(r => r.FreedBytes), IsMonth: true))
                .ToList();
        return new FreedInYear(
            year,
            thisYear.Sum(r => r.FreedBytes),
            thisYear.Sum(r => r.PhotosRemoved),
            thisYear.Where(r => r.PhotosRemoved > 0 || r.FreedBytes > 0).Select(r => r.CleanupId).Distinct().Count(),
            bars,
            deletes.Where(r => r.RanAt.Year == year - 1).Sum(r => r.FreedBytes));
    }
}
