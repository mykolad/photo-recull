using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.ViewModels;

// A target's folder as typed or browsed to, checked as the user types, and its
// name: suggested from the folder (OneDrive, Synology Photos, the NAS) until the
// user types one.
public sealed partial class TargetFolderViewModel : ObservableObject
{
    private readonly Func<IReadOnlyCollection<string>> _otherTargetNames;
    private CancellationTokenSource? _folderValidation;
    private bool _isNameTyped;
    private bool _isSuggestingName;

    public TargetFolderViewModel(TargetSettings? saved, Func<IReadOnlyCollection<string>> otherTargetNames, string suggestedFolderPath = "")
    {
        _otherTargetNames = otherTargetNames;
        _isNameTyped = saved is not null;
        Name = saved?.Name ?? "";
        PhotoFilterIndex = (int)(saved?.PhotoFilter ?? PhotoFilter.IphoneOnly);
        FolderPath = saved?.FolderPath ?? suggestedFolderPath;
        if (!_isNameTyped)
            SuggestName();
    }

    public string Glyph => ShellPage.TargetGlyph(Settings);

    public string PlaceholderText => @"C:\Users\you\OneDrive\Pictures\Camera Roll";

    public string FolderHint =>
        AppText.Strings.Get("Target_FolderExplained");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Glyph))]
    public partial string FolderPath { get; set; } = "";

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    // The PhotoFilter, as the index of the choice in the editor: iPhone, phones, all.
    [ObservableProperty]
    public partial int PhotoFilterIndex { get; set; }

    partial void OnNameChanged(string value)
    {
        if (!_isSuggestingName)
            _isNameTyped = !string.IsNullOrWhiteSpace(value);
    }

    private void SuggestName()
    {
        _isSuggestingName = true;
        Name = string.IsNullOrWhiteSpace(FolderPath) ? "" : SyncTargets.SuggestedName(FolderPath, _otherTargetNames());
        _isSuggestingName = false;
    }

    [ObservableProperty]
    public partial string? FolderValidationText { get; set; }

    [ObservableProperty]
    public partial bool IsFolderValid { get; set; }

    [ObservableProperty]
    public partial bool IsCheckingFolder { get; set; }

    public TargetSettings Settings => new TargetSettings(
        string.IsNullOrWhiteSpace(Name) ? SyncTargets.SuggestedName(FolderPath, _otherTargetNames()) : Name.Trim(),
        FolderPath.Trim())
        .WithPhotoFilter(Enum.IsDefined((PhotoFilter)PhotoFilterIndex) ? (PhotoFilter)PhotoFilterIndex : PhotoFilter.IphoneOnly);

    [RelayCommand]
    private async Task BrowseFolderAsync()
    {
        if (await Pickers.PickFolderAsync() is { } path)
            FolderPath = path;
    }

    // The check starts first: it marks the folder not valid before it awaits, so
    // the name suggested next isn't saved with a folder that hasn't been found.
    partial void OnFolderPathChanged(string value)
    {
        _ = ValidateFolderAsync(value);
        if (!_isNameTyped)
            SuggestName();
    }

    private async Task ValidateFolderAsync(string folderPath)
    {
        _folderValidation?.Cancel();
        var validation = _folderValidation = new CancellationTokenSource();

        IsFolderValid = false;
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            FolderValidationText = null;
            IsCheckingFolder = false;
            return;
        }
        FolderValidationText = AppText.Strings.Get("Target_CheckingFolder");
        IsCheckingFolder = true;

        string resultText;
        bool isValid;
        try
        {
            // Wait for typing to pause, then stop counting as soon as a newer path
            // supersedes this one, so a slow mapped drive isn't listed once per keystroke.
            await Task.Delay(TimeSpan.FromMilliseconds(300), validation.Token);
            string? found = await Task.Run(() => DescribeFolderOrNullIfMissing(folderPath.Trim(), validation.Token), validation.Token);
            isValid = found is not null;
            resultText = found is not null ? AppText.Strings.Format("Target_FolderFound", found)
                : FileActions.IsNetworkFolder(folderPath.Trim()) ? AppText.Strings.Get("Target_NetworkFolderNotFound")
                : AppText.Strings.Get("Target_FolderNotFound");
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            isValid = false;
            resultText = AppText.Strings.Format("Target_CantReadFolder", ex.Message);
        }

        if (validation.IsCancellationRequested)
            return;
        IsFolderValid = isValid;
        IsCheckingFolder = false;
        FolderValidationText = resultText;
    }

    // A backup filed in year folders (Synology Photos', or OneDrive's when it
    // sorts uploads by year and month) is described by them: counting every file
    // in them would read the whole library, over the network for a NAS. Photos
    // directly in the folder are described by the dates in their names: OneDrive's
    // Camera Roll keeps new uploads next to the year folders it once sorted into.
    private static string? DescribeFolderOrNullIfMissing(string folderPath, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folderPath))
            return null;

        // A folder picked one level up (MobileBackup rather than MobileBackup\iPhone)
        // holds its year folders in a subfolder; the scan reads those too.
        var years = YearsOfYearFolders(folderPath);
        var foldersWithYears = new List<string>();
        if (years.Count == 0)
        {
            // Links are skipped, as the scan skips them: one pointing somewhere
            // unreadable mustn't make the whole folder look unusable.
            foreach (var subfolder in new DirectoryInfo(folderPath).EnumerateDirectories())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (subfolder.Name is ['@' or '#' or '.', ..] || FolderTarget.IsLinkToAnotherFolder(subfolder))
                    continue;
                var subfolderYears = YearsOfYearFolders(subfolder.FullName);
                years.AddRange(subfolderYears);
                if (subfolderYears.Count > 0)
                    foldersWithYears.Add(subfolder.Name);
            }
        }
        // Photos next to the year folders aren't in them, so the hint doesn't name those.
        var yearsInPhotoNames = YearsInPhotoNames(folderPath, cancellationToken).ToList();
        if (yearsInPhotoNames.Count > 0)
        {
            years.AddRange(yearsInPhotoNames);
            foldersWithYears.Clear();
        }
        if (years.Count > 0)
        {
            var (first, last) = (years.Min(), years.Max());
            // Years as written in the folder names: no thousands separator.
            var (from, to) = (first.ToString(CultureInfo.InvariantCulture), last.ToString(CultureInfo.InvariantCulture));
            var inFolders = string.Join(", ", foldersWithYears);
            return (first == last, foldersWithYears.Count > 0) switch
            {
                (true, false) => AppText.Strings.Format("Target_PhotosFromYear", from),
                (false, false) => AppText.Strings.Format("Target_PhotosFromYears", from, to),
                (true, true) => AppText.Strings.Format("Target_PhotosFromYearIn", from, inFolders),
                (false, true) => AppText.Strings.Format("Target_PhotosFromYearsIn", from, to, inFolders),
            };
        }

        int fileCount = 0;
        foreach (var _ in Directory.EnumerateFiles(folderPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            fileCount++;
        }
        int folderCount = Directory.EnumerateDirectories(folderPath).Count();
        return folderCount == 0 ? AppText.Strings.Format("Target_Files", fileCount) : AppText.Strings.Format("Target_FilesAndFolders", fileCount, folderCount);
    }

    private static List<int> YearsOfYearFolders(string folderPath) =>
        Directory.EnumerateDirectories(folderPath)
            .Select(Path.GetFileName)
            .Where(name => name is { Length: 4 } && name.All(char.IsAsciiDigit))
            .Select(name => int.Parse(name!, CultureInfo.InvariantCulture))
            .ToList();

    // 20261208_195239000_iOS.jpg, IMG_20190101_120000.jpg, WP_20150412_001.jpg:
    // the date in a photo's name.
    private static IEnumerable<int> YearsInPhotoNames(string folderPath, CancellationToken cancellationToken)
    {
        foreach (var file in Directory.EnumerateFiles(folderPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (PhotoScanner.IsPhotoOrVideo(file) && DateInName().Match(Path.GetFileName(file)) is { Success: true } date
                && DateOnly.TryParseExact(date.Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                yield return day.Year;
        }
    }

    [GeneratedRegex(@"(?<!\d)(?:19|20)\d{6}(?!\d)")]
    private static partial Regex DateInName();
}