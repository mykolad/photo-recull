using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;
using PhotoRecull.Core.Library;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.App.Views;

// "Change range" in Review: the suggested ranges as radio cards, or exact dates. Applying
// scans again with the same pick.
internal sealed class ChangeRangeDialog
{
    private readonly ContentDialog _dialog;
    private readonly CleanupFlowViewModel _flow;
    private readonly List<(RadioButton Button, Border Card, RangeSuggestion? Suggestion)> _choices = [];
    private readonly CalendarDatePicker _fromPicker = new() { Header = AppText.Strings.Get("Flow_From"), MinWidth = 180 };
    private readonly CalendarDatePicker _toPicker = new() { Header = AppText.Strings.Get("Flow_To"), MinWidth = 180 };
    private readonly StackPanel _exactDates = new() { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(28, 8, 0, 0) };
    private readonly StackPanel _notes = new() { Spacing = 8 };

    public ChangeRangeDialog(XamlRoot xamlRoot, CleanupFlowViewModel flow)
    {
        _flow = flow;
        _dialog = ConfirmDialogContent.Create(xamlRoot, AppText.Strings.Get("Flow_RangeTitle"));
        _dialog.Resources["ContentDialogMaxWidth"] = 680.0;
        _dialog.PrimaryButtonText = AppText.Strings.Get("Range_Apply");
        _dialog.CloseButtonText = AppText.Strings.Get("Common_Cancel");
        _dialog.DefaultButton = ContentDialogButton.Primary;

        var (earliest, latest) = (flow.EarliestPickedDay!.Value, flow.LatestPickedDay!.Value);
        var current = flow.CurrentRange!.Value;
        var content = new StackPanel { Spacing = 12, MinWidth = 520 };
        content.Children.Add(new TextBlock
        {
            Text = AppText.Strings.Format("Range_Explained", flow.TargetsLine, DateRangeLabel.Format(earliest, latest)),
            TextWrapping = TextWrapping.Wrap,
        });

        foreach (var suggestion in flow.SuggestedRanges())
            content.Children.Add(Choice(
                $"{suggestion.Label} · {DateRangeLabel.Format(suggestion.From, suggestion.To)}",
                Explanation(suggestion, flow), suggestion));

        var exactCard = Choice(AppText.Strings.Get("Range_ExactDates"), AppText.Strings.Get("Range_ExactDatesExplained"), null);
        ((StackPanel)exactCard.Child).Children.Add(_exactDates);
        content.Children.Add(exactCard);
        UseRegionalDateFormat(_fromPicker);
        UseRegionalDateFormat(_toPicker);
        _exactDates.Children.Add(_fromPicker);
        _exactDates.Children.Add(_toPicker);
        _fromPicker.Date = new DateTimeOffset(current.From.ToDateTime(TimeOnly.MinValue));
        _toPicker.Date = new DateTimeOffset(current.To.ToDateTime(TimeOnly.MinValue));
        _fromPicker.DateChanged += (_, _) => Update();
        _toPicker.DateChanged += (_, _) => Update();
        content.Children.Add(_notes);

        var matching = _choices.FirstOrDefault(c => c.Suggestion is { } s && s.From == current.From && s.To == current.To);
        (matching.Button ?? _choices[^1].Button).IsChecked = true;
        _dialog.Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Update();
    }

    public async Task<(DateOnly From, DateOnly To)?> ChooseAsync() =>
        await _dialog.ShowAsync() == ContentDialogResult.Primary ? Chosen() : null;

    private static string Explanation(RangeSuggestion suggestion, CleanupFlowViewModel flow) => suggestion.Kind switch
    {
        RangeSuggestionKind.WholeMonths => AppText.Strings.Get("Range_WholeMonthsExplained"),
        RangeSuggestionKind.PickedPhotosOnly => AppText.Strings.Get("Range_PickedPhotosOnlyExplained"),
        RangeSuggestionKind.FromLastCleanup => AppText.Strings.Get("Range_FromLastCleanupExplained"),
        _ => UpToTodayExplanation(suggestion, flow),
    };

    private static string UpToTodayExplanation(RangeSuggestion suggestion, CleanupFlowViewModel flow)
    {
        var last = flow.LastComparableDay!.Value;
        var (lastDay, daysAfter) = (DateRangeLabel.FormatDay(last), DateRangeLabel.Format(last.AddDays(1), suggestion.To));
        return flow.IsPickFromTakeout
            ? AppText.Strings.Format("Range_UpToTodayTakeoutExplained", lastDay, flow.TargetsLine, daysAfter)
            : AppText.Strings.Format("Range_UpToTodayExplained", lastDay, flow.TargetsLine, daysAfter);
    }

    // The whole card can be clicked: the radio button fills it. The exact dates sit under
    // their button, outside it, so a click in a date picker doesn't go to the button.
    private Border Choice(string title, string explanation, RangeSuggestion? suggestion)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        text.Children.Add(new TextBlock
        {
            Text = explanation,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["SecondaryCaptionTextBlockStyle"],
        });
        var button = new RadioButton
        {
            GroupName = "Range",
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0, 0, 0),
        };
        var card = new Border
        {
            Child = new StackPanel { Children = { button } },
            Padding = new Thickness(14, 10, 14, 10),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
        };
        button.Checked += (_, _) => Update();
        _choices.Add((button, card, suggestion));
        return card;
    }

    private (DateOnly From, DateOnly To)? Chosen()
    {
        var chosen = _choices.FirstOrDefault(c => c.Button.IsChecked == true);
        if (chosen.Suggestion is { } suggestion)
            return (suggestion.From, suggestion.To);
        if (_fromPicker.Date is not { } from || _toPicker.Date is not { } to)
            return null;
        var (fromDay, toDay) = (DateOnly.FromDateTime(from.Date), DateOnly.FromDateTime(to.Date));
        return fromDay <= toDay ? (fromDay, toDay) : null;
    }

    private void Update()
    {
        foreach (var (button, card, _) in _choices)
        {
            bool isChosen = button.IsChecked == true;
            card.BorderBrush = XamlFunctions.ThemeBrush(isChosen ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");
            card.Background = XamlFunctions.ThemeBrush(isChosen ? "SubtleFillColorSecondaryBrush" : "CardBackgroundFillColorDefaultBrush");
        }
        bool exactDatesChosen = _choices[^1].Button.IsChecked == true;
        _exactDates.Visibility = exactDatesChosen ? Visibility.Visible : Visibility.Collapsed;

        _notes.Children.Clear();
        var chosen = Chosen();
        _dialog.IsPrimaryButtonEnabled = chosen is { } range && range != _flow.CurrentRange;
        if (chosen is not { } chosenRange)
        {
            AddNote(InfoBarSeverity.Error, AppText.Strings.Get("Flow_RangeInvalid"));
            return;
        }
        var (earliest, latest) = (_flow.EarliestPickedDay!.Value, _flow.LatestPickedDay!.Value);
        // A suggestion's own text says what its days outside the pick mean; exact dates get a note.
        if (exactDatesChosen)
        {
            var daysOutside = RangeChecks.DaysOutsideThePick(chosenRange.From, chosenRange.To, earliest, _flow.LastComparableDay!.Value);
            var days = string.Join(", ", daysOutside.Select(d => DateRangeLabel.Format(d.From, d.To)));
            if (daysOutside.Count > 0)
                AddNote(InfoBarSeverity.Warning, _flow.IsPickFromTakeout
                    ? AppText.Strings.Format("Flow_DaysOutsideExport", days) : AppText.Strings.Format("Flow_DaysOutsidePick", days));
        }
        // Suggestions stop at the neighbouring cleanups, so they can leave picked photos out too.
        if (RangeChecks.LeavesSomePickedPhotosOutside(chosenRange.From, chosenRange.To, earliest, latest))
            AddNote(InfoBarSeverity.Informational, AppText.Strings.Get("Flow_PickedPhotosLeftOut"));
        var overlapping = _flow.OverlappingCleanups(chosenRange.From, chosenRange.To);
        if (overlapping.Count > 0)
            AddNote(InfoBarSeverity.Warning, AppText.Strings.Plural("Flow_OverlapsCleanups", overlapping.Count,
                string.Join(", ", overlapping.Select(c => DateRangeLabel.Format(c.From, c.To)))));
    }

    private void AddNote(InfoBarSeverity severity, string message) =>
        _notes.Children.Add(new InfoBar { Severity = severity, Message = message, IsOpen = true, IsClosable = false });

    // The date, its calendar and the first day of the week as Windows' regional format has them
    // (CurrentCulture, with the user's own short date), like every other number in the app.
    private static void UseRegionalDateFormat(CalendarDatePicker picker)
    {
        var regionalFormat = CultureInfo.CurrentCulture;
        picker.CalendarIdentifier = WindowsCalendar.IdentifierOf(regionalFormat.DateTimeFormat.Calendar);
        picker.DateFormat = WindowsDatePattern.ShortDate(regionalFormat);
        picker.FirstDayOfWeek = (Windows.Globalization.DayOfWeek)regionalFormat.DateTimeFormat.FirstDayOfWeek;
    }
}
