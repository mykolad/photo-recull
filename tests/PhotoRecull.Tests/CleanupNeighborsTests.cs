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

    [Theory]
    // Made the day after its last photo, or months later: the days since then have no photos.
    [InlineData("2026-09-19")]
    [InlineData("2026-12-10")]
    public void AnExport_WithTheLatestMonthCleanedUp_IsForTheDaysBeforeIt(string lastDayInExport)
    {
        var range = RangeSuggestions.ToStartWith(new(2026, 3, 10), new(2026, 9, 20), [_september], today: new(2026, 12, 25),
            DateOnly.Parse(lastDayInExport, System.Globalization.CultureInfo.InvariantCulture))!;

        Assert.Equal((new DateOnly(2026, 3, 1), new DateOnly(2026, 8, 31)), (range.From, range.To));
    }

    [Fact]
    public void AnExport_NeverStartsWithDaysAfterItsLastPhoto()
    {
        var untilTheLastPhoto = CleanupFor(new(2026, 9, 1), new(2026, 9, 22));

        var range = RangeSuggestions.ToStartWith(new(2026, 3, 10), new(2026, 9, 20), [untilTheLastPhoto], today: new(2026, 12, 25), lastDayInExport: new(2026, 12, 10))!;

        Assert.Equal((new DateOnly(2026, 3, 1), new DateOnly(2026, 8, 31)), (range.From, range.To));
    }

    [Fact]
    public void AnExport_AfterTheOtherCleanups_ContinuesAfterThem()
    {
        var range = RangeSuggestions.ToStartWith(new(2026, 3, 10), new(2026, 9, 20), [_may, _july], today: new(2026, 12, 25), lastDayInExport: new(2026, 12, 10))!;

        Assert.Equal((new DateOnly(2026, 8, 1), new DateOnly(2026, 9, 30)), (range.From, range.To));
    }

    [Fact]
    public void AnExport_WithEveryDayCleanedUp_IsTurnedDown() =>
        Assert.Null(RangeSuggestions.ToStartWith(new(2026, 9, 2), new(2026, 9, 20), [_september], today: new(2026, 12, 25), lastDayInExport: new(2026, 12, 10)));
}
