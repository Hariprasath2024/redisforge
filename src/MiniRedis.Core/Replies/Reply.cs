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

    public static ErrorReply WrongArity(string commandName) =>
        new($"ERR wrong number of arguments for '{commandName.ToLowerInvariant()}' command");
}

/// <summary>A signed 64-bit integer, for counts, lengths and booleans (0/1).</summary>
public sealed record IntegerReply(long Value) : Reply;

/// <summary>Binary-safe bytes, such as the value returned by <c>GET</c>.</summary>
public sealed record BulkStringReply(byte[] Value) : Reply
{
    // Records compare members with EqualityComparer<T>.Default. For byte[] that means
    // reference equality, which is not what we want. Compare contents instead.
    public bool Equals(BulkStringReply? other) =>
        other is not null && Value.AsSpan().SequenceEqual(other.Value);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Value);
        return hash.ToHashCode();
    }

    public override string ToString() => $"Bulk(\"{Encoding.UTF8.GetString(Value)}\")";
}

/// <summary>"No value", for example <c>GET</c> on a missing key. RESP2 encodes it as <c>$-1</c>.</summary>
public sealed record NullReply : Reply
{
    public static NullReply Instance { get; } = new();

    private NullReply() { }
}

/// <summary>An ordered list of replies, for example the result of <c>KEYS</c>.</summary>
public sealed record ArrayReply(IReadOnlyList<Reply> Items) : Reply
{
    // Same problem as BulkStringReply: compare the items, not the list reference.
    public bool Equals(ArrayReply? other) =>
        other is not null && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => Items.Count;

    public override string ToString() => $"[{string.Join(", ", Items)}]";
}
