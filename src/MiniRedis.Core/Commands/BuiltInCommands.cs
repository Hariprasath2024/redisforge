using MiniRedis.Core.Commands.Connection;
using MiniRedis.Core.Commands.Expiration;
using MiniRedis.Core.Commands.Hashes;
using MiniRedis.Core.Commands.Keys;
using MiniRedis.Core.Commands.Lists;
using MiniRedis.Core.Commands.Sets;
using MiniRedis.Core.Commands.Strings;

namespace MiniRedis.Core.Commands;

/// <summary>
/// The one place where commands are registered (ADR-007). Adding a command = one class + one line here.
/// </summary>
public static class BuiltInCommands
{
    public static IReadOnlyList<ICommand> All { get; } =
    [
        // Connection (QUIT is handled by the server: Core knows nothing about connections)
        new PingCommand(),
        new EchoCommand(),
        new CommandCommand(),

        // Strings
        new GetCommand(),
        new SetCommand(),
        new AppendCommand(),
        IncrementCommand.Incr,
        IncrementCommand.Decr,
        IncrementCommand.IncrBy,
        IncrementCommand.DecrBy,

        // Lists
        new ListPushCommand("LPUSH", ListEnd.Head),
        new ListPushCommand("RPUSH", ListEnd.Tail),
        new ListPopCommand("LPOP", ListEnd.Head),
        new ListPopCommand("RPOP", ListEnd.Tail),
        new LRangeCommand(),
        new LLenCommand(),

        // Sets
        new SAddCommand(),
        new SRemCommand(),
        new SMembersCommand(),
        new SIsMemberCommand(),

        // Hashes
        new HSetCommand(),
        new HGetCommand(),
        new HDelCommand(),
        new HGetAllCommand(),

        // Generic key commands
        new DelCommand(),
        new ExistsCommand(),
        new KeysCommand(),
        new TypeCommand(),
        new DbSizeCommand(),
        new FlushDbCommand(),

        // Expiration
        new ExpireCommand("EXPIRE", TimeUnit.Seconds),
        new ExpireCommand("PEXPIRE", TimeUnit.Milliseconds),
        new TtlCommand("TTL", TimeUnit.Seconds),
        new TtlCommand("PTTL", TimeUnit.Milliseconds),
        new PersistCommand(),
    ];
}
