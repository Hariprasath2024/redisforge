using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Hashes;

/// <summary><c>HGET key field</c>: the field's value, or null if the key or field is missing. O(1).</summary>
public sealed class HGetCommand : ICommand
{
    public string Name => "HGET";

    public int Arity => 3;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!db.TryGetAs<RedisHash>(RedisKey.From(args[1]), out var hash, out var error))
        {
            return error;
        }

        if (hash is not null && hash.Fields.TryGetValue(RedisKey.From(args[2]), out var value))
        {
            return new BulkStringReply(value);
        }

        return NullReply.Instance;
    }
}
