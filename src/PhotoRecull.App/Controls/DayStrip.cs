using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;
using PhotoRecull.App.Views;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.App.Controls;

// "Photos by day": one row per year, newest on top, a bar per day as tall as the photos
// its cleanup's scan found that day and coloured by that cleanup's state. Days no scanned
// cleanup covers stay flat. Every cleanup also has a card in Library with a focusable
// action, so screen readers get a summary instead of a bar per day.
public sealed class DayStrip : UserControl
{
    private const double YearLabelWidth = 40;
    private const double CurrentYearHeight = 46;
    private const double OlderYearHeight = 18;
    private const double FlatHeight = 3;
    private const double EmptyDayHeight = 2;
    private const double MonthAxisHeight = 18;
    private const int YearsBeforeShowOlder = 6;
    // Every row has a slot for 29 Feb, empty but in leap years, so months line up
    // across rows and with the one month axis.
    private const int DaySlots = 366;

    private static int SlotOf(DateOnly day) => new DateOnly(2000, day.Month, day.Day).DayOfYear - 1;

    private readonly StackPanel _layout = new() { Spacing = 6 };
    private IReadOnlyList<StripYear> _rows = [];
    private DateOnly _today = DateOnly.FromDateTime(DateTime.Today);
    private bool _showsOlderYears;

    public DayStrip()
    {
        Content = _layout;
        ActualThemeChanged += (_, _) => Build();
    }

    public event EventHandler<Guid>? CleanupClicked;

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new SummaryAutomationPeer(this, AutomationControlType.Image, nameof(DayStrip));

    public void Show(IReadOnlyList<StripYear> rows, DateOnly today, string notCleanedNote)
    {
        _rows = rows;
        _today = today;
        var years = rows.Count == 0 ? "" : rows.Count == 1
            ? rows[0].Year.ToString(CultureInfo.CurrentCulture)
            : $"{rows[^1].Year.ToString(CultureInfo.CurrentCulture)}–{rows[0].Year.ToString(CultureInfo.CurrentCulture)}";
        AutomationProperties.SetName(this, AppText.Strings.Format("DayStrip_Spoken", years, notCleanedNote));
        Build();
    }

    private void Build()
    {
        _layout.Children.Clear();
        var shown = _showsOlderYears ? _rows : _rows.Take(YearsBeforeShowOlder).ToList();
        // The same share of its row's height for the same photos in any year: older years
        // are shorter rows by design, a compact history under this year's detail.
        int mostPhotos = Math.Max(1, _rows.SelectMany(r => r.Days).Max(d => d.Count) ?? 1);
        foreach (var row in shown)
            _layout.Children.Add(YearRow(row, mostPhotos));
        _layout.Children.Add(MonthAxis(shown.Count > 0 ? shown[0].Year : _today.Year));
        if (!_showsOlderYears && _rows.Count > YearsBeforeShowOlder)
        {
            var showOlder = new HyperlinkButton { Content = AppText.Strings.Get("DayStrip_ShowOlder"), Padding = new Thickness(0) };
            showOlder.Click += (_, _) =>
            {
                _showsOlderYears = true;
                Build();
            };
            _layout.Children.Add(showOlder);
        }
    }

    private Grid YearRow(StripYear row, int mostPhotos)
    {
        bool isCurrentYear = row.Year == _today.Year;
        double height = isCurrentYear ? CurrentYearHeight : OlderYearHeight;
        var grid = WithYearColumn(new TextBlock
        {
            Text = row.Year.ToString(CultureInfo.CurrentCulture),
            FontSize = 12,
            FontWeight = isCurrentYear ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = XamlFunctions.ThemeBrush(isCurrentYear ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Bottom,
        });
        // A background, so the pointer is seen between bars too.
        var bars = new Canvas { Height = height, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        bars.SizeChanged += (_, e) => DrawBars(bars, row, mostPhotos, e.NewSize.Width);
        // One tooltip for the row, saying which day the pointer is on.
        var tooltip = new ToolTip();
        ToolTipService.SetToolTip(bars, tooltip);
        bars.PointerMoved += (_, e) =>
        {
            var day = DayAt(row, bars, e);
            tooltip.Content = day is null ? null : Tooltip(day);
            // No day there, as on 29 February outside a leap year: no tooltip, not an empty one.
            tooltip.IsEnabled = day is not null;
            if (day is null)
                tooltip.IsOpen = false;
        };
        bars.Tapped += (_, e) =>
        {
            if (DayAt(row, bars, e.GetPosition(bars).X) is { CoveredBy: { } cleanup })
                CleanupClicked?.Invoke(this, cleanup.Id);
        };
        Grid.SetColumn(bars, 1);
        grid.Children.Add(bars);
        return grid;
    }

    private static Grid WithYearColumn(UIElement label)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(YearLabelWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(label);
        return grid;
    }

    private static StripDay? DayAt(StripYear row, Canvas bars, PointerRoutedEventArgs e) =>
        DayAt(row, bars, e.GetCurrentPoint(bars).Position.X);

    private static StripDay? DayAt(StripYear row, Canvas bars, double x)
    {
        if (bars.ActualWidth <= 0)
            return null;
        int slot = (int)(x / bars.ActualWidth * DaySlots);
        return row.Days.FirstOrDefault(d => SlotOf(d.Day) == slot);
    }

    private void DrawBars(Canvas bars, StripYear row, int mostPhotos, double width)
    {
        bars.Children.Clear();
        if (width <= 0)
            return;
        double dayWidth = width / DaySlots;
        double barWidth = Math.Max(1, dayWidth * 0.75);
        double height = bars.Height;
        var future = XamlFunctions.ThemeBrush("DayStripFutureBrush");
        var uncovered = XamlFunctions.ThemeBrush("DayStripUncoveredBrush");
        for (int i = 0; i < row.Days.Count; i++)
        {
            var day = row.Days[i];
            var bar = new Rectangle { Width = barWidth };
            if (day.Day > _today)
                (bar.Height, bar.Fill) = (FlatHeight, future);
            else if (day.CoveredBy is not { } cleanup)
                (bar.Height, bar.Fill) = (FlatHeight, uncovered);
            else
            {
                bar.Fill = XamlFunctions.ThemeBrush(StateBrushKey(LibraryCardViewModel.StatusOf(cleanup.State)));
                // Counted before days were: a cleanup's colour at a set height.
                bar.Height = day.Count switch
                {
                    null => height * 0.35,
                    0 => EmptyDayHeight,
                    int photos => Math.Max(EmptyDayHeight, height * photos / mostPhotos),
                };
                if (day.Count == 0)
                    bar.Opacity = 0.3;
            }
            Canvas.SetLeft(bar, SlotOf(day.Day) * dayWidth);
            Canvas.SetTop(bar, height - bar.Height);
            bars.Children.Add(bar);
        }
        if (row.Year == _today.Year)
        {
            var todayLine = new Rectangle { Width = 2, Height = height, Fill = XamlFunctions.ThemeBrush("TodayLineBrush") };
            Canvas.SetLeft(todayLine, (SlotOf(_today) + 0.5) * dayWidth - 1);
            bars.Children.Add(todayLine);
        }
    }

    // Labels at each month's true place in the year, under every row.
    private Grid MonthAxis(int year)
    {
        var axis = new Canvas { Height = MonthAxisHeight };
        axis.SizeChanged += (_, e) =>
        {
            axis.Children.Clear();
            var tickBrush = XamlFunctions.ThemeBrush("DividerStrokeColorDefaultBrush");
            var labelBrush = XamlFunctions.ThemeBrush("TextFillColorSecondaryBrush");
            for (int month = 1; month <= 12; month++)
            {
                double x = SlotOf(new DateOnly(year, month, 1)) * e.NewSize.Width / DaySlots;
                var tick = new Rectangle { Width = 1, Height = 6, Fill = tickBrush };
                Canvas.SetLeft(tick, x);
                axis.Children.Add(tick);
                var label = new TextBlock
                {
                    Text = new DateTime(year, month, 1).ToString("MMM", DisplayLanguage.Culture),
                    FontSize = 11,
                    Foreground = labelBrush,
                };
                Canvas.SetLeft(label, x + 3);
                axis.Children.Add(label);
            }
        };
        Grid.SetColumn(axis, 1);
        var grid = WithYearColumn(new Border());
        grid.Children.Add(axis);
        return grid;
    }

    private static string StateBrushKey(LibraryCardStatus status) => status switch
    {
        LibraryCardStatus.Done or LibraryCardStatus.KeptEverything => "CleanupDoneBrush",
        LibraryCardStatus.Staged => "CleanupStagedBrush",
        _ => "CleanupReadyToActBrush",
    };

    // "Sun 4 Oct · 7 photos · Done".
    private string Tooltip(StripDay day)
    {
        string label = day.Day.ToDateTime(TimeOnly.MinValue).ToString(AppText.Strings.Get("Pattern_ReviewDay"), DisplayLanguage.Culture);
        if (day.Day > _today)
            return label;
        if (day.CoveredBy is not { } cleanup)
            return AppText.Strings.Format("DayStrip_NotCounted", label);
        string status = LibraryCardViewModel.StatusLabel(LibraryCardViewModel.StatusOf(cleanup.State));
        return day.Count is { } photos
            ? $"{label} · {AppText.Strings.Plural("DayStrip_Photos", photos)} · {status}"
            : $"{label} · {status}";
    }
}
