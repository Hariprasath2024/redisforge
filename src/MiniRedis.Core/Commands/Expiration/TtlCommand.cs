using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Expiration;

/// <summary>
/// <c>TTL key</c> (seconds) and <c>PTTL key</c> (milliseconds): time left before the key expires. O(1).
/// </summary>
/// <remarks>
/// Special values: <c>-2</c> = key does not exist, <c>-1</c> = key exists but has no TTL.
/// <c>TTL</c> rounds to the <b>nearest</b> second (98.5 s → 99), as Redis does.
/// </remarks>
public sealed class TtlCommand(string name, TimeUnit unit) : ICommand
{
    private static readonly IntegerReply KeyMissing = new(-2);
    private static readonly IntegerReply NoExpiry = new(-1);

    public string Name { get; } = name;

    public int Arity => 2;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        var key = RedisKey.From(args[1]);

        if (!db.ContainsKey(key))
        {
            return KeyMissing;
        }

        if (db.GetExpiry(key) is not { } deadline)
        {
            return NoExpiry;
        }

        long remainingMs = Math.Max(0, deadline - db.NowUnixMs);
        return new IntegerReply(unit == TimeUnit.Seconds ? (remainingMs + 500) / 1000 : remainingMs);
    }
}
