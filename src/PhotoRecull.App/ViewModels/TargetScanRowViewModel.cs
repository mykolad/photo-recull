using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.ViewModels;

public sealed partial class TargetScanRowViewModel(TargetSettings target) : ObservableObject
{
    public TargetSettings Target { get; } = target;

    public string Glyph => ShellPage.TargetGlyph(Target);

    public string Name => Target.Name;

    public string FolderPath => Target.FolderPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial double Percent { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool IsDone { get; set; }

    [ObservableProperty]
    public partial string PhotoFilesFoundText { get; set; } = "0";

    [ObservableProperty]
    public partial string PhotosInRangeText { get; set; } = "–";

    public string PhotosInRangeLabel => Target.PhotoFilter switch
    {
        PhotoFilter.IphoneOnly => AppText.Strings.Get("Scan_IphonePhotosInRange"),
        PhotoFilter.Phones => AppText.Strings.Get("Scan_PhonePhotosInRange"),
        _ => AppText.Strings.Get("Scan_PhotosInRange"),
    };

    [ObservableProperty]
    public partial string SkippedText { get; set; } = "–";

    [ObservableProperty]
    public partial string CurrentActivityText { get; set; } = AppText.Strings.Get("Scan_Starting");

    public string StatusText => IsDone ? AppText.Strings.Get("Status_Done") : AppText.Strings.Format("Scan_Percent", Percent);

    public void ShowProgress(ScanProgress progress)
    {
        Percent = progress.FilesTotal == 0 ? 0 : 100.0 * progress.FilesChecked / progress.FilesTotal;
        PhotoFilesFoundText = progress.FilesChecked.ToString("N0", CultureInfo.CurrentCulture);
        CurrentActivityText = AppText.Strings.Format("Scan_Reading", Path.GetFileName(progress.CurrentFile));
    }

    public void ShowResult(TargetScanResult result)
    {
        Percent = 100;
        IsDone = true;
        PhotoFilesFoundText = result.PhotoFilesFound.ToString("N0", CultureInfo.CurrentCulture);
        PhotosInRangeText = result.MatchablePhotosInRange.ToString("N0", CultureInfo.CurrentCulture);
        SkippedText = result.Match.Skipped.Count.ToString("N0", CultureInfo.CurrentCulture);
        CurrentActivityText = AppText.Strings.Get("Scan_Matched");
    }
}
