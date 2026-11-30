using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.App.ViewModels;

public sealed class HistoryViewModel
{
    public HistoryViewModel()
    {
        var rangeOfCleanup = AppServices.Database.LoadCleanups()
            .ToDictionary(c => c.Id, c => DateRangeLabel.Format(c.From, c.To));
        foreach (var run in AppServices.Database.LoadRunsNewestFirst())
            Runs.Add(new HistoryRunViewModel(run, rangeOfCleanup.GetValueOrDefault(run.CleanupId)));
        _ = CheckStageRunsAsync();
    }

    // A stage run's record is how Review staged finds its photos, so it stays
    // while any of them are still in the stage folder (or can't be checked).
    // Checked in the background: a NAS that's off can take a while to answer.
    private async Task CheckStageRunsAsync()
    {
        var (everyStageRun, owners) = await Task.Run(() =>
        {
            var runs = StagedPhotos.LoadEveryStageRun(AppServices.Database);
            return (runs, new StagePathOwners(runs));
        });
        foreach (var row in Runs.Where(r => r.Run.Action == CleanupAction.Staged).ToList())
        {
            var stageRun = everyStageRun.First(r => r.Run.Id == row.Run.Id);
            bool stillStaged = await Task.Run(() =>
                !StagedPhotos.StillStaged([stageRun], owners).IsVerifiedEmpty);
            row.IsCheckingStagedPhotos = false;
            row.CanRemove = !stillStaged;
        }
    }

    public ObservableCollection<HistoryRunViewModel> Runs { get; } = [];

    public bool HasNoRuns => Runs.Count == 0;

    // Only the record goes; the files stay wherever the run put them.
    public void Remove(HistoryRunViewModel run)
    {
        AppServices.Database.RemoveRun(run.Run.Id);
        Runs.Remove(run);
    }
}

public sealed partial class HistoryRunViewModel(CleanupRun run, string? cleanupRange) : ObservableObject
{
    public CleanupRun Run { get; } = run;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveToolTip))]
    public partial bool IsCheckingStagedPhotos { get; set; } = run.Action == CleanupAction.Staged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoveToolTip))]
    public partial bool CanRemove { get; set; } = run.Action != CleanupAction.Staged;

    public string RemoveToolTip => CanRemove ? AppText.Strings.Get("History_RemoveTooltip")
        : IsCheckingStagedPhotos ? AppText.Strings.Get("History_CheckingStaged")
        : AppText.Strings.Get("History_StillStaged");

    // Day and month names in the app's language.
    public string WhenText => Run.RanAt.ToLocalTime().ToString(AppText.Strings.Get("Pattern_HistoryWhen"), DisplayLanguage.Culture);

    public string Title => Run.Action switch
    {
        CleanupAction.Staged => AppText.Strings.Plural("History_StagedPhotos", Run.SucceededCount),
        CleanupAction.MovedBack => AppText.Strings.Plural("History_MovedBackPhotos", Run.SucceededCount),
        _ => AppText.Strings.Plural("History_DeletedPhotos", Run.SucceededCount),
    } + (Run.Action == CleanupAction.Deleted && Run.FreedBytes > 0 ? " · " + AppText.Strings.Format("History_Freed", FileSizeText.Format(Run.FreedBytes)) : "");

    public string TargetGlyph => ShellPage.TargetGlyph(Run.Target);

    public string Details => string.Join(" · ", new[]
    {
        Run.Target.Name,
        cleanupRange is null ? null : AppText.Strings.Format("History_CleanupRange", cleanupRange),
        Run.FailedCount > 0 ? AppText.Strings.Format("History_Failed", Run.FailedCount) : null,
    }.OfType<string>());

    public string WhereText => Run.Action == CleanupAction.Staged ? AppText.Strings.Format("History_MovedTo", Run.Destination)
        : Run.Action == CleanupAction.MovedBack ? AppText.Strings.Format("History_MovedBackTo", Run.Target.FolderPath)
        : Run.WentToRecycleBin ?? CleanupFlowViewModel.DeletesGoToRecycleBin(Run.Target) ? AppText.Strings.Get("History_ToRecycleBin")
        : AppText.Strings.Get("History_DeletedOnNas");

    public bool IsInterrupted => Run.Status == RunStatus.Interrupted;

    public bool CanOpenFolder => Run.Action == CleanupAction.Staged && Run.Destination is not null;

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (Run.Destination is { } folder && await Task.Run(() => Directory.Exists(folder)))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        else
            ShellPage.Current?.ShowToast(AppText.Strings.Get("Toast_StageFolderGone"), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
    }
}
