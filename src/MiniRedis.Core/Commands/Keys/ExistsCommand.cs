using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Keys;

/// <summary>
/// <c>EXISTS key [key ...]</c>: how many of the given keys exist. O(N) in the number of keys.
/// </summary>
/// <remarks>
/// Duplicates are counted every time: if <c>a</c> exists, <c>EXISTS a a</c> returns 2.
/// Redis documents this explicitly. It keeps the command a pure "count the hits" loop.
/// </remarks>
public sealed class ExistsCommand : ICommand
{
    public string Name => "EXISTS";

    public int Arity => -2;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        long count = 0;
        for (int i = 1; i < args.Length; i++)
        {
            if (db.ContainsKey(RedisKey.From(args[i])))
            {
                count++;
            }
        }

        return new IntegerReply(count);
    }
}
