namespace MiniRedis.Core.Storage;

/// <summary>A map of binary-safe fields to binary-safe values, like a small object: <c>user:1 → {name, age}</c>.</summary>
/// <remarks>
/// Fields are <see cref="RedisKey"/> (they need equality and hashing). Values are plain arrays,
/// stored without copying and never modified in place.
/// </remarks>
public sealed class RedisHash : RedisObject
{
    public override string TypeName => "hash";

    public Dictionary<RedisKey, byte[]> Fields { get; } = new();
}
