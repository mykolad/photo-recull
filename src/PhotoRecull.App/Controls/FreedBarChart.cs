using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.Views;
using PhotoRecull.Core;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.App.Controls;

// Space freed, a bar per cleanup (or per month, past a dozen), on one row: star columns
// share the width, so labels never wrap the chart onto a second row. Used by Library,
// History and Done; one bar can stand out (the newest, or the cleanup just finished).
public sealed partial class FreedBarChart : UserControl
{
    private readonly Grid _columns = new() { ColumnSpacing = 4 };
    private IReadOnlyList<FreedBar> _bars = [];
    private FreedBar? _highlighted;
    private bool _showsValues;
    private double _tallest = 56;

    public FreedBarChart()
    {
        Content = _columns;
        // Brushes set in code don't follow a theme change, so the bars are drawn again.
        ActualThemeChanged += (_, _) => Draw();
    }

    public void Show(IReadOnlyList<FreedBar> bars, FreedBar? highlighted = null, bool showsValues = false, double tallest = 56)
    {
        (_bars, _highlighted, _showsValues, _tallest) = (bars, highlighted, showsValues, tallest);
        Draw();
    }

    private const double ShortestBar = 3;

    private void Draw()
    {
        _columns.Children.Clear();
        _columns.ColumnDefinitions.Clear();
        long most = _bars.Count == 0 ? 0 : _bars.Max(b => b.Bytes);
        foreach (var (bar, column) in _bars.Select((bar, column) => (bar, column)))
        {
            _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string label = bar.IsMonth ? MonthLabel(bar.From) : ShortRange(bar.From, bar.To);
            string spoken = $"{(bar.IsMonth ? MonthLabel(bar.From) : DateRangeLabel.Format(bar.From, bar.To))} · {FileSizeText.Format(bar.Bytes)}";
            var cell = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 2 };
            ToolTipService.SetToolTip(cell, spoken);
            // A panel has no automation peer, so the label carries the whole description
            // and the size above the bar, already in it, is skipped.
            if (_showsValues)
            {
                var value = Caption(FileSizeText.Format(bar.Bytes));
                AutomationProperties.SetAccessibilityView(value, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                cell.Children.Add(value);
            }
            cell.Children.Add(new Border
            {
                MaxWidth = 18,
                Height = Math.Max(ShortestBar, most == 0 ? ShortestBar : _tallest * bar.Bytes / most),
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(2, 2, 0, 0),
                Background = XamlFunctions.ThemeBrush(bar == _highlighted ? "FreedBarHighlightBrush" : "CleanupDoneBrush"),
            });
            var caption = Caption(label);
            AutomationProperties.SetName(caption, spoken);
            cell.Children.Add(caption);
            Grid.SetColumn(cell, column);
            _columns.Children.Add(cell);
        }
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        FontSize = 10,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Foreground = XamlFunctions.ThemeBrush("TextFillColorSecondaryBrush"),
    };

    private static string MonthLabel(DateOnly day) => day.ToString("MMM", DisplayLanguage.Culture);

    // "Oct", or "Jan–Feb" across months.
    private static string ShortRange(DateOnly from, DateOnly to) =>
        from.Year == to.Year && from.Month == to.Month ? MonthLabel(from) : $"{MonthLabel(from)}–{MonthLabel(to)}";
}
