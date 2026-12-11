using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Connection;

/// <summary>
/// <c>PING [message]</c>: <c>PONG</c> as a simple string, or the message echoed back as a bulk string.
/// Clients and health checks use it to test that the server is alive. O(1).
/// </summary>
public sealed class PingCommand : ICommand
{
    private static readonly SimpleStringReply Pong = new("PONG");

    public string Name => "PING";

    public int Arity => -1;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args) => args.Length switch
    {
        1 => Pong,
        2 => new BulkStringReply(args[1]),
        _ => ErrorReply.WrongArity(Name),
    };
}
