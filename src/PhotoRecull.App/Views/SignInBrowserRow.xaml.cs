using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

// The browser to sign in to Google and select photos in: Setup, New cleanup and Settings.
public sealed partial class SignInBrowserRow : UserControl
{
    public SignInBrowserRow() => InitializeComponent();

    private GooglePhotosSettingsViewModel? _googlePhotos;

    public GooglePhotosSettingsViewModel? GooglePhotos
    {
        get => _googlePhotos;
        set
        {
            _googlePhotos = value;
            Bindings.Update();
        }
    }
}
