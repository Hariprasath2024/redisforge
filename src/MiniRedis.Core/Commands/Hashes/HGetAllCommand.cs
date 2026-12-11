using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Hashes;

/// <summary>
/// <c>HGETALL key</c>: a <b>flat</b> array <c>[field1, value1, field2, value2, ...]</c>, in no particular
/// order; an empty array if the key is missing. O(N).
/// </summary>
/// <remarks>RESP2 has no "map" type (RESP3 does), so pairs are flattened. Clients re-pair them.</remarks>
public sealed class HGetAllCommand : ICommand
{
    public string Name => "HGETALL";

    public int Arity => 2;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!db.TryGetAs<RedisHash>(RedisKey.From(args[1]), out var hash, out var error))
        {
            return error;
        }

        if (hash is null)
        {
            return ArrayReply.Empty;
        }

        var items = new List<Reply>(hash.Fields.Count * 2);
        foreach (var (field, value) in hash.Fields)
        {
            items.Add(new BulkStringReply(field.ToArray()));
            items.Add(new BulkStringReply(value));
        }

        return new ArrayReply(items);
    }
}
