using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Lists;

/// <summary>
/// <c>LPUSH key element [element ...]</c> and <c>RPUSH key element [element ...]</c>.
/// Creates the list if missing. Returns the list length after the push. O(1) per element.
/// </summary>
/// <remarks>
/// Elements are pushed one at a time, left to right. So <c>LPUSH k a b c</c> produces
/// <c>c b a</c>: each element lands in front of the previous one. This surprises people, and it is
/// exactly what Redis does.
/// <para>
/// LPUSH and RPUSH differ only in which end they use, so one class serves both (registered twice
/// with different names) instead of two copy-pasted classes.
/// </para>
/// </remarks>
public sealed class ListPushCommand(string name, ListEnd end) : ICommand
{
    public string Name { get; } = name;

    public int Arity => -3;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (!db.TryGetOrCreate<RedisList>(RedisKey.From(args[1]), out var list, out var error))
        {
            return error;
        }

        for (int i = 2; i < args.Length; i++)
        {
            if (end == ListEnd.Head)
            {
                list.Items.PushFront(args[i]);
            }
            else
            {
                list.Items.PushBack(args[i]);
            }
        }

        return new IntegerReply(list.Items.Count);
    }
}
