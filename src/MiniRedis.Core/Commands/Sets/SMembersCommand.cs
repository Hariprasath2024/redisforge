using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Sets;

/// <summary>
/// <c>SMEMBERS key</c>: all members in no particular order; an empty array if the key is missing. O(N).
/// </summary>
public sealed class SMembersCommand : ICommand
{
    public string Name => "SMEMBERS";

    public int Arity => 2;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!db.TryGetAs<RedisSet>(RedisKey.From(args[1]), out var set, out var error))
        {
            return error;
        }

        if (set is null)
        {
            return ArrayReply.Empty;
        }

        var members = new List<Reply>(set.Members.Count);
        foreach (var member in set.Members)
        {
            members.Add(new BulkStringReply(member.ToArray()));
        }

        return new ArrayReply(members);
    }
}
