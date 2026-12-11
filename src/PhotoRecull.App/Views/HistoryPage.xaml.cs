using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

public sealed partial class HistoryPage : Page
{
    public HistoryPage()
    {
        InitializeComponent();
        // The newest bar stands out.
        var bars = ViewModel.Freed.Bars;
        FreedChart.Show(bars, bars.Count > 0 ? bars[^1] : null, showsValues: true, tallest: 64);
    }

    private const double NarrowestSideBySide = 720;

    private void OnChartRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool isNarrow = e.NewSize.Width < NarrowestSideBySide;
        Grid.SetColumn(KeptCard, isNarrow ? 0 : 1);
        Grid.SetRow(KeptCard, isNarrow ? 1 : 0);
        Grid.SetColumnSpan(FreedCard, isNarrow ? 2 : 1);
        Grid.SetColumnSpan(KeptCard, isNarrow ? 2 : 1);
    }

    public HistoryViewModel ViewModel { get; } = new();

    // WinUI allows one open ContentDialog; a quick second click would otherwise throw.
    private bool _isConfirmingRemove;

    private async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (_isConfirmingRemove || (sender as FrameworkElement)?.Tag is not HistoryRunViewModel run)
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
