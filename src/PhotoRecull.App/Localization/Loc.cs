using Microsoft.UI.Xaml.Markup;

namespace PhotoRecull.App.Localization;

/// <summary>
/// A string from <c>Strings.resx</c> in XAML: <c>Text="{l:Loc Key=Shell_Library}"</c>, with
/// <c>xmlns:l="using:PhotoRecull.App.Localization"</c>. The text is read once, when the page
/// is created, in the language the app started in.
/// </summary>
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class Loc : MarkupExtension
{
    public string Key { get; set; } = "";

    protected override object ProvideValue() => AppText.Strings.Get(Key);
}
