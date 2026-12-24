using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;

namespace PhotoRecull.App.ViewModels;

// First run: only the backup folder is needed. Signing in to Google can wait for the
// first pick; the cameras to clean up and more folders are in Settings.
public sealed partial class SetupViewModel : ObservableObject
{
    public SetupViewModel()
    {
        IsOneDriveChosen = HasOneDriveFolder;
        OneDriveFolder.PropertyChanged += OnFolderChanged;
        AnotherFolder.PropertyChanged += OnFolderChanged;
    }

    public TargetFolderViewModel OneDriveFolder { get; } = new(saved: null, otherTargetNames: () => [], OneDriveCameraRoll.FindOrEmpty());

    public TargetFolderViewModel AnotherFolder { get; } = new(saved: null, otherTargetNames: () => []);

    public bool HasOneDriveFolder => OneDriveFolder.FolderPath.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnotherFolderChosen), nameof(CanFinishSetup))]
    public partial bool IsOneDriveChosen { get; set; }

    public bool IsAnotherFolderChosen
    {
        get => !IsOneDriveChosen;
        set => IsOneDriveChosen = !value;
    }

    public bool HasAnotherFolder => AnotherFolder.FolderPath.Length > 0;

    private TargetFolderViewModel ChosenFolder => IsOneDriveChosen ? OneDriveFolder : AnotherFolder;

    public bool CanFinishSetup => ChosenFolder.IsFolderValid;

    public GooglePhotosSettingsViewModel GooglePhotos { get; } = new();

    private void OnFolderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TargetFolderViewModel.IsFolderValid))
            OnPropertyChanged(nameof(CanFinishSetup));
        else if (e.PropertyName == nameof(TargetFolderViewModel.FolderPath))
            OnPropertyChanged(nameof(HasAnotherFolder));
    }

    [RelayCommand]
    private void FinishSetup()
    {
        // Finishing later, it would update this page, not the one shown next.
        GooglePhotos.SignInCancelCommand.Execute(null);
        AppServices.Database.SaveSettings(AppServices.Database.LoadSettings() with
        {
            Targets = [ChosenFolder.Settings],
            SetupCompletedAt = DateTimeOffset.Now,
        });
        App.MainWindow.ShowShell(AppText.Strings.Get("Toast_SetupComplete"));
    }
}
