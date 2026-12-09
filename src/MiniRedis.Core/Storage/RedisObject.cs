namespace MiniRedis.Core.Storage;

/// <summary>
/// Base type of every value stored in the keyspace.
/// Phase 1 has only <see cref="RedisString"/>. Lists, sets and hashes arrive in Phase 2.
/// </summary>
/// <remarks>
/// Commands use pattern matching (<c>value is RedisString s</c>) to check the type and
/// return a <c>WRONGTYPE</c> error when it does not match, just like Redis.
/// </remarks>
public abstract class RedisObject;
