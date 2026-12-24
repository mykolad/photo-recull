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

    public static Brush ChoiceCardBorder(bool isChosen) =>
        ThemeBrush(isChosen ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");

    public static Brush ChoiceCardBackground(bool isChosen) =>
        ThemeBrush(isChosen ? "ChosenCardBackground" : "CardBackgroundFillColorDefaultBrush");

    public static Brush ValidationResultBrush(bool isValid, bool isChecking) =>
        ThemeBrush(isChecking ? "TextFillColorSecondaryBrush"
            : isValid ? "SystemFillColorSuccessBrush"
            : "SystemFillColorCriticalBrush");

    public static Brush ThemeBrush(string key) => (Brush)Application.Current.Resources[key];

    public static Brush LibraryCardBorderBrush(LibraryCardStatus status) => status switch
    {
        LibraryCardStatus.ReadyToAct => ThemeBrush("AccentFillColorDefaultBrush"),
        LibraryCardStatus.Staged => ThemeBrush("StagedCardBorderBrush"),
        _ => ThemeBrush("CardStrokeColorDefaultBrush"),
    };

    public static Brush PillBackground(LibraryCardStatus status) => ThemeBrush($"Pill{status}Background");

    public static Brush PillForeground(LibraryCardStatus status) => ThemeBrush($"Pill{status}Foreground");

    // The cadence meter: accent within the usual interval, caution past it.
    public static Brush CadenceBrush(bool isLongerThanUsual) =>
        ThemeBrush(isLongerThanUsual ? "CadenceCautionBrush" : "AccentFillColorDefaultBrush");

    public static Brush FreedOrPrimaryBrush(bool isFreed) =>
        ThemeBrush(isFreed ? "PillStayForeground" : "TextFillColorPrimaryBrush");

    // Starting a cleanup isn't the thing to do next once every day is covered.
    public static Style StartButtonStyle(bool isCaughtUp) =>
        (Style)Application.Current.Resources[isCaughtUp ? "DefaultButtonStyle" : "AccentButtonStyle"];

    public static Brush DoneOrAccentBrush(bool isDone) =>
        ThemeBrush(isDone ? "SystemFillColorSuccessBrush" : "AccentFillColorDefaultBrush");

    // Every segment is inset as much as a burst's padding and border, so photos line up in
    // the same columns whether or not they're in a burst.
    public static Thickness BurstPadding(bool isBurst) => isBurst ? new Thickness(10, 8, 10, 10) : new Thickness(11, 0, 11, 0);

    public static Brush BurstBackground(bool isBurst) =>
        isBurst ? ThemeBrush("SubtleFillColorSecondaryBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    // A burst's box is as wide as its frames (and their gaps, its padding and border), so it
    // reads as one group. A run of single photos, or a burst that fills rows, takes the row.
    public static double SegmentWidth(bool isBurst, int frames, double columnWidth, int columns) =>
        isBurst && frames < columns ? frames * columnWidth + (frames - 1) * 10 + 22 : double.NaN;

    public static HorizontalAlignment SegmentAlignment(bool isBurst, int frames, int columns) =>
        isBurst && frames < columns ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;

    // The tint doesn't show in a contrast theme, where the box gets an outline (TintedTileBorderBrush).
    public static Thickness BurstBorder(bool isBurst) => new(isBurst ? 1 : 0);

    public static Visibility KeepVisibility(bool canBeKept, bool isPointerOver, bool isFocusWithin, bool showsKeepAlways) =>
        canBeKept && (isPointerOver || isFocusWithin || showsKeepAlways) ? Visibility.Visible : Visibility.Collapsed;

    // A 1 px line between rows of one card, none above the first.
    public static Thickness DividerAbove(bool isFirst) => new(0, isFirst ? 0 : 1, 0, 0);

    public static Visibility HoverActionVisibility(bool isPointerOver, bool isFocusWithin, bool showsAlways) =>
        KeepVisibility(true, isPointerOver, isFocusWithin, showsAlways);

    public static double PhotoOpacity(bool isDimmed, double dimmedOpacity) => isDimmed ? dimmedOpacity : 1;

    // The preview's status pill and its Why box share a tint: red for a photo that
    // goes, green for one that stays, grey for a skipped one. Named apart from Library's
    // pill helpers: x:Bind picks an overload by the number of arguments, not their type.
    public static Brush PreviewPillBackground(ReviewPill pill) => ThemeBrush(PillTint(pill) + "Background");

    public static Brush PreviewPillForeground(ReviewPill pill) => ThemeBrush(PillTint(pill) + "Foreground");

    public static Brush PreviewWhyBackground(ReviewPill pill) => ThemeBrush(PillTint(pill).Replace("Pill", "Why") + "Background");

    private static string PillTint(ReviewPill pill) => pill switch
    {
        ReviewPill.ToRemove => "PillRemove",
        ReviewPill.Skipped => "PillNeutral",
        _ => "PillStay",
    };

    public static Brush KeepButtonBackground(bool isKept) =>
        ThemeBrush(isKept ? "PillDoneBackground" : "ControlFillColorDefaultBrush");

    public static Brush KeepButtonForeground(bool isKept) =>
        ThemeBrush(isKept ? "PillDoneForeground" : "TextFillColorPrimaryBrush");

    public static string PreviewKeepText(bool isKept) => isKept ? AppText.Strings.Get("Preview_KeptUndo") : AppText.Strings.Get("Preview_KeepThisPhoto");

    public static bool CanAct(bool hasCandidates, bool isActing) => hasCandidates && !isActing;

    public static bool Not(bool value) => !value;

    public static string DiscardLabel(string rangeLabel) => AppText.Strings.Format("Library_DiscardRange", rangeLabel);

    public static Microsoft.UI.Xaml.Controls.InfoBarSeverity GapSeverity(bool filesWouldGo) =>
        filesWouldGo ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational;

    public static Microsoft.UI.Xaml.Controls.InfoBarSeverity ResultSeverity(bool hasFailures) =>
        hasFailures ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success;

    // Done: a folder in blue after moving to the review folder, a check in green otherwise.
    public static Brush DoneBadgeBackground(bool isStaged) => ThemeBrush(isStaged ? "DoneStagedBadgeBackground" : "PillStayBackground");

    public static Brush DoneBadgeForeground(bool isStaged) => ThemeBrush(isStaged ? "DoneStagedBadgeForeground" : "PillStayForeground");

    public static string DoneBadgeGlyph(bool isStaged) => isStaged ? "\uE8B7" : "\uE73E";

    // A photo still failing (busy, or left to retry) is faded among those that went. Not
    // in a contrast theme, as in Review: the failures are listed by name below.
    public static double DonePhotoOpacity(bool hasFailed, bool isGone, bool isContrastTheme) =>
        isContrastTheme ? 1 : hasFailed ? 0.35 : isGone ? 0.3 : 1;
}
