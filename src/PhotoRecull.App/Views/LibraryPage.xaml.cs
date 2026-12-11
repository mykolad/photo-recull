using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

public sealed partial class LibraryPage : Page
{
    public LibraryPage()
    {
        InitializeComponent();
        ShowCoverageForSelectedYear();
        ShowFreedBars();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LibraryViewModel.CoverageYear))
                ShowCoverageForSelectedYear();
        };
        Coverage.SegmentClicked += (_, segment) => ViewModel.OpenCleanup(segment.CleanupId);
        ActualThemeChanged += (_, _) =>
        {
            RecreateCardsWithNewThemeBrushes();
            // Brushes from x:Bind functions are looked up once, so they're looked up again.
            Bindings.Update();
        };
        Loaded += async (_, _) => await CheckReviewFoldersAsync();
    }

    private const double NarrowestSideBySide = 720;

    // Next cleanup and Freed side by side, or Freed under it in a narrow window.
    private void OnTopRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool isNarrow = e.NewSize.Width < NarrowestSideBySide;
        Grid.SetColumn(FreedCard, isNarrow ? 0 : 1);
        Grid.SetRow(FreedCard, isNarrow ? 1 : 0);
        Grid.SetColumnSpan(NextCleanupCard, isNarrow ? 2 : 1);
        Grid.SetColumnSpan(FreedCard, isNarrow ? 2 : 1);
    }

    private void ShowFreedBars()
    {
        var template = (DataTemplate)Resources["FreedBarTemplate"];
        foreach (var (bar, column) in ViewModel.FreedBars.Select((bar, column) => (bar, column)))
        {
            FreedChart.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cell = new ContentPresenter
            {
                Content = bar,
                ContentTemplate = template,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            Grid.SetColumn(cell, column);
            FreedChart.Children.Add(cell);
        }
    }

    // Library is shown at once, then rebuilt if a cleanup's state changed meanwhile (a
    // Staged one turned out to be Done), unless the user has moved on to another page.
    private async Task CheckReviewFoldersAsync()
    {
        var (isOutdated, message) = await ViewModel.CheckReviewFoldersAsync();
        if (!ReferenceEquals(Frame?.Content, this))
            return;
        if (isOutdated)
            ShellPage.Current?.RefreshLibrary(ViewModel.CoverageYear);
        if (message is not null)
            ShellPage.Current?.ShowToast(message);
    }

    public LibraryViewModel ViewModel { get; } = new();

    // A refreshed Library (see ShellPage.RefreshLibrary) shows the year it showed before.
    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is int coverageYear)
            ViewModel.ShowCoverageYear(coverageYear);
    }

    private void ShowCoverageForSelectedYear() =>
        Coverage.Show(ViewModel.CoverageYear, ViewModel.CoverageSegments, ViewModel.NotCleanedGaps, ViewModel.Today);

    // A click anywhere on a card does what its action link does, except on the card's own
    // buttons (Discard). The link stays the keyboard's and screen readers' way in.
    // The card's view model comes in its Tag: ItemsRepeater leaves DataContext unset.
    private void OnCardTapped(object sender, TappedRoutedEventArgs e)
    {
        var card = (FrameworkElement)sender;
        if (IsWithinButton(e.OriginalSource as DependencyObject, card)
            || card.Tag is not LibraryCardViewModel { ActionCommand: { } action }
            || !action.CanExecute(null))
            return;
        e.Handled = true;
        action.Execute(null);
    }

    private static bool IsWithinButton(DependencyObject? element, FrameworkElement card)
    {
        for (; element is not null && element != card; element = VisualTreeHelper.GetParent(element))
            if (element is ButtonBase)
                return true;
        return false;
    }

    // The hover and press shading of Windows' clickable cards.
    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e) =>
        HighlightCard(sender, "SubtleFillColorSecondaryBrush");

    private void OnCardPointerPressed(object sender, PointerRoutedEventArgs e) =>
        HighlightCard(sender, "SubtleFillColorTertiaryBrush");

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e) =>
        HighlightCard(sender, null);

    private static void HighlightCard(object card, string? brushKey)
    {
        if (((FrameworkElement)card).FindName("CardPointerHighlight") is Border highlight)
            highlight.Background = brushKey is null ? null : XamlFunctions.ThemeBrush(brushKey);
    }

    // WinUI allows one open ContentDialog; a quick second click while the first
    // is opening would otherwise throw.
    private bool _isConfirmingDiscard;

    private async void OnDiscardClick(object sender, RoutedEventArgs e)
    {
        if (_isConfirmingDiscard
            || (sender as FrameworkElement)?.Tag is not LibraryCardViewModel { Cleanup: { } cleanup } card)
            return;
        _isConfirmingDiscard = true;
        try
        {
            if (await DiscardDialog.ConfirmAsync(XamlRoot, card.RangeLabel))
                ViewModel.Discard(cleanup);
        }
        finally
        {
            _isConfirmingDiscard = false;
        }
    }

    // Pill and border brushes are looked up once when a card is created, so the
    // cards are rebuilt to pick up the new theme's brushes.
    private void RecreateCardsWithNewThemeBrushes()
    {
        Cards.ItemsSource = null;
        Cards.ItemsSource = ViewModel.Cards;
    }
}
