using MiniRedis.Core.Commands.Keys;
using MiniRedis.Core.Commands.Strings;

namespace MiniRedis.Core.Commands;

/// <summary>
/// The one place where commands are registered (ADR-007). Adding a command = one class + one line here.
/// </summary>
public static class BuiltInCommands
{
    public static IReadOnlyList<ICommand> All { get; } =
    [
        // Strings
        new GetCommand(),
        new SetCommand(),

        // Generic key commands
        new DelCommand(),
        new ExistsCommand(),
        new KeysCommand(),
    ];
}
