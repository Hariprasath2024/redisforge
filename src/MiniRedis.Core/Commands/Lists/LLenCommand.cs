using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Lists;

/// <summary><c>LLEN key</c>: the list length, or 0 if the key is missing. O(1).</summary>
public sealed class LLenCommand : ICommand
{
    public string Name => "LLEN";

    public int Arity => 2;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!db.TryGetAs<RedisList>(RedisKey.From(args[1]), out var list, out var error))
        {
            return error;
        }

        return new IntegerReply(list?.Items.Count ?? 0);
    }
}
