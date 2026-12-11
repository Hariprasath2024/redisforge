using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Keys;

/// <summary>
/// <c>DBSIZE</c>: the number of keys. O(1). Like Redis, it can include expired keys that were not reclaimed yet.
/// </summary>
public sealed class DbSizeCommand : ICommand
{
    public string Name => "DBSIZE";

    public int Arity => 1;

    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args) => new IntegerReply(db.Count);
}
