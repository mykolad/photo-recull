using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

public sealed partial class SetupPage : Page
{
    public SetupPage()
    {
        InitializeComponent();
        // The validation text brush is looked up for the current theme, so rerun
        // the bindings to pick up the new theme's brush.
        ActualThemeChanged += (_, _) => Bindings.Update();
#if DEBUG
        Services.DebugScreenshot.FillSetupIfRequested(ViewModel);
#endif
    }

    public SetupViewModel ViewModel { get; } = new();

    // Choosing it asks for the folder at once; with one chosen, Browse changes it.
    private void OnTakeoutClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasTakeoutFolder)
            ViewModel.BrowseTakeoutFolderCommand.Execute(null);
    }
}
