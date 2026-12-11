using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Hashes;

/// <summary>
/// <c>HSET key field value [field value ...]</c>: sets fields, creating the hash if missing.
/// Returns how many fields were <b>new</b>; overwriting an existing field does not count. O(1) per pair.
/// </summary>
public sealed class HSetCommand : ICommand
{
    public string Name => "HSET";

    public int Arity => -4;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        // "HSET key f1 v1 f2" has an unpaired field. Arity -4 only checks the minimum, so the
        // pairing check is ours. It MUST run before TryGetOrCreate, or a failed call would leave
        // an empty hash behind.
        if (args.Length % 2 != 0)
        {
            return ErrorReply.WrongArity(Name);
        }

        if (!db.TryGetOrCreate<RedisHash>(RedisKey.From(args[1]), out var hash, out var error))
        {
            return error;
        }

        long added = 0;
        for (int i = 2; i < args.Length; i += 2)
        {
            var field = RedisKey.From(args[i]);
            byte[] value = args[i + 1];

            // TryAdd is one lookup for new fields. Existing fields take a second lookup to overwrite.
            if (hash.Fields.TryAdd(field, value))
            {
                added++;
            }
            else
            {
                hash.Fields[field] = value;
            }
        }

        return new IntegerReply(added);
    }
}
