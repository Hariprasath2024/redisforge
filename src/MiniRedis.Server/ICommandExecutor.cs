using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Server;

/// <summary>
/// The only way into the <see cref="Database"/>. An implementation must guarantee that work items never overlap:
/// each one sees the database as the previous one left it, and nothing else runs while it runs.
/// </summary>
/// <remarks>
/// Two implementations (ADR-002, ADR-014), selected by <see cref="ServerOptions.ExecutionMode"/>:
/// <list type="table">
/// <item><term><see cref="ChannelCommandExecutor"/></term><description>The default: one loop drains a queue.</description></item>
/// <item><term><see cref="LockCommandExecutor"/></term><description>For comparison: the caller runs its own work inside one global lock.</description></item>
/// </list>
/// Both are correct; they differ in performance and fairness, which Phase 8 measures.
/// </remarks>
public interface ICommandExecutor
{
    /// <summary>Executes a client command and returns its reply. A command that throws yields an error reply.</summary>
    Task<Reply> ExecuteCommandAsync(byte[][] arguments, CancellationToken cancellationToken);

    /// <summary>
    /// Runs arbitrary work with exclusive access to the database: used for client commands, the expiry cycle,
    /// and in tests to inspect the database safely.
    /// </summary>
    Task<T> RunAsync<T>(Func<Database, T> work, CancellationToken cancellationToken);
}
