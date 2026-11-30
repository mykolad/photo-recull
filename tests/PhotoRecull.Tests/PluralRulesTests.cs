using System.Globalization;
using PhotoRecull.Core.Localization;

namespace PhotoRecull.Tests;

// Unicode CLDR's plural rules, for whole numbers.
public class PluralRulesTests
{
    private static PluralCategory In(string language, long count) => PluralRules.Select(count, CultureInfo.GetCultureInfo(language));

    [Theory]
    [InlineData(1, PluralCategory.One)]
    [InlineData(0, PluralCategory.Other)]
    [InlineData(2, PluralCategory.Other)]
    [InlineData(11, PluralCategory.Other)]
    [InlineData(21, PluralCategory.Other)]
    public void EnglishGermanAndEstonian_HaveOneAndOther(long count, PluralCategory expected)
    {
        Assert.Equal(expected, In("en", count));
        Assert.Equal(expected, In("de", count));
        Assert.Equal(expected, In("et", count));
    }

    [Theory]
    [InlineData(1, PluralCategory.One)]
    [InlineData(21, PluralCategory.One)]
    [InlineData(101, PluralCategory.One)]
    [InlineData(2, PluralCategory.Few)]
    [InlineData(4, PluralCategory.Few)]
    [InlineData(22, PluralCategory.Few)]
    [InlineData(0, PluralCategory.Many)]
    [InlineData(5, PluralCategory.Many)]
    [InlineData(11, PluralCategory.Many)]
    [InlineData(12, PluralCategory.Many)]
    [InlineData(14, PluralCategory.Many)]
    [InlineData(111, PluralCategory.Many)]
    public void Ukrainian_HasOneFewAndMany(long count, PluralCategory expected) =>
        Assert.Equal(expected, In("uk", count));

    [Theory]
    [InlineData(1, PluralCategory.One)]
    [InlineData(21, PluralCategory.Many)] // Unlike Ukrainian: "21 zdjęć".
    [InlineData(22, PluralCategory.Few)]
    [InlineData(12, PluralCategory.Many)]
    [InlineData(5, PluralCategory.Many)]
    public void Polish_OnlyOneIsOne(long count, PluralCategory expected) =>
        Assert.Equal(expected, In("pl", count));

    [Theory]
    [InlineData("fr", 0, PluralCategory.One)]
    [InlineData("fr", 1, PluralCategory.One)]
    [InlineData("fr", 2, PluralCategory.Other)]
    [InlineData("fr", 1_000_000, PluralCategory.Many)]
    [InlineData("es", 0, PluralCategory.Other)]
    [InlineData("es", 1_000_000, PluralCategory.Many)]
    [InlineData("pt-BR", 0, PluralCategory.One)]
    [InlineData("pt-BR", 2, PluralCategory.Other)]
    [InlineData("pt-BR", 1_000_000, PluralCategory.Many)]
    [InlineData("pt-PT", 1_000_000, PluralCategory.Many)]
    [InlineData("pt-PT", 0, PluralCategory.Other)]
    [InlineData("ja", 1, PluralCategory.Other)]
    public void OtherLanguages(string language, long count, PluralCategory expected) =>
        Assert.Equal(expected, In(language, count));

    [Fact]
    public void RequiredCategories_AlwaysIncludeOther()
    {
        foreach (var language in new[] { "en", "de", "uk", "et", "pl", "fr", "ja", "ar", "he" })
            Assert.Contains(PluralCategory.Other, PluralRules.RequiredCategories(CultureInfo.GetCultureInfo(language)));
        Assert.Equal([PluralCategory.One, PluralCategory.Few, PluralCategory.Many, PluralCategory.Other],
            PluralRules.RequiredCategories(CultureInfo.GetCultureInfo("uk")));
    }
}
