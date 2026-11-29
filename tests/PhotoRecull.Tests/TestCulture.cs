using System.Globalization;
using System.Runtime.CompilerServices;

namespace PhotoRecull.Tests;

// Tests expect English text and en-US numbers, whatever language the machine running
// them is in; a test of another language passes its culture explicitly.
internal static class TestCulture
{
#pragma warning disable CA2255 // A module initializer is meant for this: it runs before any test.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void UseEnglish()
    {
        var english = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = english;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = english;
    }
}
