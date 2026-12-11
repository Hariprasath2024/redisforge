using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands;

/// <summary>
/// One Redis command (ADR-007). Implementations are stateless, so one instance serves all clients.
/// </summary>
public interface ICommand
{
    /// <summary>Canonical upper-case name, for example <c>SET</c>. Lookup is case-insensitive.</summary>
    string Name { get; }

    /// <summary>
    /// Redis arity convention. <b>The command name counts as an argument.</b>
    /// A positive value is an exact count: <c>GET key</c> → 2.
    /// A negative value is a minimum count: <c>SET key value [NX|XX]</c> → -3 (at least 3).
    /// </summary>
    int Arity { get; }

    /// <summary>
    /// <c>true</c> if the command can modify the database (Redis's <c>write</c> command flag). The dispatcher counts
    /// successful write commands, so the server knows whether a new snapshot is needed.
    /// </summary>
    /// <remarks>
    /// Deliberately no default value: every command must state it, so a new write command cannot silently be
    /// left out of the change count, which would mean its changes might never be saved.
    /// </remarks>
    bool IsWrite { get; }

    /// <summary>
    /// Runs the command. <paramref name="args"/>[0] is the command name; arity was already checked
    /// by <see cref="CommandDispatcher"/>, so implementations can index safely up to the arity.
    /// </summary>
    /// <remarks>
    /// Client mistakes (bad option, wrong type) are returned as <see cref="ErrorReply"/>, never thrown.
    /// Exceptions are reserved for bugs in our own code.
    /// </remarks>
    Reply Execute(Database db, ReadOnlySpan<byte[]> args);
}
