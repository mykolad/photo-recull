using PhotoRecull.Core.Library;

namespace PhotoRecull.Tests;

public class LibraryOverviewTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    private static Cleanup CleanupOf(DateOnly from, DateOnly to, DateTimeOffset? firstRunAt = null) =>
        new(Guid.NewGuid(), from, to, CleanupState.Done, 10, DateTimeOffset.Now, DateTimeOffset.Now) { FirstRunAt = firstRunAt };

    private static FreedByDelete Delete(Cleanup cleanup, DateTimeOffset ranAt, long bytes, int photos = 1) =>
        new(cleanup.Id, ranAt, photos, bytes);

    private static DateTimeOffset On(int year, int month, int day) => new(year, month, day, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NextCleanup_WithNoCleanups_IsTheFirst()
    {
        var facts = LibraryOverview.NextCleanup([], Today);

        Assert.True(facts.IsFirst);
        Assert.Null(facts.StartFrom);
    }

    [Fact]
    public void NextCleanup_CountsFromTheDayAfterTheLastCoveredDayToToday()
    {
        var facts = LibraryOverview.NextCleanup([CleanupOf(new(2026, 9, 1), new(2026, 9, 30)), CleanupOf(new(2026, 10, 1), new(2026, 10, 31))], Today);

        Assert.Equal(new DateOnly(2026, 11, 1), facts.StartFrom);
        Assert.Equal(40, facts.UncoveredDays);
        Assert.False(facts.IsCaughtUp);
    }

    [Fact]
    public void NextCleanup_CoveredUpToToday_IsCaughtUp() =>
        Assert.True(LibraryOverview.NextCleanup([CleanupOf(new(2026, 11, 1), Today)], Today).IsCaughtUp);

    [Fact]
    public void NextCleanup_NeedsTwoCleanupsThatRan_ForAUsualInterval()
    {
        var facts = LibraryOverview.NextCleanup(
            [CleanupOf(new(2026, 10, 1), new(2026, 10, 31), On(2026, 11, 2)), CleanupOf(new(2026, 9, 1), new(2026, 9, 30))], Today);

        Assert.Null(facts.UsualIntervalDays);
        Assert.Null(facts.CadenceFill);
    }

    [Fact]
    public void NextCleanup_UsualInterval_AveragesTheLastSixCleanupsFirstRuns()
    {
        // Seven cleanups, each first run 49 days after the last, but the oldest 300 days before.
        var firstRuns = new[] { On(2025, 1, 1) }.Concat(Enumerable.Range(0, 6).Select(i => On(2025, 6, 1).AddDays(49 * i))).ToList();
        var cleanups = firstRuns.Select((run, i) => CleanupOf(new DateOnly(2025, 1, 1).AddDays(i), new DateOnly(2025, 1, 1).AddDays(i), run)).ToList();
        cleanups.Add(CleanupOf(new(2026, 10, 1), new(2026, 10, 31)));

        var facts = LibraryOverview.NextCleanup(cleanups, Today);

        Assert.Equal(49, facts.UsualIntervalDays);
        Assert.Equal(7, facts.UsualIntervalWeeks);
        Assert.Equal(40 / 49.0, facts.CadenceFill!.Value, 3);
        Assert.False(facts.IsLongerThanUsual);
    }

    [Fact]
    public void NextCleanup_PastTheUsualInterval_IsLongerThanUsual_AndFullAtMost()
    {
        var facts = LibraryOverview.NextCleanup(
            [CleanupOf(new(2026, 8, 1), new(2026, 8, 31), On(2026, 9, 1)), CleanupOf(new(2026, 9, 1), new(2026, 9, 30), On(2026, 9, 15))],
            Today);

        Assert.Equal(14, facts.UsualIntervalDays);
        Assert.True(facts.IsLongerThanUsual);
        Assert.Equal(1, facts.CadenceFill);
    }

    [Fact]
    public void Freed_CountsSpaceInTheYearItWasFreed_NotThePhotosYear()
    {
        var december = CleanupOf(new(2025, 12, 1), new(2025, 12, 31));
        var runs = new[]
        {
            Delete(december, On(2025, 12, 31), 100),
            Delete(december, On(2026, 1, 3), 50, photos: 2),
        };

        var freed = LibraryOverview.Freed(runs, [december], 2026, TimeZoneInfo.Utc);

        Assert.Equal(50, freed.Bytes);
        Assert.Equal(2, freed.PhotosRemoved);
        Assert.Equal(1, freed.Cleanups);
        Assert.Equal(100, freed.LastYearBytes);
        var bar = Assert.Single(freed.Bars);
        Assert.Equal((new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31), 50L, false), (bar.From, bar.To, bar.Bytes, bar.IsMonth));
    }

    [Fact]
    public void Freed_HasABarPerCleanup_InTheOrderTheyFreedSpace()
    {
        var october = CleanupOf(new(2026, 10, 1), new(2026, 10, 31));
        var september = CleanupOf(new(2026, 9, 1), new(2026, 9, 30));

        var freed = LibraryOverview.Freed(
            [Delete(october, On(2026, 11, 2), 30), Delete(september, On(2026, 10, 2), 20), Delete(october, On(2026, 11, 5), 5)],
            [october, september], 2026, TimeZoneInfo.Utc);

        Assert.Equal([20L, 35L], freed.Bars.Select(b => b.Bytes));
        Assert.Equal([september.Id, october.Id], freed.Bars.Select(b => b.CleanupId!.Value));
    }

    [Fact]
    public void Freed_PastTwelveCleanups_HasABarPerMonth()
    {
        var cleanups = Enumerable.Range(0, 13).Select(i => CleanupOf(new DateOnly(2025, 1, 1).AddDays(i), new DateOnly(2025, 1, 1).AddDays(i))).ToList();
        var runs = cleanups.Select((c, i) => Delete(c, On(2026, i < 7 ? 3 : 4, 1 + i), 10)).ToList();

        var freed = LibraryOverview.Freed(runs, cleanups, 2026, TimeZoneInfo.Utc);

        Assert.All(freed.Bars, b => Assert.True(b.IsMonth));
        Assert.Equal([(3, 70L), (4, 60L)], freed.Bars.Select(b => (b.From.Month, b.Bytes)));
    }

    [Fact]
    public void Freed_CountsACleanupThatFreedSpace_EvenWithNoWholePhotoRemoved()
    {
        // A Live Photo's video went, its still failed.
        var october = CleanupOf(new(2026, 10, 1), new(2026, 10, 31));

        var freed = LibraryOverview.Freed([Delete(october, On(2026, 11, 2), 40, photos: 0)], [october], 2026, TimeZoneInfo.Utc);

        Assert.Equal((40L, 0, 1), (freed.Bytes, freed.PhotosRemoved, freed.Cleanups));
    }

    [Fact]
    public void Freed_CountsADeleteInTheYearAndMonthItRanWhereTheUserIs()
    {
        var cleanups = Enumerable.Range(0, 13).Select(i => CleanupOf(new DateOnly(2025, 1, 1).AddDays(i), new DateOnly(2025, 1, 1).AddDays(i))).ToList();
        // 00:30 on 1 January in UTC+2 is still 31 December in UTC.
        var newYearsNight = new DateTimeOffset(2025, 12, 31, 22, 30, 0, TimeSpan.Zero);
        var runs = cleanups.Select((c, i) => Delete(c, i == 0 ? newYearsNight : On(2026, 3, 1 + i), 10)).ToList();
        var utcPlus2 = TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");

        var freed = LibraryOverview.Freed(runs, cleanups, 2026, utcPlus2);

        Assert.Equal(130, freed.Bytes);
        Assert.Equal(0, freed.LastYearBytes);
        Assert.Equal([(1, 10L), (3, 120L)], freed.Bars.Select(b => (b.From.Month, b.Bytes)));
    }
}
