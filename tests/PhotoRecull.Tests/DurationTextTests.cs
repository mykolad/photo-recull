using System.Globalization;
using PhotoRecull.Core;

namespace PhotoRecull.Tests;

public class DurationTextTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");

    [Theory]
    [InlineData(0.4, "under 1 s")]
    [InlineData(37, "37 s")]
    [InlineData(157, "2 min 37 s")]
    [InlineData(3900, "1 h 5 min")]
    [InlineData(-157, "2 min 37 s")]
    public void Formats(double seconds, string expected) =>
        Assert.Equal(expected.Replace(' ', '\u00A0'), DurationText.Format(TimeSpan.FromSeconds(seconds), English));
}
