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

    /// <summary>Same as <see cref="Strings"/>, sorted: for replies whose order is unspecified (KEYS, SMEMBERS).</summary>
    public static string[] SortedStrings(Reply reply) =>
        Strings(reply).Order(StringComparer.Ordinal).ToArray();
}
