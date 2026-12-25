using PhotoRecull.Core.Localization;

namespace PhotoRecull.Core.Library;

public enum RangeSuggestionKind
{
    WholeMonths,
    PickedPhotosOnly,
    FromLastCleanup,
    UpToToday,
}

public sealed record RangeSuggestion(RangeSuggestionKind Kind, string Label, DateOnly From, DateOnly To);

public static class RangeSuggestions
{
    // Every suggestion is kept between the neighboring cleanups and never ends
    // after today; duplicates and empty ranges are dropped. None but "Up to today", which
    // says what it means, goes past the last day a Google Takeout export can tell about.
    public static List<RangeSuggestion> For(
        DateOnly earliestPickedDay, DateOnly latestPickedDay, CleanupNeighbors neighbors, DateOnly today, DateOnly? lastDayInExport = null)
    {
        DateOnly ClampStart(DateOnly day) =>
            neighbors.EarliestAllowedStart is { } earliest && day < earliest ? earliest : day;

        DateOnly ClampEnd(DateOnly day)
        {
            var end = day > today ? today : day;
            return neighbors.LatestAllowedEnd is { } latest && end > latest ? latest : end;
        }

        DateOnly ClampToExport(DateOnly day) => ClampEnd(lastDayInExport is { } last && day > last ? last : day);

        var candidates = new List<RangeSuggestion>
        {
            new(RangeSuggestionKind.WholeMonths, CoreText.Strings.Get("Suggest_WholeMonths"),
                ClampStart(FirstDayOfMonth(earliestPickedDay)), ClampToExport(LastDayOfMonth(latestPickedDay))),
            new(RangeSuggestionKind.PickedPhotosOnly, CoreText.Strings.Get("Suggest_PickedPhotosOnly"),
                ClampStart(earliestPickedDay), ClampToExport(latestPickedDay)),
        };
        if (neighbors.EarliestAllowedStart is { } dayAfterPreviousCleanup)
            candidates.Add(new(RangeSuggestionKind.FromLastCleanup, CoreText.Strings.Get("Suggest_FromLastCleanup"),
                dayAfterPreviousCleanup, ClampToExport(latestPickedDay)));
        // Last, as the widest: every day after the pick up to today is in it, with nothing picked.
        candidates.Add(new(RangeSuggestionKind.UpToToday, CoreText.Strings.Get("Suggest_UpToToday"),
            ClampStart(FirstDayOfMonth(earliestPickedDay)), ClampEnd(today)));

        return candidates
            .Where(s => s.From <= s.To)
            .DistinctBy(s => (s.From, s.To))
            .ToList();
    }

    // The range a new cleanup starts with. Null for an export with no whole day that isn't in
    // another cleanup already: going past either is never done unasked.
    public static RangeSuggestion? ToStartWith(
        DateOnly earliestPickedDay, DateOnly latestPickedDay, CleanupNeighbors neighbors, DateOnly today, DateOnly? lastDayInExport = null)
    {
        var suggestions = For(earliestPickedDay, latestPickedDay, neighbors, today, lastDayInExport);
        return lastDayInExport is null
            ? suggestions.FirstOrDefault() ?? new(RangeSuggestionKind.PickedPhotosOnly, "", earliestPickedDay, latestPickedDay)
            : suggestions.Find(s => s.Kind != RangeSuggestionKind.UpToToday);
    }

    // The same for a new cleanup among the others. A pick continues after them. An export is of
    // the whole library, so it's for the latest free days up to its last photo: in a range of
    // days after it, nothing would match and everything be removed.
    public static RangeSuggestion? ToStartWith(
        DateOnly earliestPickedDay, DateOnly latestPickedDay, IReadOnlyCollection<Cleanup> cleanups, DateOnly today, DateOnly? lastDayInExport = null)
    {
        RangeSuggestion? Between(CleanupNeighbors neighbors) =>
            ToStartWith(earliestPickedDay, latestPickedDay, neighbors, today, lastDayInExport);

        if (lastDayInExport is not { } lastWholeDay)
            return Between(CleanupNeighbors.For(cleanups, null));
        var lastDay = latestPickedDay < lastWholeDay ? latestPickedDay : lastWholeDay;
        return CleanupNeighbors.AroundLatestFreeDays(cleanups, earliestPickedDay, lastDay) is { } around ? Between(around) : null;
    }

    private static DateOnly FirstDayOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    private static DateOnly LastDayOfMonth(DateOnly day) =>
        new(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));
}
