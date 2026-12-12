using Settle.Domain;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

public class PortionInputTests
{
    [Theory]
    [InlineData("")]
    [InlineData("anything")]
    public void Equal_always_returns_one(string text)
    {
        Assert.Equal(1, PortionInput.ParseWeight(SplitMode.Equal, text));
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData(" 42 ", 42)]
    [InlineData("9223372036854775807", long.MaxValue)]
    public void Shares_accepts_positive_whole_numbers(string text, long expected)
    {
        Assert.Equal(expected, PortionInput.ParseWeight(SplitMode.Shares, text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("99999999999999999999")]
    public void Shares_rejects_non_positive_or_non_integer_values(string text)
    {
        Assert.Throws<ArgumentException>(() => PortionInput.ParseWeight(SplitMode.Shares, text));
    }

    [Theory]
    [InlineData(SplitMode.Exact, "12.50", 1250)]
    [InlineData(SplitMode.Exact, " 100 ", 10000)]
    [InlineData(SplitMode.Percent, "33.33", 3333)]
    [InlineData(SplitMode.Percent, "50.5", 5050)]
    public void Exact_and_percent_parse_decimal_amounts(SplitMode mode, string text, long expected)
    {
        Assert.Equal(expected, PortionInput.ParseWeight(mode, text));
    }

    [Theory]
    [InlineData(SplitMode.Exact, "0")]
    [InlineData(SplitMode.Exact, "1.234")]
    [InlineData(SplitMode.Percent, "")]
    [InlineData(SplitMode.Percent, "-5")]
    public void Exact_and_percent_reject_invalid_amounts(SplitMode mode, string text)
    {
        Assert.Throws<ArgumentException>(() => PortionInput.ParseWeight(mode, text));
    }

    [Fact]
    public void Null_text_and_undefined_mode_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => PortionInput.ParseWeight(SplitMode.Equal, null!));
        Assert.Throws<ArgumentNullException>(() => PortionInput.ParseWeight(SplitMode.Shares, null!));
        Assert.Throws<ArgumentNullException>(() => PortionInput.ParseWeight(SplitMode.Exact, null!));
        Assert.Throws<ArgumentNullException>(() => PortionInput.ParseWeight(SplitMode.Percent, null!));
        Assert.Throws<ArgumentException>(() => PortionInput.ParseWeight((SplitMode)99, "1"));
    }
}
