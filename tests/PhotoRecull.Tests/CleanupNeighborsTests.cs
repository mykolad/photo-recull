using PhotoRecull.Core.Library;

namespace PhotoRecull.Tests;

public class CleanupNeighborsTests
{
    private static Cleanup CleanupFor(DateOnly from, DateOnly to) =>
        new(Guid.NewGuid(), from, to, CleanupState.Done, PickedCount: 1,
            PickedAt: DateTimeOffset.UtcNow, LastActivityAt: DateTimeOffset.UtcNow);

    private readonly Cleanup _may = CleanupFor(new(2026, 5, 1), new(2026, 5, 31));
    private readonly Cleanup _july = CleanupFor(new(2026, 7, 1), new(2026, 7, 31));
    private readonly Cleanup _september = CleanupFor(new(2026, 9, 1), new(2026, 9, 30));

    [Fact]
    public void NewCleanup_ContinuesAfterTheLatestCleanup()
    {
        var neighbors = CleanupNeighbors.For([_july, _may, _september], current: null);

        Assert.Equal(new DateOnly(2026, 9, 30), neighbors.PreviousCleanupEnd);
        Assert.Null(neighbors.NextCleanupStart);
        Assert.Equal(new DateOnly(2026, 10, 1), neighbors.EarliestAllowedStart);
    }

    [Fact]
    public void ExistingCleanup_IsBoundedByTheCleanupsBeforeAndAfterIt()
    {
        var neighbors = CleanupNeighbors.For([_may, _july, _september], _july);

        Assert.Equal(new DateOnly(2026, 5, 31), neighbors.PreviousCleanupEnd);
        Assert.Equal(new DateOnly(2026, 9, 1), neighbors.NextCleanupStart);
        Assert.Equal(new DateOnly(2026, 8, 31), neighbors.LatestAllowedEnd);
    }

    [Fact]
    public void NoOtherCleanups_NoBounds()
    {
        var neighbors = CleanupNeighbors.For([_july], _july);

        Assert.Null(neighbors.EarliestAllowedStart);
        Assert.Null(neighbors.LatestAllowedEnd);
    }

    [Theory]
    // Between July and September; before May, when the days asked for end in it; none left.
    [InlineData("2026-03-10", "2026-09-20", "2026-07-31", "2026-09-01")]
    [InlineData("2026-03-10", "2026-05-20", null, "2026-05-01")]
    [InlineData("2026-05-10", "2026-05-20", null, null, false)]
    public void TheLatestFreeDays_AreTheLastOnesNoCleanupHas(string first, string last, string? previousEnd, string? nextStart, bool anyFree = true)
    {
        static DateOnly? Day(string? text) => text is null ? null : DateOnly.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var around = CleanupNeighbors.AroundLatestFreeDays([_july, _may, _september], Day(first)!.Value, Day(last)!.Value);

        Assert.Equal(anyFree ? new CleanupNeighbors(Day(previousEnd), Day(nextStart)) : null, around);
    }

    [Fact]
    public void AnExport_WithTheLatestMonthCleanedUp_IsForTheDaysBeforeIt()
    {
        DateOnly earliest = new(2026, 3, 10), latest = new(2026, 9, 20), lastDayInExport = new(2026, 9, 19);

        var range = RangeSuggestions.ToStartWith(earliest, latest,
            CleanupNeighbors.AroundLatestFreeDays([_september], earliest, lastDayInExport)!, new(2026, 10, 1), lastDayInExport)!;

        Assert.Equal((new DateOnly(2026, 3, 1), new DateOnly(2026, 8, 31)), (range.From, range.To));
    }
}
