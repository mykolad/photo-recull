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

    // The export's photos are from 10 March, 20 June and 20 September.
    private static readonly DateOnly[] ExportedDays = [new(2026, 3, 10), new(2026, 6, 20), new(2026, 9, 20)];

    private static (DateOnly From, DateOnly To)? RangeOfExport(DateOnly lastDayInExport, params Cleanup[] cleanups) =>
        RangeSuggestions.ToStartWith(ExportedDays, cleanups, today: new(2026, 12, 25), lastDayInExport) is { } range ? (range.From, range.To) : null;

    [Fact]
    public void AnExport_AfterTheOtherCleanups_ContinuesAfterThem() =>
        Assert.Equal((new(2026, 8, 1), new(2026, 9, 30)), RangeOfExport(new(2026, 12, 10), _may, _july));

    [Theory]
    // Made the day before its last photo, or months later: the days since then have no photos.
    [InlineData("2026-09-19")]
    [InlineData("2026-12-10")]
    public void AnExport_WithTheLatestMonthCleanedUp_IsForTheDaysBeforeIt(string lastDayInExport) =>
        Assert.Equal((new(2026, 3, 1), new(2026, 8, 31)),
            RangeOfExport(DateOnly.Parse(lastDayInExport, System.Globalization.CultureInfo.InvariantCulture), _september));

    [Fact]
    public void AnExport_NeverStartsWithDaysAfterItsLastPhoto() =>
        Assert.Equal((new(2026, 3, 1), new(2026, 8, 31)), RangeOfExport(new(2026, 12, 10), CleanupFor(new(2026, 9, 1), new(2026, 9, 22))));

    [Fact]
    public void AnExport_NeverStartsWithDaysBetweenItsPhotos() =>
        Assert.Equal((new(2026, 3, 1), new(2026, 5, 31)), RangeOfExport(new(2026, 12, 10), CleanupFor(new(2026, 6, 1), new(2026, 6, 30)), _september));

    [Fact]
    public void AnExport_WithEveryPhotosDayCleanedUp_IsTurnedDown() =>
        Assert.Null(RangeOfExport(new(2026, 12, 10), CleanupFor(new(2026, 3, 1), new(2026, 6, 30)), _september));
}
