using System.Text;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands;

/// <summary>
/// Finds the command by name, validates its arity, and executes it.
/// </summary>
/// <remarks>
/// This is the single entry point from the outside world (TCP server, tests) into Core.
/// Validation that is common to all commands lives here, so individual commands stay small.
/// </remarks>
public sealed class CommandDispatcher
{
    /// <summary>Redis caps how much of an unknown command it echoes back. We do the same.</summary>
    private const int MaxEchoedLength = 128;

    private readonly Dictionary<string, ICommand> _commands = new(StringComparer.OrdinalIgnoreCase);

    public CommandDispatcher(IEnumerable<ICommand> commands)
    {
        foreach (var command in commands)
        {
            if (!_commands.TryAdd(command.Name, command))
            {
                throw new ArgumentException($"Command '{command.Name}' is registered twice.", nameof(commands));
            }
        }
    }

    /// <param name="db">The database to run against.</param>
    /// <param name="args">Command name followed by its arguments. Must not be empty.</param>
    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        // An empty command is a bug in the caller (the protocol layer skips empty requests),
        // not a client mistake, so it is an exception rather than an error reply.
        if (args.IsEmpty)
        {
            throw new ArgumentException("A command needs at least a name.", nameof(args));
        }

        // Command names are ASCII. Decoding allocates a small string per command: fine for now.
        // Phase 8 can remove this with Dictionary's span-based alternate lookup.
        string name = Encoding.UTF8.GetString(args[0]);

        if (!_commands.TryGetValue(name, out var command))
        {
            return UnknownCommand(args);
        }

        if (!HasValidArity(command.Arity, args.Length))
        {
            return ErrorReply.WrongArity(command.Name);
        }

        Reply reply = command.Execute(db, args);

        // Approximation of Redis's dirty counter: a successful write command counts as one change, even if it
        // happened to change nothing (SET NX on an existing key). Over-counting only means an extra snapshot;
        // under-counting could mean lost data, so we err on the safe side.
        if (command.IsWrite && reply is not ErrorReply)
        {
            db.RecordChange();
        }

        return reply;
    }

    private static bool HasValidArity(int arity, int argCount) =>
        arity >= 0 ? argCount == arity : argCount >= -arity;

    /// <summary>
    /// Mirrors Redis: <c>ERR unknown command 'foo', with args beginning with: 'a' 'b' </c>.
    /// Output is capped so a huge argument cannot produce a huge error message.
    /// </summary>
    private static ErrorReply UnknownCommand(ReadOnlySpan<byte[]> args)
    {
        var argsText = new StringBuilder();
        for (int i = 1; i < args.Length && argsText.Length < MaxEchoedLength; i++)
        {
            argsText.Append('\'')
                    .Append(Truncate(args[i], MaxEchoedLength - argsText.Length))
                    .Append("' ");
        }

        return new ErrorReply(
            $"ERR unknown command '{Truncate(args[0], MaxEchoedLength)}', with args beginning with: {argsText}");
    }

    private static string Truncate(byte[] bytes, int maxBytes) =>
        Encoding.UTF8.GetString(bytes.AsSpan(0, Math.Min(bytes.Length, maxBytes)));
}
