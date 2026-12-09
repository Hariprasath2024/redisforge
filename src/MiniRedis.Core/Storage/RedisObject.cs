namespace MiniRedis.Core.Storage;

/// <summary>
/// Base type of every value stored in the keyspace:
/// <see cref="RedisString"/>, <see cref="RedisList"/>, <see cref="RedisSet"/>, <see cref="RedisHash"/>.
/// </summary>
/// <remarks>
/// Commands use pattern matching (<c>value is RedisList list</c>) to check the type and
/// return a <c>WRONGTYPE</c> error when it does not match, just like Redis.
/// <para>
/// <b>Invariant:</b> a collection in the keyspace is never empty. When a command removes the last
/// element, it must also remove the key. That is why <c>EXISTS</c> and <c>TYPE</c> treat
/// "empty list" and "no key" the same, exactly like Redis.
/// </para>
/// </remarks>
public abstract class RedisObject
{
    /// <summary>The name reported by <c>TYPE</c>: <c>string</c>, <c>list</c>, <c>set</c> or <c>hash</c>.</summary>
    public abstract string TypeName { get; }
}
