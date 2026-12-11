using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Strings;

/// <summary>
/// <c>GET key</c>: the string value, or null if the key does not exist.
/// <c>WRONGTYPE</c> if the key holds a non-string. Average O(1).
/// </summary>
public sealed class GetCommand : ICommand
{
    public string Name => "GET";

    public int Arity => 2;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!db.TryGetAs<RedisString>(RedisKey.From(args[1]), out var str, out var error))
        {
            return error;
        }

        return str is null ? NullReply.Instance : new BulkStringReply(str.Value);
    }
}
