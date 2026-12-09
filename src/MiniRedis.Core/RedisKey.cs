using System.Diagnostics;
using System.Text;

namespace MiniRedis.Core;

/// <summary>
/// An immutable, binary-safe key (ADR-003).
/// </summary>
/// <remarks>
/// <para>
/// Why not use <c>byte[]</c> directly as a Dictionary key? Two reasons:
/// </para>
/// <list type="number">
/// <item>Arrays use <b>reference</b> equality: two arrays with the same bytes are different keys.</item>
/// <item>Arrays are mutable: if a caller changed the bytes after insertion, the stored hash
/// would no longer match the contents and the entry would become unreachable.</item>
/// </list>
/// <para>
/// <see cref="RedisKey"/> fixes both: it copies the bytes on creation (nobody else holds
/// a reference) and defines equality as "same bytes".
/// </para>
/// <para>
/// It is a <c>readonly struct</c> wrapping one reference, so it is 8 bytes and adds no extra
/// heap object per key. <c>default(RedisKey)</c> behaves like the empty key.
/// </para>
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
public readonly struct RedisKey : IEquatable<RedisKey>
{
    private readonly byte[]? _bytes;

    private RedisKey(byte[] bytes) => _bytes = bytes;

    /// <summary>Creates a key from raw bytes. The bytes are copied.</summary>
    public static RedisKey From(ReadOnlySpan<byte> bytes) => new(bytes.ToArray());

    /// <summary>Creates a key from text, encoded as UTF-8. Convenient for tests and logs.</summary>
    public static RedisKey FromString(string text) => new(Encoding.UTF8.GetBytes(text));

    /// <summary>Read-only view of the key bytes. No copy, no allocation.</summary>
    public ReadOnlySpan<byte> Span => _bytes;

    public int Length => _bytes?.Length ?? 0;

    /// <summary>Returns a copy of the bytes, so callers can never mutate the key.</summary>
    public byte[] ToArray() => Span.ToArray();

    public bool Equals(RedisKey other) => Span.SequenceEqual(other.Span);

    public override bool Equals(object? obj) => obj is RedisKey other && Equals(other);

    /// <summary>
    /// Hashes every byte. <see cref="HashCode"/> uses a random seed per process, so an attacker
    /// cannot pre-compute many keys that land in the same bucket (hash flooding).
    /// </summary>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Span);
        return hash.ToHashCode();
    }

    public static bool operator ==(RedisKey left, RedisKey right) => left.Equals(right);

    public static bool operator !=(RedisKey left, RedisKey right) => !left.Equals(right);

    /// <summary>UTF-8 decoding for display only. Invalid bytes show as U+FFFD.</summary>
    public override string ToString() => Encoding.UTF8.GetString(Span);
}
