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

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        var key = RedisKey.From(args[1]);

        if (!db.TryGet(key, out var value))
        {
            return NullReply.Instance;
        }

        return value is RedisString str
            ? new BulkStringReply(str.Value)
            : ErrorReply.WrongType;
    }
}
