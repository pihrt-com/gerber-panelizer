using GerberPanelizer.Core.Formatting;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class FlexibleDoubleParserTests
{
    [Theory]
    [InlineData("1.2", 1.2)]
    [InlineData("1,3", 1.3)]
    [InlineData("-0.08", -0.08)]
    [InlineData("-0,08", -0.08)]
    [InlineData(" 170,5 ", 170.5)]
    public void AcceptsDotAndCommaDecimalSeparators(string text, double expected)
    {
        Assert.True(FlexibleDoubleParser.TryParse(text, out var value));
        Assert.Equal(expected, value, 9);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1,234.5")]
    [InlineData("1.234,5")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("abc")]
    public void RejectsEmptyAmbiguousAndNonFiniteValues(string? text)
    {
        Assert.False(FlexibleDoubleParser.TryParse(text, out _));
    }
}
