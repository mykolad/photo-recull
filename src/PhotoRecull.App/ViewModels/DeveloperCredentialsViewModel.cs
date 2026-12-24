using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Services;
using PhotoRecull.Core;

namespace PhotoRecull.App.ViewModels;

// A build without its own Google sign-in needs the developer's credentials.json, chosen
// in Setup or Settings and saved at once, for the next sign-in to use.
public sealed partial class DeveloperCredentialsViewModel(Action onChanged) : ObservableObject
{
    public bool IsNeeded { get; } = !AppServices.Google.HasBuiltInOAuthClient;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial string? CredentialsPath { get; set; } = AppServices.Database.LoadSettings().DeveloperCredentialsPath;

    public string Summary => AppText.Strings.Format("Setup_CredentialsSummary",
        string.IsNullOrEmpty(CredentialsPath) ? AppText.Strings.Get("Setup_NoCredentials") : Path.GetFileName(CredentialsPath));

    [ObservableProperty]
    public partial string? Error { get; set; }

    [RelayCommand]
    private async Task ChangeAsync()
    {
        if (await Pickers.PickFileAsync(".json") is not { } path)
            return;
        if (!await IsOAuthClientFileAsync(path))
        {
            Error = AppText.Strings.Get("Setup_NotAnOAuthClientFile");
            return;
        }
        Error = null;
        CredentialsPath = path;
        AppServices.Database.SaveSettings(AppServices.Database.LoadSettings() with { DeveloperCredentialsPath = path });
        onChanged();
    }

    private static async Task<bool> IsOAuthClientFileAsync(string path)
    {
        try
        {
            var oauthClient = await GooglePhotosPickerClient.LoadOAuthClientFromCredentialsFileAsync(path);
            return !string.IsNullOrEmpty(oauthClient?.ClientId) && !string.IsNullOrEmpty(oauthClient.ClientSecret);
        }
        catch (Exception)
        {
            // Any failure to read it as Google client secrets (unreadable file,
            // malformed JSON, not a Desktop/Web client) means it can't be used.
            return false;
        }
    }
}
