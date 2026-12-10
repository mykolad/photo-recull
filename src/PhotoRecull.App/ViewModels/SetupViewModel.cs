using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core;

namespace PhotoRecull.App.ViewModels;

public enum GoogleConnection
{
    NotConnected,
    WaitingForBrowser,
    Connected,
}

public sealed partial class SetupViewModel : ObservableObject
{
    public SetupViewModel()
    {
        GoogleConnection = AppServices.Google.IsSignedIn ? GoogleConnection.Connected : GoogleConnection.NotConnected;
        TargetFolder.PropertyChanged += OnTargetFolderChanged;
    }

    // OneDrive's Camera Roll is suggested when it's there; any other folder can be chosen.
    public TargetFolderViewModel TargetFolder { get; } = new(saved: null, otherTargetNames: () => [], SuggestedOneDriveCameraRollOrEmpty());

    private void OnTargetFolderChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TargetFolderViewModel.IsFolderValid))
            OnPropertyChanged(nameof(CanFinishSetup));
    }

    public bool NeedsDeveloperCredentialsFile { get; } = !AppServices.Google.HasBuiltInOAuthClient;

    [ObservableProperty]
    public partial string DeveloperCredentialsPath { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFinishSetup))]
    public partial bool IsDeveloperCredentialsFileValid { get; set; }

    // In a developer build the cached Google token can survive a restart while the
    // credentials choice doesn't, so being connected alone isn't enough to finish.
    private bool HasUsableOAuthClient => !NeedsDeveloperCredentialsFile || IsDeveloperCredentialsFileValid;

    [ObservableProperty]
    public partial string? DeveloperCredentialsError { get; set; }

    public IReadOnlyList<SignInBrowserChoice> SignInBrowserChoices => SignInBrowserChoice.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomBrowserPathVisible), nameof(SignInStatusText))]
    public partial int SelectedSignInBrowserIndex { get; set; }

    [ObservableProperty]
    public partial string CustomBrowserPath { get; set; } = "";

    public bool IsCustomBrowserPathVisible => SelectedSignInBrowser.IsCustomPath;

    private SignInBrowserChoice SelectedSignInBrowser => SignInBrowserChoices[Math.Max(0, SelectedSignInBrowserIndex)];

    private string? SignInBrowser => SignInBrowserChoice.SettingFor(SelectedSignInBrowserIndex, CustomBrowserPath);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(IsWaitingForBrowser), nameof(SignInStatusText),
        nameof(SignInButtonText), nameof(CanFinishSetup))]
    public partial GoogleConnection GoogleConnection { get; set; }

    [ObservableProperty]
    public partial string? SignInError { get; set; }

    public bool IsConnected => GoogleConnection == GoogleConnection.Connected;

    public bool IsWaitingForBrowser => GoogleConnection == GoogleConnection.WaitingForBrowser;

    public string SignInStatusText => GoogleConnection switch
    {
        GoogleConnection.WaitingForBrowser => AppText.Strings.Format("SignIn_FinishInBrowser", SelectedSignInBrowser.DisplayNameInSentence),
        GoogleConnection.Connected => AppText.Strings.Get("Setup_ConnectedToGoogle"),
        _ => AppText.Strings.Get("Setup_SignInToOpenPicker"),
    };

    public string SignInButtonText => IsWaitingForBrowser ? AppText.Strings.Get("SignIn_WaitingForGoogle") : AppText.Strings.Get("SignIn_WithGoogle");

    public bool CanFinishSetup => IsConnected && TargetFolder.IsFolderValid && HasUsableOAuthClient;

    [RelayCommand]
    private async Task BrowseDeveloperCredentialsAsync()
    {
        if (await Pickers.PickFileAsync(".json") is not { } path)
            return;

        DeveloperCredentialsPath = path;
        IsDeveloperCredentialsFileValid = false;
        try
        {
            var oauthClient = await GooglePhotosPickerClient.LoadOAuthClientFromCredentialsFileAsync(path);
            IsDeveloperCredentialsFileValid =
                !string.IsNullOrEmpty(oauthClient?.ClientId) && !string.IsNullOrEmpty(oauthClient.ClientSecret);
        }
        catch (Exception)
        {
            // Any failure to read it as Google client secrets (unreadable file,
            // malformed JSON, not a Desktop/Web client) means it can't be used.
            IsDeveloperCredentialsFileValid = false;
        }
        DeveloperCredentialsError = IsDeveloperCredentialsFileValid
            ? null
            : AppText.Strings.Get("Setup_NotAnOAuthClientFile");
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task SignInAsync(CancellationToken cancellationToken)
    {
        SignInError = null;
        if (NeedsDeveloperCredentialsFile && !IsDeveloperCredentialsFileValid)
        {
            DeveloperCredentialsError ??= AppText.Strings.Get("Setup_ChooseCredentialsFile");
            return;
        }

        GoogleConnection = GoogleConnection.WaitingForBrowser;
        try
        {
            await AppServices.Google.SignInAsync(SignInBrowser, NullIfEmpty(DeveloperCredentialsPath), cancellationToken);
            GoogleConnection = GoogleConnection.Connected;
        }
        catch (OperationCanceledException)
        {
            GoogleConnection = GoogleConnection.NotConnected;
        }
        catch (GoogleSignInException ex)
        {
            GoogleConnection = GoogleConnection.NotConnected;
            SignInError = GoogleSignInText.For(ex.Problem);
        }
        catch (Exception ex)
        {
            GoogleConnection = GoogleConnection.NotConnected;
            SignInError = AppText.Strings.Format("SignIn_Failed", ex.Message);
        }
    }

    [RelayCommand]
    private void FinishSetup()
    {
        var settings = AppServices.Database.LoadSettings() with
        {
            SignInBrowser = SignInBrowser,
            Targets = [TargetFolder.Settings],
            DeveloperCredentialsPath = NullIfEmpty(DeveloperCredentialsPath),
            SetupCompletedAt = DateTimeOffset.Now,
        };
        AppServices.Database.SaveSettings(settings);
        App.MainWindow.ShowShell(AppText.Strings.Get("Toast_SetupComplete"));
    }

    private static string SuggestedOneDriveCameraRollOrEmpty()
    {
        var oneDriveRoot = Environment.GetEnvironmentVariable("OneDriveConsumer")
            ?? Environment.GetEnvironmentVariable("OneDrive");
        if (oneDriveRoot is null)
            return "";
        var cameraRoll = Path.Combine(oneDriveRoot, "Pictures", "Camera Roll");
        return Directory.Exists(cameraRoll) ? cameraRoll : "";
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
