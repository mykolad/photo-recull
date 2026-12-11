using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using PhotoRecull.App.Localization;
using PhotoRecull.App.Views;

namespace PhotoRecull.App.Controls;

public sealed class FlowStepper : UserControl
{
    private const double CircleSize = 22;
    private static readonly string[] StepLabels =
    [
        AppText.Strings.Get("Step_Pick"), AppText.Strings.Get("Step_Review"), AppText.Strings.Get("Step_Done"),
    ];

    private readonly StackPanel _steps = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private int _currentStepIndex;
    private bool _showsOnlyCurrentLabel;

    public FlowStepper()
    {
        Content = _steps;
        ActualThemeChanged += (_, _) => Redraw();
        CurrentStepIndex = 0;
    }

    protected override AutomationPeer OnCreateAutomationPeer() =>
        new SummaryAutomationPeer(this, AutomationControlType.Group, nameof(FlowStepper));

    public int CurrentStepIndex
    {
        get => _currentStepIndex;
        set
        {
            _currentStepIndex = value;
            AutomationProperties.SetName(this, AppText.Strings.Format("Step_Spoken", value + 1, StepLabels.Length, StepLabels[value]));
            Redraw();
        }
    }

    // In a narrow window only the current step keeps its label, so no label is cut off.
    public bool ShowsOnlyCurrentLabel
    {
        get => _showsOnlyCurrentLabel;
        set
        {
            if (_showsOnlyCurrentLabel == value)
                return;
            _showsOnlyCurrentLabel = value;
            Redraw();
        }
    }

    private void Redraw()
    {
        _steps.Children.Clear();
        var accent = XamlFunctions.ThemeBrush("AccentFillColorDefaultBrush");
        var onAccent = XamlFunctions.ThemeBrush("TextOnAccentFillColorPrimaryBrush");
        var upcoming = XamlFunctions.ThemeBrush("ControlStrongStrokeColorDefaultBrush");
        var secondaryText = XamlFunctions.ThemeBrush("TextFillColorSecondaryBrush");

        for (int i = 0; i < StepLabels.Length; i++)
        {
            bool isDone = i < _currentStepIndex;
            bool isCurrent = i == _currentStepIndex;

            if (i > 0)
                _steps.Children.Add(new Rectangle { Width = 28, Height = 1, Fill = upcoming, VerticalAlignment = VerticalAlignment.Center });

            var circle = new Border
            {
                Width = CircleSize,
                Height = CircleSize,
                CornerRadius = new CornerRadius(CircleSize / 2),
                BorderThickness = new Thickness(isCurrent ? 2 : 1),
                BorderBrush = isDone || isCurrent ? accent : upcoming,
                Background = isDone ? accent : null,
                Child = isDone
                    ? new FontIcon { Glyph = "", FontSize = 11, Foreground = onAccent }
                    : new TextBlock
                    {
                        Text = (i + 1).ToString(CultureInfo.CurrentCulture),
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = isCurrent ? accent : secondaryText,
                    },
            };

            var step = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            step.Children.Add(circle);
            if (_showsOnlyCurrentLabel && !isCurrent)
            {
                _steps.Children.Add(step);
                continue;
            }
            step.Children.Add(new TextBlock
            {
                Text = StepLabels[i],
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isCurrent ? XamlFunctions.ThemeBrush("TextFillColorPrimaryBrush") : secondaryText,
            });
            _steps.Children.Add(step);
        }
    }
}
