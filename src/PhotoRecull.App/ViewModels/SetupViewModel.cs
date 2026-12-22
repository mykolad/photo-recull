using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core;

namespace PhotoRecull.App.ViewModels;

// First run: where the photos kept are told from, then the backup folders to repeat it in.
// Signing in to Google can wait for the first pick; the cameras to clean up are in Settings.
public sealed partial class SetupViewModel : ObservableObject
{
    public SetupViewModel()
    {
        OneDriveFolder = NewFolder(OneDriveCameraRoll.FindOrEmpty());
        IsOneDriveChosen = HasOneDriveFolder;
        OtherFolders.CollectionChanged += (_, _) => RefreshFolders();
    }

    // ---------------------------------------------------------------- 1: the source

    public GooglePhotosSettingsViewModel GooglePhotos { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGooglePhotosChosen), nameof(CanFinishSetup))]
    public partial bool IsTakeoutChosen { get; set; }

    public bool IsGooglePhotosChosen
    {
        get => !IsTakeoutChosen;
        set => IsTakeoutChosen = !value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTakeoutFolder))]
    public partial string TakeoutFolder { get; set; } = "";

    public bool HasTakeoutFolder => TakeoutFolder.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFinishSetup))]
    public partial bool IsTakeoutFolderValid { get; set; }

    [ObservableProperty]
    public partial bool IsCheckingTakeoutFolder { get; set; }

    [ObservableProperty]
    public partial string TakeoutFolderText { get; set; } = "";

    [RelayCommand]
    private async Task BrowseTakeoutFolderAsync()
    {
        if (await Pickers.PickFolderAsync() is { } folder)
            await UseTakeoutFolderAsync(folder);
    }

    // Only a look at what's in it: the export is read when a cleanup starts, and says then
    // what couldn't be.
    public async Task UseTakeoutFolderAsync(string folder)
    {
        TakeoutFolder = folder;
        IsTakeoutFolderValid = false;
        IsCheckingTakeoutFolder = true;
        TakeoutFolderText = AppText.Strings.Get("Target_CheckingFolder");
        var (isValid, text) = await Task.Run(() => LookInTakeoutFolder(folder));
        if (TakeoutFolder != folder)
            return;
        IsCheckingTakeoutFolder = false;
        IsTakeoutFolderValid = isValid;
        TakeoutFolderText = text;
    }

    private static (bool IsValid, string Text) LookInTakeoutFolder(string folder)
    {
        try
        {
            int zips = GoogleTakeout.ZipsIn(folder).Count;
            if (zips > 0)
                return (true, AppText.Strings.Plural("Setup_TakeoutZips", zips));
            return Directory.EnumerateDirectories(folder).Any() || Directory.EnumerateFiles(folder, "*.json").Any()
                ? (true, AppText.Strings.Get("Setup_TakeoutExtracted"))
                : (false, AppText.Strings.Get("Setup_TakeoutNotFound"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, AppText.Strings.Format("Target_CantReadFolder", ex.Message));
        }
    }

    // ---------------------------------------------------------------- 2: the backup folders

    public TargetFolderViewModel OneDriveFolder { get; }

    public bool HasOneDriveFolder => OneDriveFolder.FolderPath.Length > 0;

    [ObservableProperty]
    public partial bool IsOneDriveChosen { get; set; }

    partial void OnIsOneDriveChosenChanged(bool value) => RefreshFolders();

    public ObservableCollection<SetupFolderViewModel> OtherFolders { get; } = [];

    private List<TargetFolderViewModel> ChosenFolders =>
        [.. IsOneDriveChosen ? [OneDriveFolder] : Array.Empty<TargetFolderViewModel>(), .. OtherFolders.Select(f => f.Folder)];

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (await Pickers.PickFolderAsync() is { } folder)
            AddFolder(folder);
    }

    public void AddFolder(string folder) =>
        OtherFolders.Add(new SetupFolderViewModel(NewFolder(folder), row => OtherFolders.Remove(row)));

    // Each folder is named apart from the others: two on one NAS would both be "NAS".
    private TargetFolderViewModel NewFolder(string path)
    {
        List<string> otherNames = [.. OtherFolders.Select(f => f.Folder.Name)];
        if (OneDriveFolder is { FolderPath.Length: > 0 } oneDrive)
            otherNames.Add(oneDrive.Name);
        var folder = new TargetFolderViewModel(saved: null, otherTargetNames: () => otherNames, path);
        folder.PropertyChanged += OnFolderChanged;
        return folder;
    }

    private void OnFolderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TargetFolderViewModel.IsFolderValid))
            OnPropertyChanged(nameof(CanFinishSetup));
    }

    // Two folders reading the same photos would list each twice, and could move or delete
    // one file on behalf of both.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFinishSetup))]
    public partial string? OverlapText { get; set; }

    private void RefreshFolders()
    {
        var chosen = ChosenFolders;
        OverlapText = chosen
            .SelectMany((folder, i) => chosen.Skip(i + 1), (first, second) => (First: first.FolderPath, Second: second.FolderPath))
            .Where(pair => FileActions.IsSameOrInside(pair.First, pair.Second) || FileActions.IsSameOrInside(pair.Second, pair.First))
            .Select(pair => AppText.Strings.Format("Setup_FoldersOverlap", pair.First, pair.Second))
            .FirstOrDefault();
        OnPropertyChanged(nameof(CanFinishSetup));
    }

    // ---------------------------------------------------------------- finishing

    public bool CanFinishSetup =>
        (IsGooglePhotosChosen || IsTakeoutFolderValid)
        && ChosenFolders is { Count: > 0 } chosen && chosen.TrueForAll(f => f.IsFolderValid)
        && OverlapText is null;

    [RelayCommand]
    private void FinishSetup()
    {
        // Finishing later, it would update this page, not the one shown next.
        GooglePhotos.SignInCancelCommand.Execute(null);
        AppServices.Database.SaveSettings(AppServices.Database.LoadSettings() with
        {
            TakeoutFolder = IsTakeoutChosen ? TakeoutFolder : null,
            Targets = [.. ChosenFolders.Select(f => f.Settings)],
            SetupCompletedAt = DateTimeOffset.Now,
        });
        App.MainWindow.ShowShell(AppText.Strings.Get("Toast_SetupComplete"));
    }
}

// A backup folder added in Setup besides OneDrive's.
public sealed partial class SetupFolderViewModel(TargetFolderViewModel folder, Action<SetupFolderViewModel> remove)
{
    public TargetFolderViewModel Folder { get; } = folder;

    public string RemoveButtonName => $"{AppText.Strings.Get("Settings_RemoveTarget")}, {Folder.FolderPath}";

    [RelayCommand]
    private void Remove() => remove(this);
}
