using System.Text;

namespace MiniRedis.Core.Replies;

/// <summary>
/// The result of executing a command, independent of any wire protocol (ADR-004).
/// </summary>
/// <remarks>
/// The reply kinds mirror RESP2 because those are the kinds of answers Redis gives,
/// but nothing here knows about bytes on the wire. The Protocol layer (Phase 5) turns a
/// <see cref="Reply"/> into bytes.
/// <para>
/// Records give us immutability and value equality, so tests can write
/// <c>Assert.Equal(new IntegerReply(1), reply)</c>.
/// </para>
/// </remarks>
public abstract record Reply
{
    /// <summary>The ubiquitous <c>+OK</c>. Cached: it is returned by many commands.</summary>
    public static Reply Ok { get; } = new SimpleStringReply("OK");
}

/// <summary>A short, non-binary status message such as <c>OK</c> or <c>PONG</c>.</summary>
public sealed record SimpleStringReply(string Value) : Reply;

/// <summary>
/// An error. By Redis convention the message starts with an error code in capitals
/// (<c>ERR</c>, <c>WRONGTYPE</c>), followed by a space and a description.
/// </summary>
public sealed record ErrorReply(string Message) : Reply
{
    public static ErrorReply Syntax { get; } = new("ERR syntax error");

    public static ErrorReply WrongType { get; } =
        new("WRONGTYPE Operation against a key holding the wrong kind of value");

    public static ErrorReply NotInteger { get; } = new("ERR value is not an integer or out of range");

    public static ErrorReply MustBePositive { get; } = new("ERR value is out of range, must be positive");

    public static ErrorReply StringTooLong { get; } =
        new("ERR string exceeds maximum allowed size (proto-max-bulk-len)");

    public static ErrorReply WrongArity(string commandName) =>
        new($"ERR wrong number of arguments for '{commandName.ToLowerInvariant()}' command");

    public static ErrorReply InvalidExpireTime(string commandName) =>
        new($"ERR invalid expire time in '{commandName.ToLowerInvariant()}' command");
}

/// <summary>A signed 64-bit integer, for counts, lengths and booleans (0/1).</summary>
public sealed record IntegerReply(long Value) : Reply;

/// <summary>Binary-safe bytes, such as the value returned by <c>GET</c>.</summary>
/// <remarks>
/// <see cref="ReadOnlyMemory{T}"/> rather than <c>byte[]</c>: a value may live in a larger buffer
/// (see <c>RedisString</c>), and the reply must expose only the used part, without copying.
/// "ReadOnly" also documents that the writer must never modify it.
/// </remarks>
public sealed record BulkStringReply(ReadOnlyMemory<byte> Value) : Reply
{
    // Records compare members with EqualityComparer<T>.Default, which for memory/arrays is
    // reference-based. We want "same bytes", so we compare contents.
    public bool Equals(BulkStringReply? other) =>
        other is not null && Value.Span.SequenceEqual(other.Value.Span);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Value.Span);
        return hash.ToHashCode();
    }

    public override string ToString() => $"Bulk(\"{Encoding.UTF8.GetString(Value.Span)}\")";
}

/// <summary>"No value" in place of a string, e.g. <c>GET</c> on a missing key. RESP2: <c>$-1</c>.</summary>
public sealed record NullReply : Reply
{
    public static NullReply Instance { get; } = new();

    private NullReply() { }
}

/// <summary>"No value" in place of an array, e.g. <c>LPOP missing 2</c>. RESP2: <c>*-1</c>.</summary>
/// <remarks>RESP2 distinguishes the two nulls, and clients rely on the difference.</remarks>
public sealed record NullArrayReply : Reply
{
    public static NullArrayReply Instance { get; } = new();

    private NullArrayReply() { }
}

/// <summary>An ordered list of replies, for example the result of <c>KEYS</c>.</summary>
public sealed record ArrayReply(IReadOnlyList<Reply> Items) : Reply
{
    public static ArrayReply Empty { get; } = new([]);

    // Same problem as BulkStringReply: compare the items, not the list reference.
    public bool Equals(ArrayReply? other) =>
        other is not null && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => Items.Count;

    public override string ToString() => $"[{string.Join(", ", Items)}]";
}
