using PhotoRecull.Core;
using PhotoRecull.Core.Library;

namespace PhotoRecull.Tests;

public class PhotosByDayTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
    private static readonly DateOnly Today = new(2026, 11, 15);

    private static PhotoFile TakenAt(int month, int day, int hourUtc, string name = "a.heic") =>
        new(name, name, new DateTimeOffset(2026, month, day, hourUtc, 0, 0, TimeSpan.Zero), IsIphone: true, TimestampSource: "exif");

    private static Cleanup CleanupOf(DateOnly from, DateOnly to, CleanupState state, int pickedDay = 1) =>
        new(Guid.NewGuid(), from, to, state, PickedCount: 1, PickedAt: new DateTimeOffset(2026, 11, pickedDay, 0, 0, 0, TimeSpan.Zero),
            LastActivityAt: DateTimeOffset.UnixEpoch);

    // 22:30 UTC on 3 Oct is already 4 Oct where the photos were scanned.
    [Fact]
    public void DayCounts_ByCaptureDayWhereScanned_TheBusiestBackupPerDay_AndEveryDayOfTheRange()
    {
        var oneDrive = new[] { TakenAt(10, 3, 22), TakenAt(10, 4, 9), TakenAt(10, 5, 9) };
        var nas = new[] { TakenAt(10, 3, 22), TakenAt(10, 4, 9) };

        var counts = DayCounts.Of([oneDrive, nas], new(2026, 10, 3), new(2026, 10, 6), Kyiv);

        Assert.Equal(new Dictionary<DateOnly, int>
        {
            [new(2026, 10, 3)] = 0,
            [new(2026, 10, 4)] = 2,
            [new(2026, 10, 5)] = 1,
            [new(2026, 10, 6)] = 0,
        }, counts);
    }

    [Fact]
    public void Rows_NewestYearFirst_ScannedCleanupsCoverTheirDays_AndTheLaterPickWins()
    {
        var older = CleanupOf(new(2025, 12, 1), new(2026, 1, 10), CleanupState.Done, pickedDay: 1);
        var later = CleanupOf(new(2026, 1, 5), new(2026, 1, 20), CleanupState.ReadyToAct, pickedDay: 2);
        var notScanned = CleanupOf(new(2026, 2, 1), new(2026, 2, 28), CleanupState.Picked, pickedDay: 3);
        var counts = new Dictionary<Guid, Dictionary<DateOnly, int>>
        {
            [older.Id] = new() { [new(2026, 1, 4)] = 7 },
            [later.Id] = new() { [new(2026, 1, 5)] = 3 },
        };

        var rows = PhotosByDay.Rows([older, later, notScanned], counts, Today);

        Assert.Equal([2026, 2025], rows.Select(r => r.Year));
        Assert.Equal(365, rows[0].Days.Count);
        StripDay Day(int month, int day) => rows[0].Days.Single(d => d.Day == new DateOnly(2026, month, day));
        Assert.Equal((older, 7), (Day(1, 4).CoveredBy, Day(1, 4).Count));
        Assert.Equal((later, 3), (Day(1, 5).CoveredBy, Day(1, 5).Count));
        Assert.Equal(later, Day(1, 10).CoveredBy);
        Assert.Null(Day(1, 10).Count);
        Assert.False(Day(2, 10).IsCovered);
        Assert.Equal(older, rows[1].Days.Single(d => d.Day == new DateOnly(2025, 12, 31)).CoveredBy);
    }

    [Fact]
    public void Rows_WithNoCleanups_OnlyThisYear_NothingCovered()
    {
        var row = Assert.Single(PhotosByDay.Rows([], new Dictionary<Guid, Dictionary<DateOnly, int>>(), Today));
        Assert.Equal(2026, row.Year);
        Assert.DoesNotContain(row.Days, d => d.IsCovered);
    }
}
