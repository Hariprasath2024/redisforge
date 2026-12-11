using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Hashes;

/// <summary>
/// <c>HDEL key field [field ...]</c>: removes fields and returns how many existed.
/// Deletes the key when the hash becomes empty. O(1) per field.
/// </summary>
public sealed class HDelCommand : ICommand
{
    public string Name => "HDEL";

    public int Arity => -3;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        var key = RedisKey.From(args[1]);
        if (!db.TryGetAs<RedisHash>(key, out var hash, out var error))
        {
            return error;
        }

        if (hash is null)
        {
            return new IntegerReply(0);
        }

        long removed = 0;
        for (int i = 2; i < args.Length; i++)
        {
            if (hash.Fields.Remove(RedisKey.From(args[i])))
            {
                removed++;
            }
        }

        if (hash.Fields.Count == 0)
        {
            db.Remove(key);
        }

        return new IntegerReply(removed);
    }
}
