using System.Globalization;
using PhotoRecull.Core;

namespace PhotoRecull.Tests;

public class FileSizeTextTests
{
    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(274_726_912L, "262 MB")]
    [InlineData(1_159_641_169L, "1.08 GB")]
    public void Format_UsesBinaryUnitsWithTwoSignificantDecimals(long bytes, string expected)
    {
        Assert.Equal(expected, FileSizeText.Format(bytes, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(0L, 22_649_241L, "0.0 MB")]
    [InlineData(11_324_620L, 22_649_241L, "10.8 MB")]
    [InlineData(22_649_241L, 22_649_241L, "21.6 MB")]
    [InlineData(0L, 1_943_430_000L, "0.00 GB")]
    [InlineData(1_943_430_000L, 1_943_430_000L, "1.81 GB")]
    public void FormatCountingUp_KeepsTheFinalSizesUnit(long bytes, long finalBytes, string expected)
    {
        Assert.Equal(expected, FileSizeText.FormatCountingUp(bytes, finalBytes, CultureInfo.InvariantCulture));
    }
}
