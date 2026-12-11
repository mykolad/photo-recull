using CommunityToolkit.Mvvm.ComponentModel;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.ViewModels;

// One backup folder's line on the picked card while the scan runs.
public sealed partial class TargetScanRowViewModel(TargetSettings target) : ObservableObject
{
    public TargetSettings Target { get; } = target;

    public string Glyph => ShellPage.TargetGlyph(Target);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    public partial double Percent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    public partial bool IsDone { get; set; }

    [ObservableProperty]
    public partial string ProgressText { get; set; } = AppText.Strings.Format("Scan_RowStarting", target.Name);

    public string PercentText => AppText.Strings.Format("Scan_Percent", Percent);

    public void ShowProgress(ScanProgress progress)
    {
        Percent = progress.FilesTotal == 0 ? 0 : 100.0 * progress.FilesChecked / progress.FilesTotal;
        ProgressText = progress.FilesTotal == 0
            ? AppText.Strings.Format("Scan_RowStarting", Target.Name)
            : AppText.Strings.Plural("Scan_RowScanning", progress.FilesTotal, Target.Name, progress.FilesChecked);
    }

    public void ShowResult(TargetScanResult result)
    {
        Percent = 100;
        IsDone = true;
        ProgressText = AppText.Strings.Plural("Scan_RowDone", result.MatchablePhotosInRange, Target.Name);
    }
}
