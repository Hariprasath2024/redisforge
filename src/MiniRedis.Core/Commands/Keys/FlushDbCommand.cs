using System.Text;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Keys;

/// <summary><c>FLUSHDB [ASYNC|SYNC]</c>: deletes every key. O(n).</summary>
/// <remarks>
/// Redis 4+ can free the memory in a background thread (<c>ASYNC</c>). MiniRedis accepts both options for
/// client compatibility and always clears synchronously: the .NET garbage collector frees the old objects
/// later anyway, so there is no slow "free" step to move off the executor.
/// </remarks>
public sealed class FlushDbCommand : ICommand
{
    public string Name => "FLUSHDB";

    public int Arity => -1;

    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (args.Length > 2)
        {
            return ErrorReply.Syntax;
        }

        if (args.Length == 2 && !Ascii.EqualsIgnoreCase(args[1], "ASYNC"u8) && !Ascii.EqualsIgnoreCase(args[1], "SYNC"u8))
        {
            return ErrorReply.Syntax;
        }

        db.Clear();
        return Reply.Ok;
    }
}
