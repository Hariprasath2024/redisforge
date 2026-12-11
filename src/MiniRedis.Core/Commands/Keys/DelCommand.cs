using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Keys;

/// <summary>
/// <c>DEL key [key ...]</c>: the number of keys actually removed. O(N) in the number of keys.
/// </summary>
/// <remarks><c>DEL a a</c> returns 1: the second <c>a</c> is already gone.</remarks>
public sealed class DelCommand : ICommand
{
    public string Name => "DEL";

    public int Arity => -2;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        long removed = 0;
        for (int i = 1; i < args.Length; i++)
        {
            if (db.Remove(RedisKey.From(args[i])))
            {
                removed++;
            }
        }

        return new IntegerReply(removed);
    }
}
