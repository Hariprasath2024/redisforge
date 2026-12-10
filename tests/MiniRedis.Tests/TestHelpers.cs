using System.Text;
using MiniRedis.Core.Replies;

namespace MiniRedis.Tests;

/// <summary>Converts readable strings into the byte-level shapes Core works with.</summary>
internal static class TestHelpers
{
    /// <summary><c>Args("SET", "k", "v")</c> → <c>byte[][]</c>, exactly what the protocol layer will produce.</summary>
    public static byte[][] Args(params string[] parts) =>
        parts.Select(Encoding.UTF8.GetBytes).ToArray();

    public static BulkStringReply Bulk(string text) => new(Encoding.UTF8.GetBytes(text));

    public static IntegerReply Int(long value) => new(value);

    /// <summary>An array reply's bulk strings as text, in reply order.</summary>
    public static string[] Strings(Reply reply) =>
        Assert.IsType<ArrayReply>(reply).Items
            .Select(item => Encoding.UTF8.GetString(Assert.IsType<BulkStringReply>(item).Value.Span))
            .ToArray();

    /// <summary>Encodes a command the way client libraries send it: <c>*N</c> then N bulk strings.</summary>
    public static byte[] Resp(params byte[][] arguments)
    {
        var output = new List<byte>();
        output.AddRange(Encoding.ASCII.GetBytes($"*{arguments.Length}\r\n"));
        foreach (byte[] argument in arguments)
        {
            output.AddRange(Encoding.ASCII.GetBytes($"${argument.Length}\r\n"));
            output.AddRange(argument);
            output.AddRange("\r\n"u8.ToArray());
        }

        return output.ToArray();
    }

    /// <summary><c>RespText("SET", "k", "v")</c> → <c>"*3\r\n$3\r\nSET\r\n$1\r\nk\r\n$1\r\nv\r\n"</c>.</summary>
    public static string RespText(params string[] arguments) =>
        Encoding.UTF8.GetString(Resp(Args(arguments)));

    /// <summary>Same as <see cref="Strings"/>, sorted: for replies whose order is unspecified (KEYS, SMEMBERS).</summary>
    public static string[] SortedStrings(Reply reply) =>
        Strings(reply).Order(StringComparer.Ordinal).ToArray();
}
