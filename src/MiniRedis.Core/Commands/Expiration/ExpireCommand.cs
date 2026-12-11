using MiniRedis.Core.Parsing;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Expiration;

/// <summary>
/// <c>EXPIRE key seconds</c> and <c>PEXPIRE key milliseconds</c>. O(log n).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Returns 1 if the TTL was set, 0 if the key does not exist.</item>
/// <item>A TTL of 0 or less deletes the key immediately (and returns 1).</item>
/// <item>Calling it again replaces the previous TTL.</item>
/// </list>
/// Not supported: the Redis 7 options <c>NX</c>, <c>XX</c>, <c>GT</c>, <c>LT</c> (they produce an arity error).
/// </remarks>
public sealed class ExpireCommand(string name, TimeUnit unit) : ICommand
{
    public string Name { get; } = name;

    public int Arity => 3;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!IntegerParser.TryParse(args[2], out long amount))
        {
            return ErrorReply.NotInteger;
        }

        if (!Deadline.TryCompute(db.NowUnixMs, amount, unit, out long deadline))
        {
            return ErrorReply.InvalidExpireTime(Name);
        }

        bool applied = db.SetExpiry(RedisKey.From(args[1]), deadline);
        return new IntegerReply(applied ? 1 : 0);
    }
}
