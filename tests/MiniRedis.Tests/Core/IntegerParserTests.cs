using System.Text;
using MiniRedis.Core.Parsing;

namespace MiniRedis.Tests.Core;

public sealed class IntegerParserTests
{
    [Theory]
    [InlineData("0", 0L)]
    [InlineData("1", 1L)]
    [InlineData("-1", -1L)]
    [InlineData("1234567890", 1234567890L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("-9223372036854775808", long.MinValue)]
    public void Parses_valid_integers(string text, long expected)
    {
        Assert.True(IntegerParser.TryParse(Encoding.ASCII.GetBytes(text), out long value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("+5")]                      // no plus sign
    [InlineData(" 5")]                      // no whitespace
    [InlineData("5 ")]
    [InlineData("05")]                      // no leading zeros
    [InlineData("00")]
    [InlineData("-0")]                      // only one way to write zero
    [InlineData("1.5")]
    [InlineData("1e3")]
    [InlineData("abc")]
    [InlineData("9223372036854775808")]     // long.MaxValue + 1
    [InlineData("-9223372036854775809")]    // long.MinValue - 1
    [InlineData("99999999999999999999")]    // overflows even ulong
    [InlineData("123456789012345678901")]   // longer than any valid input
    public void Rejects_invalid_integers(string text)
    {
        Assert.False(IntegerParser.TryParse(Encoding.ASCII.GetBytes(text), out _));
    }
}
