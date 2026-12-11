using PhotoRecull.Core.Library;

namespace PhotoRecull.Tests;

public class ClosestKeptTests
{
    private static DateTimeOffset At(int day, int hour, int minute, int second) =>
        new(2026, 7, day, hour, minute, second, TimeSpan.Zero);

    private static readonly DateTimeOffset[] Kept = [At(14, 10, 0, 0), At(14, 12, 0, 0), At(15, 9, 0, 0)];

    private static ClosestKept<DateTimeOffset> Lookup() => new(Kept, t => t, TimeZoneInfo.Utc);

    [Fact]
    public void FindsTheNearestKeptPhoto_EarlierOrLater()
    {
        Assert.Equal((At(14, 10, 0, 0), TimeSpan.FromMinutes(-2) - TimeSpan.FromSeconds(37)), Lookup().Find(At(14, 10, 2, 37)));
        Assert.Equal((At(14, 12, 0, 0), TimeSpan.FromMinutes(5)), Lookup().Find(At(14, 11, 55, 0)));
    }

    [Fact]
    public void BeforeTheFirstOrAfterTheLast_UsesTheEnds()
    {
        Assert.Equal(At(14, 10, 0, 0), Lookup().Find(At(14, 6, 0, 0))?.Photo);
        Assert.Equal(At(14, 12, 0, 0), Lookup().Find(At(14, 23, 0, 0))?.Photo);
    }

    [Fact]
    public void OnlyLooksAtTheSameDay() =>
        // Ten minutes from 15 Jul 09:00, but on the day before, which has kept photos of its own.
        Assert.Equal(At(14, 12, 0, 0), Lookup().Find(At(14, 23, 50, 0))?.Photo);

    [Fact]
    public void NothingKeptThatDay_FindsNothing() =>
        Assert.Null(Lookup().Find(At(16, 9, 0, 0)));

    [Fact]
    public void TheDayFollowsTheTimeZone()
    {
        // 23:30 UTC on 14 Jul is already 15 Jul at UTC+3, the day of the 09:00 kept photo.
        var kyiv = TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
        var lookup = new ClosestKept<DateTimeOffset>(Kept, t => t, kyiv);

        Assert.Equal(At(15, 9, 0, 0), lookup.Find(At(14, 23, 30, 0))?.Photo);
    }
}
