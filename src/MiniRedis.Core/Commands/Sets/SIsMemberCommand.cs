using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Sets;

/// <summary><c>SISMEMBER key member</c>: 1 if the member is in the set, otherwise 0. O(1).</summary>
public sealed class SIsMemberCommand : ICommand
{
    public string Name => "SISMEMBER";

    public int Arity => 3;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!db.TryGetAs<RedisSet>(RedisKey.From(args[1]), out var set, out var error))
        {
            return error;
        }

        bool isMember = set is not null && set.Members.Contains(RedisKey.From(args[2]));
        return new IntegerReply(isMember ? 1 : 0);
    }
}
