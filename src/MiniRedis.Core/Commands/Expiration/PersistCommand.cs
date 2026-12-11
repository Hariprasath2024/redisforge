using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Expiration;

/// <summary>
/// <c>PERSIST key</c>: removes the TTL so the key lives forever.
/// Returns 1 if a TTL was removed, 0 if the key is missing or had none. O(1).
/// </summary>
public sealed class PersistCommand : ICommand
{
    public string Name => "PERSIST";

    public int Arity => 2;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args) =>
        new IntegerReply(db.Persist(RedisKey.From(args[1])) ? 1 : 0);
}
