using PhotoRecull.Core.Library;

namespace PhotoRecull.Tests;

public class RangeSuggestionsTests
{
    private static readonly DateOnly Today = new(2026, 10, 28);

    [Fact]
    public void DesignExample_LastCleanupEnds31Jul_PickSpans2AugTo25Sep()
    {
        var neighbors = new CleanupNeighbors(PreviousCleanupEnd: new(2026, 7, 31), NextCleanupStart: null);

        var suggestions = RangeSuggestions.For(new(2026, 8, 2), new(2026, 9, 25), neighbors, Today);

        Assert.Equal(
        [
            new RangeSuggestion(RangeSuggestionKind.WholeMonths, "Whole months", new(2026, 8, 1), new(2026, 9, 30)),
            new RangeSuggestion(RangeSuggestionKind.PickedPhotosOnly, "Picked photos only", new(2026, 8, 2), new(2026, 9, 25)),
            new RangeSuggestion(RangeSuggestionKind.FromLastCleanup, "From last cleanup", new(2026, 8, 1), new(2026, 9, 25)),
            new RangeSuggestion(RangeSuggestionKind.UpToToday, "Up to today", new(2026, 8, 1), Today),
        ], suggestions);
    }

    [Fact]
    public void AnExportOfTwoWeeksAgo_IsntSuggestedForTheDaysSince()
    {
        var suggestions = RangeSuggestions.For(new(2026, 8, 2), new(2026, 10, 14), new CleanupNeighbors(new(2026, 7, 31), null), Today, new(2026, 10, 13));

        Assert.All(suggestions.Where(s => s.Kind != RangeSuggestionKind.UpToToday), s => Assert.Equal(new(2026, 10, 13), s.To));
        Assert.Equal(RangeSuggestionKind.WholeMonths, suggestions[0].Kind);
    }

    [Fact]
    public void WhenTheLastCleanupCoversThePick_APickStartsAfterIt_AndAnExportIsTurnedDown()
    {
        var neighbors = new CleanupNeighbors(PreviousCleanupEnd: new(2026, 10, 15), NextCleanupStart: null);
        DateOnly earliest = new(2026, 8, 2), latest = new(2026, 9, 25);

        var ofPick = RangeSuggestions.ToStartWith(earliest, latest, neighbors, Today)!;
        Assert.Equal((new DateOnly(2026, 10, 16), Today), (ofPick.From, ofPick.To));
        Assert.Null(RangeSuggestions.ToStartWith(earliest, latest, neighbors, Today, lastDayInExport: new(2026, 10, 13)));
    }

    [Fact]
    public void NoPreviousCleanup_NoFromLastCleanup()
    {
        var suggestions = RangeSuggestions.For(new(2026, 8, 2), new(2026, 9, 25), new CleanupNeighbors(null, null), Today);

        Assert.Equal(["Whole months", "Picked photos only", "Up to today"], suggestions.Select(s => s.Label));
    }

    [Fact]
    public void UpToToday_IsLeftOutWhenWholeMonthsAlreadyEndsToday()
    {
        var suggestions = RangeSuggestions.For(new(2026, 10, 2), new(2026, 10, 20), new CleanupNeighbors(null, null), Today);

        Assert.DoesNotContain(suggestions, s => s.Kind == RangeSuggestionKind.UpToToday);
    }

    [Fact]
    public void UpToToday_StopsTheDayBeforeTheNextCleanup()
    {
        var upToToday = RangeSuggestions.For(new(2026, 8, 2), new(2026, 8, 20),
            new CleanupNeighbors(null, NextCleanupStart: new(2026, 9, 10)), Today).Single(s => s.Kind == RangeSuggestionKind.UpToToday);

        Assert.Equal(new DateOnly(2026, 9, 9), upToToday.To);
    }

    [Fact]
    public void WholeMonths_NeverStartsBeforeTheDayAfterThePreviousCleanup()
    {
        var neighbors = new CleanupNeighbors(PreviousCleanupEnd: new(2026, 8, 10), NextCleanupStart: null);

        var wholeMonths = RangeSuggestions.For(new(2026, 8, 12), new(2026, 9, 25), neighbors, Today)[0];

        Assert.Equal(new DateOnly(2026, 8, 11), wholeMonths.From);
    }

    [Fact]
    public void WholeMonths_NeverEndsAfterTodayOrTheDayBeforeTheNextCleanup()
    {
        var endsToday = RangeSuggestions.For(new(2026, 10, 2), new(2026, 10, 20), new CleanupNeighbors(null, null), Today)[0];
        var endsBeforeNext = RangeSuggestions.For(new(2026, 8, 2), new(2026, 8, 20),
            new CleanupNeighbors(null, NextCleanupStart: new(2026, 8, 25)), Today)[0];

        Assert.Equal(Today, endsToday.To);
        Assert.Equal(new DateOnly(2026, 8, 24), endsBeforeNext.To);
    }

    [Fact]
    public void DuplicateRanges_AreShownOnce()
    {
        // The pick covers whole months and starts the day after the previous cleanup,
        // so the first three suggestions are the same range.
        var neighbors = new CleanupNeighbors(PreviousCleanupEnd: new(2026, 7, 31), NextCleanupStart: null);

        var suggestions = RangeSuggestions.For(new(2026, 8, 1), new(2026, 8, 31), neighbors, Today);

        Assert.Equal(
        [
            new RangeSuggestion(RangeSuggestionKind.WholeMonths, "Whole months", new(2026, 8, 1), new(2026, 8, 31)),
            new RangeSuggestion(RangeSuggestionKind.UpToToday, "Up to today", new(2026, 8, 1), Today),
        ], suggestions);
    }
}
