using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;

namespace PhotoRecull.App.ViewModels;

public enum LibraryCardStatus
{
    NotCleaned,
    Picked,
    ReadyToAct,
    Staged,
    Done,
}

public sealed class LibraryCardViewModel
{
    private LibraryCardViewModel(
        LibraryEntry entry, string rangeLabel, LibraryCardStatus status,
        string? pickedLine, string stateLine, string actionText, IRelayCommand actionCommand)
    {
        Entry = entry;
        RangeLabel = rangeLabel;
        Status = status;
        PickedLine = pickedLine;
        StateLine = stateLine;
        ActionText = actionText;
        ActionCommand = actionCommand;
    }

    public LibraryEntry Entry { get; }
    public string RangeLabel { get; }
    public string DaysLabel => AppText.Strings.Plural("Library_Days", Entry.DayCount);
    public LibraryCardStatus Status { get; }
    public string StatusText => StatusLabel(Status);
    public string? PickedLine { get; }
    public string StateLine { get; }
    public string ActionText { get; }
    public IRelayCommand ActionCommand { get; }
    public bool IsNotCleanedGap => Entry is NotCleanedGap;
    public bool IsReadyToAct => Status == LibraryCardStatus.ReadyToAct;
    public Cleanup? Cleanup => (Entry as CleanupEntry)?.Cleanup;
    public bool CanBeDiscarded => Cleanup?.CanBeDiscarded == true;

    public static string StatusLabel(LibraryCardStatus status) => status switch
    {
        LibraryCardStatus.NotCleaned => AppText.Strings.Get("Status_NotCleaned"),
        LibraryCardStatus.Picked => AppText.Strings.Get("Status_Picked"),
        LibraryCardStatus.ReadyToAct => AppText.Strings.Get("Status_ReadyToAct"),
        LibraryCardStatus.Staged => AppText.Strings.Get("Status_Staged"),
        _ => AppText.Strings.Get("Status_Done"),
    };

    public static LibraryCardStatus StatusOf(CleanupState state) => state switch
    {
        CleanupState.Picked => LibraryCardStatus.Picked,
        CleanupState.ReadyToAct => LibraryCardStatus.ReadyToAct,
        CleanupState.Staged => LibraryCardStatus.Staged,
        _ => LibraryCardStatus.Done,
    };

    public static LibraryCardViewModel ForGap(NotCleanedGap gap, DateOnly today, Action<LibraryEntry> startCleanup) =>
        new(gap,
            gap.To == today ? DateRangeLabel.FormatUntilToday(gap.From) : DateRangeLabel.Format(gap.From, gap.To),
            LibraryCardStatus.NotCleaned,
            pickedLine: null,
            stateLine: AppText.Strings.Get("Library_GapNotCleaned"),
            actionText: AppText.Strings.Get("Library_NewCleanup"),
            new RelayCommand(() => startCleanup(gap)));

    public static LibraryCardViewModel ForCleanup(Cleanup cleanup, Action<LibraryEntry> openCleanup)
    {
        var entry = new CleanupEntry(cleanup);
        var (stateLine, actionText) = cleanup.State switch
        {
            CleanupState.Picked => (AppText.Strings.Get("Library_NotScanned"), AppText.Strings.Get("Library_Continue")),
            CleanupState.ReadyToAct => (AppText.Strings.Format("Library_ToRemove", cleanup.ToRemoveCount ?? 0), AppText.Strings.Get("Library_ContinueReview")),
            CleanupState.Staged => (AppText.Strings.Format("Library_StagedWaiting", cleanup.StagedCount), AppText.Strings.Get("Library_ReviewStaged")),
            _ => (AppText.Strings.Format("Library_RemovedAndFreed", cleanup.RemovedCount, FileSizeText.Format(cleanup.FreedBytes)), AppText.Strings.Get("Library_RunAgain")),
        };
        return new(entry,
            DateRangeLabel.Format(cleanup.From, cleanup.To),
            StatusOf(cleanup.State),
            AppText.Strings.Format("Library_PhotosPicked", cleanup.PickedCount),
            stateLine,
            actionText,
            new RelayCommand(() => openCleanup(entry)));
    }
}
