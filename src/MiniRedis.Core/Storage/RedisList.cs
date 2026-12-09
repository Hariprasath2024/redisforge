namespace MiniRedis.Core.Storage;

/// <summary>A list of binary-safe elements, stored in a ring-buffer <see cref="Deque{T}"/>.</summary>
/// <remarks>
/// Elements are stored without copying (ownership rule, see <see cref="RedisString"/>) and are never
/// modified in place, so replies can reference them directly.
/// <para>
/// Real Redis uses a <i>quicklist</i>: a doubly linked list of compact byte arrays (listpacks).
/// That trades some CPU for far less memory per element. See DATABASE_INTERNALS.md §2.
/// </para>
/// </remarks>
public sealed class RedisList : RedisObject
{
    public override string TypeName => "list";

    public Deque<byte[]> Items { get; } = new();
}
