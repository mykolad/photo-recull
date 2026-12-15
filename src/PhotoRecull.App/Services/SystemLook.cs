using Windows.UI.ViewManagement;

namespace PhotoRecull.App.Services;

// Windows settings that turn decoration off: a contrast theme (no tints or dimming)
// and Animation effects (no motion). Read each time, as both can change while the
// app runs.
internal static class SystemLook
{
    private static readonly AccessibilitySettings Accessibility = new();
    private static readonly UISettings Ui = new();

    public static bool IsHighContrast => Accessibility.HighContrast;

    public static bool AnimationsEnabled => Ui.AnimationsEnabled;
}
