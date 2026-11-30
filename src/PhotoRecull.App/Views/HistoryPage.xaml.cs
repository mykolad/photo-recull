using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

public sealed partial class HistoryPage : Page
{
    public HistoryPage() => InitializeComponent();

    public HistoryViewModel ViewModel { get; } = new();

    // WinUI allows one open ContentDialog; a quick second click would otherwise throw.
    private bool _isConfirmingRemove;

    private async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (_isConfirmingRemove || (sender as FrameworkElement)?.DataContext is not HistoryRunViewModel run)
            return;
        _isConfirmingRemove = true;
        try
        {
            var dialog = ConfirmDialogContent.Create(XamlRoot, AppText.Strings.Get("History_RemoveTitle"));
            dialog.PrimaryButtonText = AppText.Strings.Get("History_RemoveButton");
            dialog.CloseButtonText = AppText.Strings.Get("Common_Cancel");
            dialog.DefaultButton = ContentDialogButton.Close;
            dialog.Content = new TextBlock
            {
                Text = AppText.Strings.Format("History_RemoveText", run.Title, run.WhenText),
                TextWrapping = TextWrapping.Wrap,
                Width = 480,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                ViewModel.Remove(run);
                Bindings.Update();
            }
        }
        finally
        {
            _isConfirmingRemove = false;
        }
    }
}
