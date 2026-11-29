using System.Resources;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.App.Localization;

/// <summary>The app's own text: <c>Localization/Strings.resx</c>, and its translations next to it.</summary>
internal static class AppText
{
    public static readonly StringTable Strings = new(new ResourceManager("PhotoRecull.App.Localization.Strings", typeof(AppText).Assembly));
}
