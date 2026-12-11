using MiniRedis.Core.Parsing;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Lists;

/// <summary>
/// <c>LPOP key [count]</c> and <c>RPOP key [count]</c>. O(N) in the number of popped elements.
/// </summary>
/// <remarks>
/// The reply <b>shape</b> depends on whether <c>count</c> was given:
/// <list type="table">
/// <listheader><term>Call</term><description>Reply</description></listheader>
/// <item><term><c>LPOP k</c></term><description>one bulk string, or null (<c>$-1</c>) if the key is missing</description></item>
/// <item><term><c>LPOP k 2</c></term><description>an array of up to 2 elements, or a null array (<c>*-1</c>) if the key is missing</description></item>
/// <item><term><c>LPOP k 0</c></term><description>an empty array (key exists) or a null array (key missing)</description></item>
/// </list>
/// The count is validated <b>before</b> the key lookup, as in Redis, so a bad count is reported even for a missing key.
/// Removing the last element deletes the key (no-empty-collections invariant).
/// </remarks>
public sealed class ListPopCommand(string name, ListEnd end) : ICommand
{
    public string Name { get; } = name;

    public int Arity => -2;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (args.Length > 3)
        {
            return ErrorReply.WrongArity(Name);
        }

        bool hasCount = args.Length == 3;
        long count = 1;
        if (hasCount)
        {
            if (!IntegerParser.TryParse(args[2], out count))
            {
                return ErrorReply.NotInteger;
            }

            if (count < 0)
            {
                return ErrorReply.MustBePositive;
            }
        }

        var key = RedisKey.From(args[1]);
        if (!db.TryGetAs<RedisList>(key, out var list, out var error))
        {
            return error;
        }

        if (list is null)
        {
            return hasCount ? NullArrayReply.Instance : NullReply.Instance;
        }

        Reply reply;
        if (hasCount)
        {
            int toPop = (int)Math.Min(count, list.Items.Count);
            var popped = new List<Reply>(toPop);
            for (int i = 0; i < toPop; i++)
            {
                popped.Add(new BulkStringReply(Pop(list.Items)));
            }

            reply = new ArrayReply(popped);
        }
        else
        {
            reply = new BulkStringReply(Pop(list.Items));
        }

        if (list.Items.Count == 0)
        {
            db.Remove(key);
        }

        return reply;
    }

    private byte[] Pop(Deque<byte[]> items) =>
        end == ListEnd.Head ? items.PopFront() : items.PopBack();
}
