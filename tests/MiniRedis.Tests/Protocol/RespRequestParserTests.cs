using System.Text;
using MiniRedis.Protocol;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Protocol;

public sealed class RespRequestParserTests
{
    private static ParseResult Parse(string input, ProtocolLimits? limits = null) =>
        RespRequestParser.Parse(Encoding.UTF8.GetBytes(input), limits ?? ProtocolLimits.Default);

    private static string[] Words(ParseResult result) =>
        result.Arguments.Select(a => Encoding.UTF8.GetString(a)).ToArray();

    [Fact]
    public void Parses_an_array_of_bulk_strings()
    {
        var result = Parse("*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$5\r\nhello\r\n");

        Assert.Equal(ParseStatus.Complete, result.Status);
        Assert.Equal(new[] { "SET", "k", "hello" }, Words(result));
        Assert.Equal(31, result.Consumed);
    }

    [Fact]
    public void Consumes_only_the_first_command()
    {
        string first = RespText("PING");
        var result = Parse(first + RespText("GET", "k"));

        Assert.Equal(new[] { "PING" }, Words(result));
        Assert.Equal(first.Length, result.Consumed);
    }

    [Fact]
    public void Bulk_data_may_contain_crlf_and_any_byte()
    {
        // The core advantage of length-prefix framing: the parser never looks inside the data.
        byte[] value = [(byte)'a', (byte)'\r', (byte)'\n', 0x00, 0xFF, (byte)'b'];
        byte[] request = Resp("SET"u8.ToArray(), "k"u8.ToArray(), value);

        var result = RespRequestParser.Parse(request, ProtocolLimits.Default);

        Assert.Equal(ParseStatus.Complete, result.Status);
        Assert.Equal(value, result.Arguments[2]);
    }

    [Fact]
    public void Empty_bulk_string_is_an_empty_argument()
    {
        var result = Parse("*2\r\n$4\r\nECHO\r\n$0\r\n\r\n");

        Assert.Equal(new[] { "ECHO", "" }, Words(result));
    }

    [Theory]
    [InlineData("*0\r\n")]
    [InlineData("*-1\r\n")]
    [InlineData("*-5\r\n")] // Redis ignores any count ≤ 0
    public void Non_positive_count_is_an_ignored_empty_request(string input)
    {
        var result = Parse(input);

        Assert.Equal(ParseStatus.Complete, result.Status);
        Assert.Empty(result.Arguments);
        Assert.Equal(input.Length, result.Consumed);
    }

    [Theory]
    [InlineData("*abc\r\n")]
    [InlineData("*+3\r\n")] // strict integers
    [InlineData("*03\r\n")]
    [InlineData("*\r\n")]
    public void Invalid_count_is_an_error(string input)
    {
        Assert.Equal(RespRequestParser.InvalidMultibulkLengthError, Parse(input).ErrorMessage);
    }

    [Fact]
    public void Count_above_the_limit_is_an_error()
    {
        var limits = new ProtocolLimits { MaxArguments = 2 };

        Assert.Equal(RespRequestParser.InvalidMultibulkLengthError, Parse("*3\r\n", limits).ErrorMessage);
    }

    [Theory]
    [InlineData("*1\r\n:5\r\n", "ERR Protocol error: expected '$', got ':'")]
    [InlineData("*1\r\n\0\r\n", "ERR Protocol error: expected '$', got '?'")] // unprintable byte is masked
    public void Argument_must_be_a_bulk_string(string input, string expectedError)
    {
        Assert.Equal(expectedError, Parse(input).ErrorMessage);
    }

    [Theory]
    [InlineData("*1\r\n$abc\r\n")]
    [InlineData("*1\r\n$-1\r\n")] // a null bulk string is valid in replies, not in requests
    [InlineData("*1\r\n$05\r\nhello\r\n")]
    public void Invalid_bulk_length_is_an_error(string input)
    {
        Assert.Equal(RespRequestParser.InvalidBulkLengthError, Parse(input).ErrorMessage);
    }

    [Fact]
    public void Bulk_length_above_the_limit_is_an_error_before_any_data_arrives()
    {
        var limits = new ProtocolLimits { MaxBulkLength = 10 };

        Assert.Equal(RespRequestParser.InvalidBulkLengthError, Parse("*1\r\n$11\r\n", limits).ErrorMessage);
    }

    [Fact]
    public void Missing_crlf_after_bulk_data_is_an_error()
    {
        // Redis silently skips these two bytes; we reject them (documented difference).
        Assert.Equal(RespRequestParser.MissingCrLfError, Parse("*1\r\n$4\r\nPINGxx").ErrorMessage);
    }

    [Fact]
    public void Header_without_crlf_beyond_the_limit_is_an_error()
    {
        var limits = new ProtocolLimits { MaxInlineLength = 16 };

        Assert.Equal(RespRequestParser.TooBigCountError, Parse("*" + new string('1', 20), limits).ErrorMessage);
        Assert.Equal(RespRequestParser.TooBigBulkCountError, Parse("*1\r\n$" + new string('1', 20), limits).ErrorMessage);
    }

    [Fact]
    public void Announced_large_bulk_with_little_data_is_incomplete_not_allocated()
    {
        // A 500 MB argument announced but not yet sent must just wait for more data.
        var result = Parse("*2\r\n$3\r\nSET\r\n$500000000\r\nabc");

        Assert.Equal(ParseStatus.Incomplete, result.Status);
    }

    [Fact]
    public void Every_possible_split_point_yields_incomplete_then_the_same_command()
    {
        byte[] full = Resp("SET"u8.ToArray(), "key"u8.ToArray(), "a\r\nb"u8.ToArray());

        for (int split = 0; split < full.Length; split++)
        {
            var partial = RespRequestParser.Parse(full.AsSpan(0, split), ProtocolLimits.Default);
            Assert.True(partial.Status == ParseStatus.Incomplete, $"Split at {split} was {partial.Status}");
        }

        var whole = RespRequestParser.Parse(full, ProtocolLimits.Default);
        Assert.Equal(new[] { "SET", "key", "a\r\nb" }, Words(whole));
        Assert.Equal(full.Length, whole.Consumed);
    }
}
