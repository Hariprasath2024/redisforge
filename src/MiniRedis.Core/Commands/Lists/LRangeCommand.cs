using MiniRedis.Core.Parsing;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Lists;

/// <summary>
/// <c>LRANGE key start stop</c>: elements from <c>start</c> to <c>stop</c>, <b>both inclusive</b>.
/// O(S + N): S = offset of start (O(1) here thanks to the ring buffer), N = elements returned.
/// </summary>
/// <remarks>
/// Index rules (identical to Redis):
/// <list type="bullet">
/// <item>Negative indexes count from the end: <c>-1</c> is the last element, so <c>0 -1</c> means "all".</item>
/// <item>Out-of-range indexes are <b>clamped</b>, never an error: <c>LRANGE k 0 1000</c> on 3 elements returns 3.</item>
/// <item>If start is after stop, or after the end, the result is empty.</item>
/// </list>
/// </remarks>
public sealed class LRangeCommand : ICommand
{
    public string Name => "LRANGE";

    public int Arity => 4;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!IntegerParser.TryParse(args[2], out long start) || !IntegerParser.TryParse(args[3], out long stop))
        {
            return ErrorReply.NotInteger;
        }

        if (!db.TryGetAs<RedisList>(RedisKey.From(args[1]), out var list, out var error))
        {
            return error;
        }

        if (list is null)
        {
            return ArrayReply.Empty;
        }

        long length = list.Items.Count;

        // 1. Convert negative indexes to positive ones.
        if (start < 0)
        {
            start += length;
        }

        if (stop < 0)
        {
            stop += length;
        }

        // 2. Clamp, then check for an empty range.
        if (start < 0)
        {
            start = 0;
        }

        if (start > stop || start >= length)
        {
            return ArrayReply.Empty;
        }

        if (stop >= length)
        {
            stop = length - 1;
        }

        // 3. Now 0 <= start <= stop < length, so the casts to int are safe.
        var items = new List<Reply>((int)(stop - start + 1));
        for (int i = (int)start; i <= (int)stop; i++)
        {
            items.Add(new BulkStringReply(list.Items[i]));
        }

        return new ArrayReply(items);
    }
}
