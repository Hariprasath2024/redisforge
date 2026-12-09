namespace MiniRedis.Core.Storage;

/// <summary>An unordered collection of unique binary-safe members.</summary>
/// <remarks>
/// Members reuse <see cref="RedisKey"/>: we need exactly the same thing as for keys, an immutable
/// byte string with content-based equality and randomized hashing.
/// </remarks>
public sealed class RedisSet : RedisObject
{
    public override string TypeName => "set";

    public HashSet<RedisKey> Members { get; } = new();
}
