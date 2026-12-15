using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

// What Settings opens at: a target by its place in the settings, or Google Photos (null).
public sealed record SettingsItem(int? TargetIndex);

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
        // The cards look up the folder check's colour for the current theme.
        ActualThemeChanged += (_, _) =>
        {
            TargetsList.ItemsSource = null;
            TargetsList.ItemsSource = ViewModel.Targets;
        };
    }

    public SettingsViewModel ViewModel { get; } = new();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is SettingsItem item)
            Loaded += ShowOnceLoaded;

        // The targets' cards only exist once the page has been laid out.
        void ShowOnceLoaded(object sender, RoutedEventArgs args)
        {
            Loaded -= ShowOnceLoaded;
            DispatcherQueue.TryEnqueue(() => Show((SettingsItem)e.Parameter));
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => ViewModel.StopSaving();

    // Google Photos is the first card, so the page's top; a target's card at the top,
    // with a little of the page above it. TargetIndex counts saved targets only, while
    // the cards include ones added but not saved yet.
    public void Show(SettingsItem item)
    {
        var savedRows = ViewModel.Targets.Where(row => row.Saved is not null).ToList();
        if (item.TargetIndex is not int savedIndex || savedIndex < 0 || savedIndex >= savedRows.Count)
        {
            SettingsScroller.ChangeView(null, 0, null);
            return;
        }
        var card = TargetsList.GetOrCreateElement(ViewModel.Targets.IndexOf(savedRows[savedIndex]));
        card.UpdateLayout();
        card.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, VerticalOffset = -24, AnimationDesired = true });
    }

    private async void OnReportProblemClick(object sender, RoutedEventArgs e) => await ReportProblemDialog.ShowAsync(XamlRoot);
}