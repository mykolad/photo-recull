using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PhotoRecull.App.Localization;
using PhotoRecull.App.ViewModels;

namespace PhotoRecull.App.Views;

public static class XamlFunctions
{
    public static bool IsNotEmpty(string? text) => !string.IsNullOrEmpty(text);

    public static Visibility VisibleWhenNotEmpty(string? text) =>
        string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility CollapsedWhenTrue(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static string ConnectionLabel(bool isConnected) => isConnected ? AppText.Strings.Get("Common_Connected") : AppText.Strings.Get("Common_NotConnected");

    public static Brush ValidationResultBrush(bool isValid, bool isChecking) =>
        ThemeBrush(isChecking ? "TextFillColorSecondaryBrush"
            : isValid ? "SystemFillColorSuccessBrush"
            : "SystemFillColorCriticalBrush");

    public static Brush ThemeBrush(string key) => (Brush)Application.Current.Resources[key];

    public static Brush CardBorderBrush(bool isHighlighted) =>
        ThemeBrush(isHighlighted ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");

    public static Brush PillBackground(LibraryCardStatus status) => ThemeBrush($"Pill{status}Background");

    public static Brush PillForeground(LibraryCardStatus status) => ThemeBrush($"Pill{status}Foreground");

    public static Brush ChipBackground(bool isSelected) =>
        ThemeBrush(isSelected ? "PillPickedBackground" : "CardBackgroundFillColorDefaultBrush");

    public static Brush ChipBorder(bool isSelected) =>
        ThemeBrush(isSelected ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");

    public static Brush ChipForeground(bool isSelected) =>
        ThemeBrush(isSelected ? "PillPickedForeground" : "TextFillColorPrimaryBrush");

    public static Brush DoneOrAccentBrush(bool isDone) =>
        ThemeBrush(isDone ? "SystemFillColorSuccessBrush" : "AccentFillColorDefaultBrush");

    public static Brush DoneOrPrimaryBrush(bool isDone) =>
        ThemeBrush(isDone ? "SystemFillColorSuccessBrush" : "TextFillColorPrimaryBrush");

    public static string TimelineTabText(int count) => AppText.Strings.Format("Review_TimelineTab", count);

    public static string SkippedTabText(int count) => AppText.Strings.Format("Review_SkippedTab", count);

    public static Thickness BurstPadding(bool isBurst) => isBurst ? new Thickness(10, 8, 10, 10) : new Thickness(0);

    public static Brush BurstBackground(bool isBurst) =>
        isBurst ? ThemeBrush("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    // A burst's cover sits lower left, so the frame behind it shows upper right.
    public static Thickness StackCoverMargin(bool isBurst) => isBurst ? new Thickness(0, 6, 6, 0) : new Thickness(0);

    public static Thickness ToRemoveOutline(bool isMarkedToRemove) => new(isMarkedToRemove ? 2 : 0);

    public static Brush StackBackCardBorder(bool isMarkedToRemove) =>
        ThemeBrush(isMarkedToRemove ? "SystemFillColorCriticalBrush" : "CardBackgroundFillColorDefaultBrush");

    public static Visibility ShowsKeepButton(bool isBurst, bool canBeKept) =>
        !isBurst && canBeKept ? Visibility.Visible : Visibility.Collapsed;

    public static Brush PreviewStatusBrush(bool isMarkedToRemove) =>
        ThemeBrush(isMarkedToRemove ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");

    public static Brush KeepButtonBackground(bool isKept) =>
        ThemeBrush(isKept ? "PillDoneBackground" : "ControlFillColorDefaultBrush");

    public static Brush KeepButtonForeground(bool isKept) =>
        ThemeBrush(isKept ? "PillDoneForeground" : "TextFillColorPrimaryBrush");

    public static string PreviewKeepText(bool isKept) => isKept ? AppText.Strings.Get("Preview_KeptUndo") : AppText.Strings.Get("Preview_KeepThisPhoto");

    public static bool CanAct(bool hasCandidates, bool isActing) => hasCandidates && !isActing;

    public static bool Not(bool value) => !value;

    public static string DiscardLabel(string rangeLabel) => AppText.Strings.Format("Library_DiscardRange", rangeLabel);

    public static Microsoft.UI.Xaml.Controls.InfoBarSeverity ResultSeverity(bool hasFailures) =>
        hasFailures ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success;

    public static Brush FailureCountBrush(int failedCount) =>
        ThemeBrush(failedCount > 0 ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush");
}
