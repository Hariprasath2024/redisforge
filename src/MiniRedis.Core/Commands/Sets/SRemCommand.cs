using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Sets;

/// <summary>
/// <c>SREM key member [member ...]</c>: removes members and returns how many were actually removed.
/// Deletes the key when the set becomes empty. O(1) per member.
/// </summary>
public sealed class SRemCommand : ICommand
{
    public string Name => "SREM";

    public int Arity => -3;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        var key = RedisKey.From(args[1]);
        if (!db.TryGetAs<RedisSet>(key, out var set, out var error))
        {
            return error;
        }

        if (set is null)
        {
            return new IntegerReply(0);
        }

        long removed = 0;
        for (int i = 2; i < args.Length; i++)
        {
            if (set.Members.Remove(RedisKey.From(args[i])))
            {
                removed++;
            }
        }

        if (set.Members.Count == 0)
        {
            db.Remove(key);
        }

        return new IntegerReply(removed);
    }
}
