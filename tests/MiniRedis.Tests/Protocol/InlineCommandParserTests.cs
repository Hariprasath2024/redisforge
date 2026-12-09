using System.Text;
using MiniRedis.Protocol;

namespace MiniRedis.Tests.Protocol;

public sealed class InlineCommandParserTests
{
    private static ParseResult Parse(string input) => InlineCommandParser.Parse(Encoding.UTF8.GetBytes(input));

    private static string[] Words(ParseResult result) =>
        result.Arguments.Select(a => Encoding.UTF8.GetString(a)).ToArray();

    [Fact]
    public void Parses_a_simple_command()
    {
        var result = Parse("SET key value\r\n");

        Assert.Equal(ParseStatus.Complete, result.Status);
        Assert.Equal(new[] { "SET", "key", "value" }, Words(result));
        Assert.Equal(15, result.Consumed); // including \r\n
    }

    [Fact]
    public void Accepts_bare_newline_and_extra_whitespace()
    {
        var result = Parse("  GET \t key  \n");

        Assert.Equal(new[] { "GET", "key" }, Words(result));
    }

    [Fact]
    public void Consumes_only_the_first_command()
    {
        var result = Parse("PING\r\nGET k\r\n");

        Assert.Equal(new[] { "PING" }, Words(result));
        Assert.Equal(6, result.Consumed); // the second command stays in the buffer for the next call
    }

    [Theory]
    [InlineData("")]
    [InlineData("SET k")]
    [InlineData("SET k v\r")] // \r alone is not a line end
    public void Missing_newline_is_incomplete(string input)
    {
        Assert.Equal(ParseStatus.Incomplete, Parse(input).Status);
    }

    [Fact]
    public void Blank_line_is_a_complete_empty_command()
    {
        var result = Parse("\r\n");

        Assert.Equal(ParseStatus.Complete, result.Status);
        Assert.Empty(result.Arguments);
        Assert.Equal(2, result.Consumed);
    }

    [Theory]
    [InlineData("SET k \"hello world\"\r\n", "hello world")]
    [InlineData("SET k 'hello world'\r\n", "hello world")]
    [InlineData("SET k \"\"\r\n", "")]                       // empty argument
    [InlineData("SET k \"a\\nb\"\r\n", "a\nb")]              // \n escape
    [InlineData("SET k \"say \\\"hi\\\"\"\r\n", "say \"hi\"")] // \" escape
    [InlineData("SET k \"\\x41\\x42\"\r\n", "AB")]           // hex escapes
    [InlineData("SET k 'it\\'s'\r\n", "it's")]               // \' in single quotes
    [InlineData("SET k 'a\\nb'\r\n", "a\\nb")]               // no other escapes in single quotes
    public void Handles_quotes_and_escapes(string input, string expectedValue)
    {
        var result = Parse(input);

        Assert.Equal(ParseStatus.Complete, result.Status);
        Assert.Equal(expectedValue, Words(result)[2]);
    }

    [Theory]
    [InlineData("SET k \"unclosed\r\n")]
    [InlineData("SET k 'unclosed\r\n")]
    [InlineData("SET k \"abc\"def\r\n")] // closing quote must be followed by a space
    public void Unbalanced_quotes_are_a_protocol_error(string input)
    {
        var result = Parse(input);

        Assert.Equal(ParseStatus.Error, result.Status);
        Assert.Equal(InlineCommandParser.UnbalancedQuotesError, result.ErrorMessage);
    }

    [Fact]
    public void Line_over_the_limit_is_an_error_even_before_its_newline_arrives()
    {
        var withoutNewline = new byte[InlineCommandParser.MaxLineLength + 1];
        withoutNewline.AsSpan().Fill((byte)'a');

        Assert.Equal(ParseStatus.Error, InlineCommandParser.Parse(withoutNewline).Status);
    }

    [Fact]
    public void Line_at_the_limit_is_accepted()
    {
        var line = new byte[InlineCommandParser.MaxLineLength + 1];
        line.AsSpan().Fill((byte)'a');
        line[^1] = (byte)'\n';

        Assert.Equal(ParseStatus.Complete, InlineCommandParser.Parse(line).Status);
    }

    [Fact]
    public void Every_possible_split_point_yields_incomplete_then_the_same_command()
    {
        // Simulates TCP delivering the bytes in two pieces, split at every possible position.
        byte[] full = Encoding.UTF8.GetBytes("SET key \"hello world\"\r\n");

        for (int split = 0; split < full.Length; split++)
        {
            var firstPart = InlineCommandParser.Parse(full.AsSpan(0, split));
            Assert.True(firstPart.Status == ParseStatus.Incomplete, $"Split at {split} was {firstPart.Status}");
        }

        var whole = InlineCommandParser.Parse(full);
        Assert.Equal(new[] { "SET", "key", "hello world" }, Words(whole));
    }
}
