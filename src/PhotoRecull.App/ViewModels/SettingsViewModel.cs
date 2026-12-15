using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Settings;

namespace PhotoRecull.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    public SettingsViewModel()
    {
        foreach (var saved in AppServices.Database.LoadSettings().Targets)
            Targets.Add(NewRow(saved));
        ShowPhotoFilter();
        RefreshWhichTargetsCanBeRemoved();
    }

    // Which cameras to clean up: one choice for every folder. Folders saved with
    // different ones by an earlier version keep them until a choice is made here.
    [ObservableProperty]
    public partial int PhotoFilterIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhotoFilterAutomationName))]
    public partial string PhotoFilterSummary { get; set; } = "";

    public string PhotoFilterAutomationName => $"{AppText.Strings.Get("Settings_OtherCameras")}, {PhotoFilterSummary}";

    private PhotoFilter? SharedPhotoFilter =>
        Targets.Select(row => row.Saved).OfType<TargetSettings>().Select(saved => saved.PhotoFilter).Distinct().ToList() is [var only]
            ? only : null;

    private void ShowPhotoFilter()
    {
        // A folder not saved yet follows the choice shown, which removing another can change.
        if (SharedPhotoFilter is { } current)
            foreach (var row in Targets.Where(row => row.Saved is null))
                row.UsePhotoFilter(current);
        PhotoFilterIndex = SharedPhotoFilter is { } shared ? (int)shared : -1;
        PhotoFilterSummary = SharedPhotoFilter switch
        {
            PhotoFilter.IphoneOnly => AppText.Strings.Get("Target_PhotosIphone"),
            PhotoFilter.Phones => AppText.Strings.Get("Target_PhotosPhones"),
            PhotoFilter.All => AppText.Strings.Get("Target_PhotosAll"),
            _ => AppText.Strings.Get("Settings_PhotosDiffer"),
        };
    }

    partial void OnPhotoFilterIndexChanged(int value)
    {
        // -1: nothing chosen, as while the buttons load.
        if (!Enum.IsDefined((PhotoFilter)value) || SharedPhotoFilter == (PhotoFilter)value)
            return;
        foreach (var row in Targets)
            row.UsePhotoFilter((PhotoFilter)value);
        SaveTargets();
    }

    private TargetSettingsRowViewModel NewRow(TargetSettings? saved) =>
        new(saved, SaveTargets, RemoveTarget, OtherTargetOverlapping, OtherTargetNames);

    // Two targets reading the same folder would list each photo twice, and could
    // stage or delete one file on behalf of both.
    private TargetSettings? OtherTargetOverlapping(TargetSettingsRowViewModel row, string folder) =>
        Targets
            .Where(other => other != row)
            .Select(other => other.Saved)
            .FirstOrDefault(saved => saved is not null
                && (FileActions.IsSameOrInside(folder, saved.FolderPath) || FileActions.IsSameOrInside(saved.FolderPath, folder)));

    private List<string> OtherTargetNames(TargetSettingsRowViewModel row) =>
        Targets.Where(other => other != row).Select(other => other.Folder.Name).ToList();

    public ObservableCollection<TargetSettingsRowViewModel> Targets { get; } = [];

    public GooglePhotosSettingsViewModel GooglePhotos { get; } = new();

    public LicenseSettingsViewModel License { get; } = new();

    public ThumbnailCacheSettingsViewModel ThumbnailCache { get; } = new();

    public string AppVersionText => AppInfo.IsStoreBuild
        ? AppText.Strings.Format("Settings_VersionStore", AppInfo.Version)
        : AppText.Strings.Format("Settings_VersionOpenSource", AppInfo.Version);

    private bool _isClosed;

    // A folder check still running when the page is left would otherwise save
    // later, over changes made since on a newer Settings page.
    // A sign-in still waiting for the browser is cancelled too: finishing later, it
    // would update this page's view model, not the one shown next time.
    public void StopSaving()
    {
        _isClosed = true;
        GooglePhotos.SignInCancelCommand.Execute(null);
        License.Detach();
    }

    // A new folder is saved once it's found, like a changed one.
    [RelayCommand]
    private void AddTarget()
    {
        var row = NewRow(null);
        row.UsePhotoFilter(SharedPhotoFilter ?? PhotoFilter.IphoneOnly);
        Targets.Add(row);
        RefreshWhichTargetsCanBeRemoved();
    }

    private void RemoveTarget(TargetSettingsRowViewModel row)
    {
        Targets.Remove(row);
        if (row.Saved is not null)
            SaveTargets();
        else
            RefreshWhichTargetsCanBeRemoved();
    }

    private void SaveTargets()
    {
        if (_isClosed)
            return;
        var settings = AppServices.Database.LoadSettings() with
        {
            Targets = Targets.Select(row => row.Saved).OfType<TargetSettings>().ToList(),
        };
        AppServices.Database.SaveSettings(settings);
        ShowPhotoFilter();
        RefreshWhichTargetsCanBeRemoved();
        ShellPage.Current?.RefreshConnectedServices();
    }

    // A cleanup needs a target to scan, so the last one saved stays.
    private void RefreshWhichTargetsCanBeRemoved()
    {
        foreach (var row in Targets)
            row.CanBeRemoved = row.Saved is null || Targets.Any(other => other != row && other.Saved is not null);
    }
}

// The source: signing out lets the next pick use another Google account. Cleanups
// stay as they are: a pick keeps only capture times, tied to no account. The
// browser chosen here is used to sign in and to open the Photos Picker.
public sealed partial class GooglePhotosSettingsViewModel : ObservableObject
{
    public GooglePhotosSettingsViewModel()
    {
        var signInBrowser = AppServices.Database.LoadSettings().SignInBrowser;
        SelectedSignInBrowserIndex = SignInBrowserChoice.IndexFor(signInBrowser);
        if (SignInBrowserChoices[SelectedSignInBrowserIndex].IsCustomPath)
            CustomBrowserPath = signInBrowser!;
        // Sign-ins are kept per credentials file, so another one can change this.
        Credentials = new DeveloperCredentialsViewModel(onChanged: () =>
        {
            IsSignedIn = AppServices.Google.IsSignedIn;
            ShellPage.Current?.RefreshConnectedServices();
        });
        _isLoaded = true;
    }

    public DeveloperCredentialsViewModel Credentials { get; }

    // Loading the saved choice sets the index before the custom path; saving then
    // would replace a custom path with the default.
    private readonly bool _isLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusTitle), nameof(StatusText), nameof(CanSignIn))]
    [NotifyCanExecuteChangedFor(nameof(SignOutCommand))]
    public partial bool IsSignedIn { get; set; } = AppServices.Google.IsSignedIn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusTitle), nameof(StatusText), nameof(CanSignIn))]
    public partial bool IsWaitingForBrowser { get; set; }

    public bool CanSignIn => !IsSignedIn && !IsWaitingForBrowser;

    public string StatusTitle =>
        IsSignedIn ? AppText.Strings.Get("Settings_SignedInTitle")
        : IsWaitingForBrowser ? AppText.Strings.Get("SignIn_WaitingForGoogle")
        : AppText.Strings.Get("Settings_NotSignedInTitle");

    public string StatusText =>
        IsSignedIn ? AppText.Strings.Get("Settings_SignedIn")
        : IsWaitingForBrowser ? AppText.Strings.Format("SignIn_FinishInBrowser", SignInBrowserChoice.DisplayNameFor(SignInBrowser))
        : AppText.Strings.Get("Settings_NotSignedIn");

    [ObservableProperty]
    public partial string? SignInError { get; set; }

    public IReadOnlyList<SignInBrowserChoice> SignInBrowserChoices => SignInBrowserChoice.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomBrowserPathVisible))]
    public partial int SelectedSignInBrowserIndex { get; set; }

    [ObservableProperty]
    public partial string CustomBrowserPath { get; set; } = "";

    public bool IsCustomBrowserPathVisible => SignInBrowserChoices[Math.Max(0, SelectedSignInBrowserIndex)].IsCustomPath;

    private string? SignInBrowser => SignInBrowserChoice.SettingFor(SelectedSignInBrowserIndex, CustomBrowserPath);

    partial void OnSelectedSignInBrowserIndexChanged(int value) => SaveSignInBrowser();

    partial void OnCustomBrowserPathChanged(string value) => SaveSignInBrowser();

    private void SaveSignInBrowser()
    {
        if (!_isLoaded)
            return;
        var settings = AppServices.Database.LoadSettings();
        if (settings.SignInBrowser != SignInBrowser)
            AppServices.Database.SaveSettings(settings with { SignInBrowser = SignInBrowser });
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SignInAsync(CancellationToken cancellationToken)
    {
        SignInError = null;
        IsWaitingForBrowser = true;
        try
        {
            await AppServices.Google.SignInAsync(
                SignInBrowser, AppServices.Database.LoadSettings().DeveloperCredentialsPath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (GoogleSignInException ex)
        {
            SignInError = GoogleSignInText.For(ex.Problem);
        }
        catch (Exception ex)
        {
            SignInError = AppText.Strings.Format("SignIn_Failed", ex.Message);
        }
        finally
        {
            IsWaitingForBrowser = false;
            IsSignedIn = AppServices.Google.IsSignedIn;
            ShellPage.Current?.RefreshConnectedServices();
        }
    }

    [RelayCommand(CanExecute = nameof(IsSignedIn))]
    private async Task SignOutAsync()
    {
        await AppServices.Google.SignOutAsync(onSignedOut: () =>
        {
            IsSignedIn = AppServices.Google.IsSignedIn;
            ShellPage.Current?.RefreshConnectedServices();
        });
    }
}

// One target in Settings: its folder and name, changed under Edit. A folder is saved
// once it's found, so a half-typed or unreachable path never replaces a working one.
public sealed partial class TargetSettingsRowViewModel : ObservableObject
{
    private readonly Action _saveTargets;
    private readonly Action<TargetSettingsRowViewModel> _remove;
    private readonly Func<TargetSettingsRowViewModel, string, TargetSettings?> _otherTargetOverlapping;
    private TargetSettings? _refusedForOverlapping;

    public TargetSettingsRowViewModel(
        TargetSettings? saved, Action saveTargets, Action<TargetSettingsRowViewModel> remove,
        Func<TargetSettingsRowViewModel, string, TargetSettings?> otherTargetOverlapping,
        Func<TargetSettingsRowViewModel, IReadOnlyCollection<string>> otherTargetNames)
    {
        _saveTargets = saveTargets;
        _remove = remove;
        _otherTargetOverlapping = otherTargetOverlapping;
        Saved = saved;
        IsEditing = saved is null;
        Folder = new TargetFolderViewModel(saved, () => otherTargetNames(this));
        Folder.PropertyChanged += OnFolderChanged;
    }

    public TargetFolderViewModel Folder { get; }

    public TargetSettings? Saved { get; private set; }

    // A new folder starts open: there's nothing to show yet.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditButtonText), nameof(EditButtonName), nameof(ShowsStatus), nameof(ShowsFolder))]
    public partial bool IsEditing { get; set; }

    public string EditButtonText => IsEditing ? AppText.Strings.Get("Settings_DoneEditing") : AppText.Strings.Get("Settings_Edit");

    public string EditButtonName => $"{EditButtonText}, {Folder.Name}";

    [RelayCommand]
    private void ToggleEditing() => IsEditing = !IsEditing;

    public string FolderText => Folder.FolderPath.Length == 0 ? "" : AppText.Strings.Format("Settings_FolderWithSubfolders", Folder.FolderPath);

    public bool ShowsFolder => !IsEditing;

    // Closed, a card says so only when the folder it shows isn't the one cleanups use.
    public bool ShowsStatus => IsEditing || _refusedForOverlapping is not null || Saved?.FolderPath != Folder.Settings.FolderPath;

    public void UsePhotoFilter(PhotoFilter filter)
    {
        Folder.PhotoFilter = filter;
        Saved = Saved?.WithPhotoFilter(filter);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    public partial bool CanBeRemoved { get; set; }

    [RelayCommand(CanExecute = nameof(CanBeRemoved))]
    private void Remove() => _remove(this);

    public string StatusText => _refusedForOverlapping is { } other
            ? AppText.Strings.Format("Settings_TargetOverlaps", other.Name)
        : Saved is null ? AppText.Strings.Get("Settings_TargetSavedWhenFound")
        : Saved.FolderPath != Folder.Settings.FolderPath ? AppText.Strings.Format("Settings_TargetStillUsing", Saved.FolderPath)
        : !CanBeRemoved ? AppText.Strings.Get("Settings_TargetSavedLast")
        : AppText.Strings.Get("Settings_TargetSaved");

    private void OnFolderChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TargetFolderViewModel.IsFolderValid) or nameof(TargetFolderViewModel.Name) && Folder.IsFolderValid)
            SaveAs(Folder.Settings);
        else if (e.PropertyName == nameof(TargetFolderViewModel.FolderPath))
        {
            _refusedForOverlapping = null;
            ShowStatus();
            OnPropertyChanged(nameof(FolderText));
        }
        if (e.PropertyName == nameof(TargetFolderViewModel.Name))
            OnPropertyChanged(nameof(EditButtonName));
    }

    private void SaveAs(TargetSettings target)
    {
        _refusedForOverlapping = _otherTargetOverlapping(this, target.FolderPath);
        if (_refusedForOverlapping is not null)
        {
            ShowStatus();
            return;
        }
        if (Saved == target)
            return;
        Saved = target;
        ShowStatus();
        _saveTargets();
    }

    private void ShowStatus()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ShowsStatus));
    }
}
