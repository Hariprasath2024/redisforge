using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Connection;

/// <summary><c>ECHO message</c>: returns the message as a bulk string. O(1).</summary>
public sealed class EchoCommand : ICommand
{
    public string Name => "ECHO";

    public int Arity => 2;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args) => new BulkStringReply(args[1]);
}
