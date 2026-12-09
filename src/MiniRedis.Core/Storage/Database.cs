using System.Diagnostics.CodeAnalysis;

namespace MiniRedis.Core.Storage;

/// <summary>
/// The keyspace: every key and its value.
/// </summary>
/// <remarks>
/// <para>
/// <b>NOT thread-safe, on purpose.</b> Only the single command executor touches it (ADR-002),
/// so a plain <see cref="Dictionary{TKey,TValue}"/> is correct and faster than a concurrent one.
/// </para>
/// <para>
/// Why wrap the dictionary instead of exposing it? Every read and write goes through these
/// few methods. In Phase 3 that is exactly where we add "is this key expired?" checks,
/// without touching any command.
/// </para>
/// </remarks>
public sealed class Database
{
    private readonly Dictionary<RedisKey, RedisObject> _keyspace = new();

    /// <summary>Number of keys. O(1).</summary>
    public int Count => _keyspace.Count;

    /// <summary>All keys, in no guaranteed order. O(n) to enumerate.</summary>
    /// <remarks>Do not modify the database while enumerating: Dictionary throws.</remarks>
    public IEnumerable<RedisKey> Keys => _keyspace.Keys;

    /// <summary>Looks up a key. Average O(1).</summary>
    public bool TryGet(RedisKey key, [MaybeNullWhen(false)] out RedisObject value) =>
        _keyspace.TryGetValue(key, out value);

    /// <summary>Average O(1).</summary>
    public bool ContainsKey(RedisKey key) => _keyspace.ContainsKey(key);

    /// <summary>Inserts or overwrites (any type). Average O(1); O(n) when the table resizes.</summary>
    public void Set(RedisKey key, RedisObject value) => _keyspace[key] = value;

    /// <summary>Removes a key. Returns <c>true</c> if it existed. Average O(1).</summary>
    public bool Remove(RedisKey key) => _keyspace.Remove(key);
}
