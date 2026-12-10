using System.Globalization;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Tests;

public class WindowsDatePatternTests
{
    [Theory]
    [InlineData("M/d/yyyy", "/", "{month.integer}/{day.integer}/{year.full}")]
    [InlineData("dd/MM/yyyy", "/", "{day.integer(2)}/{month.integer(2)}/{year.full}")]
    [InlineData("dd.MM.yyyy", ".", "{day.integer(2)}.{month.integer(2)}.{year.full}")]
    [InlineData("yyyy-MM-dd", "-", "{year.full}-{month.integer(2)}-{day.integer(2)}")]
    [InlineData("d MMM yy", "/", "{day.integer} {month.abbreviated} {year.abbreviated(2)}")]
    [InlineData("d/M/y", "/", "{day.integer}/{month.integer}/{year.abbreviated(2)}")]
    [InlineData("dddd, MMMM d", "/", "{dayofweek.full}, {month.full} {day.integer}")]
    public void ADotNetPattern_BecomesTheSameWindowsPattern(string dotNet, string separator, string expected) =>
        Assert.Equal(expected, WindowsDatePattern.FromDotNet(dotNet, separator));

    [Fact]
    public void ASlash_IsTheCulturesDateSeparator() =>
        Assert.Equal("{day.integer}.{month.integer}.{year.full}", WindowsDatePattern.FromDotNet("d/M/yyyy", "."));

    [Theory]
    [InlineData("yyyy'年'M'月'd'日'", "{year.full}年{month.integer}月{day.integer}日")]
    [InlineData("d\\.M\\.yyyy", "{day.integer}.{month.integer}.{year.full}")]
    [InlineData("'{'d'}'", "{openbrace}{day.integer}{closebrace}")]
    [InlineData("dd 'o\\'clock' MM yyyy", "{day.integer(2)} o'clock {month.integer(2)} {year.full}")]
    public void QuotedAndEscapedText_StaysText(string dotNet, string expected) =>
        Assert.Equal(expected, WindowsDatePattern.FromDotNet(dotNet, "/"));

    [Theory]
    [InlineData("en-US", "{month.integer}/{day.integer}/{year.full}")]
    [InlineData("en-150", "{day.integer(2)}/{month.integer(2)}/{year.full}")]
    [InlineData("de-DE", "{day.integer(2)}.{month.integer(2)}.{year.full}")]
    public void ACulturesShortDate_IsItsOwn(string culture, string expected) =>
        Assert.Equal(expected, WindowsDatePattern.ShortDate(new CultureInfo(culture, useUserOverride: false)));

    [Theory]
    [InlineData("en-US", "GregorianCalendar")]
    [InlineData("th-TH", "ThaiCalendar")]
    [InlineData("ar-SA", "UmAlQuraCalendar")]
    public void ACulturesCalendar_IsItsWindowsCalendar(string culture, string expected) =>
        Assert.Equal(expected, WindowsCalendar.IdentifierOf(new CultureInfo(culture, useUserOverride: false).DateTimeFormat.Calendar));
}