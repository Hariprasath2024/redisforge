using System.Globalization;
using MiniRedis.Core.Parsing;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Strings;

/// <summary>
/// <c>INCR key</c>, <c>DECR key</c>, <c>INCRBY key n</c> and <c>DECRBY key n</c>: add to the integer stored in a
/// string and return the new value. O(1).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this command exists in Phase 6.</b> It is a <i>read-modify-write</i>: read the number, add, write it back.
/// Done by a client as <c>GET</c> then <c>SET</c>, two clients can both read 5 and both write 6, and one increment
/// is lost. Done as one command, the three steps run inside one executor turn (or one lock), so no other
/// command can run between them. That is what "atomic" means here.
/// </para>
/// <list type="bullet">
/// <item>A missing key counts as 0, so <c>INCR</c> on a new key returns 1.</item>
/// <item>The stored string must be a strict 64-bit integer (<see cref="IntegerParser"/>), otherwise
/// <c>ERR value is not an integer or out of range</c>.</item>
/// <item>Overflow is an error, never a wrap-around: <c>ERR increment or decrement would overflow</c>.</item>
/// <item>The key keeps its TTL, as in Redis.</item>
/// </list>
/// </remarks>
public sealed class IncrementCommand : ICommand
{
    private static readonly ErrorReply Overflow = new("ERR increment or decrement would overflow");
    private static readonly ErrorReply DecrementOverflow = new("ERR decrement would overflow");

    private readonly bool _negate;
    private readonly bool _hasAmount;

    private IncrementCommand(string name, bool negate, bool hasAmount)
    {
        Name = name;
        _negate = negate;
        _hasAmount = hasAmount;
    }

    public static IncrementCommand Incr { get; } = new("INCR", negate: false, hasAmount: false);

    public static IncrementCommand Decr { get; } = new("DECR", negate: true, hasAmount: false);

    public static IncrementCommand IncrBy { get; } = new("INCRBY", negate: false, hasAmount: true);

    public static IncrementCommand DecrBy { get; } = new("DECRBY", negate: true, hasAmount: true);

    public string Name { get; }

    public int Arity => _hasAmount ? 3 : 2;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        long delta = 1;
        if (_hasAmount && !IntegerParser.TryParse(args[2], out delta))
        {
            return ErrorReply.NotInteger;
        }

        if (_negate)
        {
            // -long.MinValue does not fit in a long (the range is -2^63 .. 2^63-1), so it cannot be negated.
            if (delta == long.MinValue)
            {
                return DecrementOverflow;
            }

            delta = -delta;
        }

        var key = RedisKey.From(args[1]);
        if (!db.TryGetAs<RedisString>(key, out var str, out var error))
        {
            return error;
        }

        long current = 0;
        if (str is not null && !IntegerParser.TryParse(str.Value.Span, out current))
        {
            return ErrorReply.NotInteger;
        }

        // Check BEFORE adding: in C# long addition silently wraps (unless `checked`), and exceptions are for bugs.
        if ((delta > 0 && current > long.MaxValue - delta) ||
            (delta < 0 && current < long.MinValue - delta))
        {
            return Overflow;
        }

        long result = current + delta;

        // A NEW string object, not an in-place edit. A GET reply may still hold a slice of the old bytes
        // (RedisString hands out its buffer without copying), and the connection serializes that reply AFTER
        // the executor has moved on to the next command. Overwriting the bytes in place would corrupt it.
        db.Set(key, new RedisString(Format(result)), keepTtl: true);
        return new IntegerReply(result);
    }

    private static byte[] Format(long value)
    {
        // InvariantCulture: some cultures use a different minus sign, and the stored text must be
        // exactly what IntegerParser accepts.
        Span<byte> buffer = stackalloc byte[20]; // "-9223372036854775808" is the longest
        value.TryFormat(buffer, out int written, provider: CultureInfo.InvariantCulture);
        return buffer[..written].ToArray();
    }
}
