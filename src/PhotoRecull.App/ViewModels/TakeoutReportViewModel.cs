using System.Globalization;
using PhotoRecull.App.Localization;
using PhotoRecull.Core;

namespace PhotoRecull.App.ViewModels;

public sealed record TakeoutReportRow(string Label, string Value);

// What a Google Takeout export held, shown before it's used: how many files of which type,
// and what couldn't be read, to retry or to skip knowingly.
public sealed class TakeoutReportViewModel(TakeoutRead read)
{
    private const int ProblemsShown = 5;

    public TakeoutRead Read => read;

    public bool HasProblems => read.Problems.Count > 0;

    public string Heading => HasProblems
        ? AppText.Strings.Plural("Takeout_CouldntRead", read.Problems.Count)
        : AppText.Strings.Plural("Takeout_PhotosFound", read.Timestamps.Count);

    public IReadOnlyList<TakeoutReportRow> Rows { get; } = [.. RowsOf(read)];

    public IReadOnlyList<TakeoutProblem> ShownProblems { get; } = [.. read.Problems.Take(ProblemsShown)];

    public string MoreProblemsText => read.Problems.Count > ProblemsShown
        ? AppText.Strings.Plural("Takeout_MoreProblems", read.Problems.Count - ProblemsShown)
        : "";

    private static IEnumerable<TakeoutReportRow> RowsOf(TakeoutRead read)
    {
        yield return new TakeoutReportRow(AppText.Strings.Get("Takeout_FilesAnalyzed"), Number(read.FilesAnalyzed));
        if (read.PhotosAndVideos.Count > 0)
            yield return new TakeoutReportRow(AppText.Strings.Get("Takeout_PhotosAndVideos"), ListOf(read.PhotosAndVideos));
        yield return new TakeoutReportRow(AppText.Strings.Get("Takeout_Details"), Number(read.JsonFiles));
        if (read.SkippedTypes.Count > 0)
            yield return new TakeoutReportRow(AppText.Strings.Get("Takeout_SkippedTypes"), ListOf(read.SkippedTypes));
        if (read.Trashed > 0)
            yield return new TakeoutReportRow(AppText.Strings.Get("Takeout_InTrash"), Number(read.Trashed));
        if (read.OtherProductsFiles > 0)
            yield return new TakeoutReportRow(AppText.Strings.Get("Takeout_OtherProducts"), Number(read.OtherProductsFiles));
    }

    private static string ListOf(IEnumerable<TakeoutFileType> types) => string.Join(" · ", types.Select(t =>
        $"{Number(t.Count)} {(t.Name.Length > 0 ? t.Name : AppText.Strings.Get("Takeout_NoExtension"))}"));

    private static string Number(int count) => count.ToString("N0", CultureInfo.CurrentCulture);
}
