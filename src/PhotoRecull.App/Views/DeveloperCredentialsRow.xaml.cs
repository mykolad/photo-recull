using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

// "Developer build · OAuth credentials: credentials.json · Setup guide · Change…"
public sealed partial class DeveloperCredentialsRow : UserControl
{
    public DeveloperCredentialsRow() => InitializeComponent();

    private DeveloperCredentialsViewModel? _credentials;

    public DeveloperCredentialsViewModel? Credentials
    {
        get => _credentials;
        set
        {
            _credentials = value;
            Bindings.Update();
        }
    }
}
