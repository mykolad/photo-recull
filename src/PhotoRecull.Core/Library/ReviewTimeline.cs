using System.Globalization;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Core.Library;

public enum ReviewMark
{
    Stays,
    KeptByYou,
    ToRemove,
}

// What Review shows. To remove comes first: it's what the person has to check.
public enum ReviewFilter
{
    ToRemove,
    Staying,
    All,
}

// One press of the shutter: a single photo, or a burst shown as one stack.
// Frames are newest first; Shown are the frames the filter lets through.
public sealed record TimelineStack(List<PhotoFile> Frames, List<PhotoFile> Shown, int SpanSeconds)
{
    public bool IsBurst => Frames.Count > 1;
}

// Day is null for photos without a capture time (only ever in Skipped). Photos
// are all of the day's photos, including those the filter hides, so the day's
// counts don't change with the filter.
public sealed record TimelineDay(DateOnly? Day, List<PhotoFile> Photos, List<TimelineStack> Stacks);

public static class ReviewTimeline
{
    // Photos you kept by hand are both staying and candidates, so they show
    // under either filter and can be undone from there.
    public static bool IsShown(ReviewMark mark, ReviewFilter filter) => filter switch
    {
        ReviewFilter.Staying => mark != ReviewMark.ToRemove,
        ReviewFilter.ToRemove => mark != ReviewMark.Stays,
        _ => true,
    };

    // Bursts are found among all photos, so a filtered stack is still the same
    // burst; stacks and days the filter empties are left out. Under To remove a
    // burst with a frame to remove shows whole: the frame that stays is why the
    // others go.
    public static List<TimelineDay> NewestFirst(
        IEnumerable<PhotoFile> photos, Func<PhotoFile, ReviewMark> markOf, ReviewFilter filter, TimeZoneInfo dayTimeZone) =>
        ReviewGrouping.NewestFirstByDayWithBursts(photos, dayTimeZone)
            .Select(day => new TimelineDay(day.Day, day.Groups.SelectMany(g => g.Photos).ToList(), day.Groups
                .Select(group => new TimelineStack(group.Photos, Shown(group, markOf, filter), group.SpanSeconds))
                .Where(stack => stack.Shown.Count > 0)
                .ToList()))
            .Where(day => day.Stacks.Count > 0)
            .ToList();

    private static List<PhotoFile> Shown(BurstGroup group, Func<PhotoFile, ReviewMark> markOf, ReviewFilter filter)
    {
        var shown = group.Photos.Where(p => IsShown(markOf(p), filter)).ToList();
        return filter == ReviewFilter.ToRemove && group.IsBurst && shown.Count > 0 ? group.Photos : shown;
    }

    // The frame that stays stands for the burst, like the top pick of a stack in
    // Google Photos; a burst that goes entirely shows its newest frame.
    public static T Cover<T>(IReadOnlyList<T> newestFirst, Func<T, ReviewMark> markOf) =>
        newestFirst.FirstOrDefault(frame => markOf(frame) != ReviewMark.ToRemove) ?? newestFirst[0];

    public static string StackCaption(int staying, int toRemove, int shown, CultureInfo? culture = null)
    {
        var text = CoreText.Strings;
        int total = staying + toRemove;
        var caption = (staying, toRemove) switch
        {
            (_, 0) => text.PluralIn(culture, "Review_AllStay", total),
            (0, _) => text.PluralIn(culture, "Review_AllGo", total),
            _ => $"{text.PluralIn(culture, "Review_Stays", staying)} · {text.PluralIn(culture, "Review_Goes", toRemove)}",
        };
        return shown < total ? $"{caption} · {text.FormatIn(culture, "Review_SomeShown", shown, total)}" : caption;
    }

    public static string DayCaption(int staying, int toRemove, CultureInfo? culture = null)
    {
        var text = CoreText.Strings;
        return (staying, toRemove) switch
        {
            (_, 0) => text.PluralIn(culture, "Review_Stays", staying),
            (0, _) => text.PluralIn(culture, "Review_ToRemove", toRemove),
            _ => $"{text.PluralIn(culture, "Review_Stays", staying)} · {text.PluralIn(culture, "Review_ToRemove", toRemove)}",
        };
    }
}
