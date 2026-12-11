using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Sets;

/// <summary>
/// <c>SADD key member [member ...]</c>: adds members, creating the set if missing.
/// Returns how many were <b>newly</b> added (duplicates, even within one call, count once). O(1) per member.
/// </summary>
public sealed class SAddCommand : ICommand
{
    public string Name => "SADD";

    public int Arity => -3;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!db.TryGetOrCreate<RedisSet>(RedisKey.From(args[1]), out var set, out var error))
        {
            return error;
        }

        long added = 0;
        for (int i = 2; i < args.Length; i++)
        {
            // HashSet.Add returns false if the member was already there: no separate Contains needed.
            if (set.Members.Add(RedisKey.From(args[i])))
            {
                added++;
            }
        }

        return new IntegerReply(added);
    }
}
