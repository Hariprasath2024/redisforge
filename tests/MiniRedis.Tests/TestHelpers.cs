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

    /// <summary>Extracts an array reply's bulk strings as sorted text (KEYS order is unspecified).</summary>
    public static string[] SortedStrings(Reply reply) =>
        Assert.IsType<ArrayReply>(reply).Items
            .Select(item => Encoding.UTF8.GetString(Assert.IsType<BulkStringReply>(item).Value))
            .Order(StringComparer.Ordinal)
            .ToArray();
}
