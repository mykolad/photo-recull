using System.Globalization;
using PhotoRecull.Core;

namespace PhotoRecull.Tests;

public class CrashEventTests
{
    private static readonly DateTimeOffset Started = new DateTimeOffset(2026, 12, 17, 8, 22, 1, TimeSpan.Zero).AddTicks(7906642);

    private static string Event(string appName, DateTimeOffset started, bool isNamed = true)
    {
        string Data(string name, string value) => isNamed ? $"<Data Name='{name}'>{value}</Data>" : $"<Data>{value}</Data>";
        var time = started.ToFileTime().ToString("x", CultureInfo.InvariantCulture);
        return "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><EventID>1000</EventID></System><EventData>"
            + Data("AppName", appName) + Data("AppVersion", "1.0.0.0") + Data("AppTimeStamp", "69f20000")
            + Data("ModuleName", "Microsoft.UI.Xaml.dll") + Data("ModuleVersion", "3.3.0.0") + Data("ModuleTimeStamp", "18990113")
            + Data("ExceptionCode", "c000027b") + Data("FaultingOffset", "00000000003d1a49")
            + Data("ProcessId", isNamed ? "0x5448" : "5448") + Data("ProcessCreationTime", isNamed ? "0x" + time : time)
            + Data("AppPath", @"C:\Users\someone\PhotoRecull.App.exe") + "</EventData></Event>";
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheAppsOwnCrash_IsTold_WithoutItsPath(bool isNamed) =>
        Assert.Equal("Microsoft.UI.Xaml.dll 3.3.0.0, 0xc000027b at 0x3d1a49",
            CrashEvent.FaultOf(Event("PhotoRecull.App.exe", Started, isNamed), "PhotoRecull.App.exe", Started));

    [Fact]
    public void AnotherAppsCrash_OrAnotherRuns_IsNot()
    {
        Assert.Null(CrashEvent.FaultOf(Event("Other.exe", Started), "PhotoRecull.App.exe", Started));
        Assert.Null(CrashEvent.FaultOf(Event("PhotoRecull.App.exe", Started.AddMinutes(3)), "PhotoRecull.App.exe", Started));
    }
}
