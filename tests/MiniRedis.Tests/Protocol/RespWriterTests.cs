using System.Buffers;
using System.Text;
using MiniRedis.Core.Replies;
using MiniRedis.Protocol;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Protocol;

public sealed class RespWriterTests
{
    private static string Serialize(Reply reply)
    {
        var buffer = new ArrayBufferWriter<byte>();
        RespWriter.Write(buffer, reply);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void Simple_string() => Assert.Equal("+OK\r\n", Serialize(Reply.Ok));

    [Fact]
    public void Error() => Assert.Equal("-ERR syntax error\r\n", Serialize(ErrorReply.Syntax));

    [Theory]
    [InlineData(0, ":0\r\n")]
    [InlineData(42, ":42\r\n")]
    [InlineData(-2, ":-2\r\n")]
    [InlineData(long.MinValue, ":-9223372036854775808\r\n")]
    public void Integer(long value, string expected) => Assert.Equal(expected, Serialize(Int(value)));

    [Fact]
    public void Bulk_string_is_length_prefixed() => Assert.Equal("$5\r\nhello\r\n", Serialize(Bulk("hello")));

    [Fact]
    public void Empty_bulk_string() => Assert.Equal("$0\r\n\r\n", Serialize(Bulk("")));

    [Fact]
    public void Bulk_string_may_contain_crlf_because_of_the_length_prefix()
    {
        Assert.Equal("$4\r\na\r\nb\r\n", Serialize(Bulk("a\r\nb")));
    }

    [Fact]
    public void Bulk_length_counts_bytes_not_characters()
    {
        Assert.Equal("$2\r\né\r\n", Serialize(Bulk("é"))); // é is 2 bytes in UTF-8
    }

    [Fact]
    public void The_two_nulls_are_different()
    {
        Assert.Equal("$-1\r\n", Serialize(NullReply.Instance));
        Assert.Equal("*-1\r\n", Serialize(NullArrayReply.Instance));
    }

    [Fact]
    public void Array_with_nested_items()
    {
        var reply = new ArrayReply([Int(1), Bulk("a"), new ArrayReply([NullReply.Instance])]);

        Assert.Equal("*3\r\n:1\r\n$1\r\na\r\n*1\r\n$-1\r\n", Serialize(reply));
    }

    [Fact]
    public void Empty_array() => Assert.Equal("*0\r\n", Serialize(ArrayReply.Empty));

    [Fact]
    public void Newlines_in_errors_are_replaced_so_they_cannot_break_framing()
    {
        // Error messages can echo client input (unknown command 'x'). A \r\n in there would end the error
        // early and let the client inject a fake reply after it.
        Assert.Equal("-ERR a  +OK\r\n", Serialize(new ErrorReply("ERR a\r\n+OK")));
    }
}
