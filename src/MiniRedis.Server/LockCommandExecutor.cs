using Microsoft.Extensions.Logging;
using MiniRedis.Core.Storage;

namespace MiniRedis.Server;

/// <summary>
/// The comparison executor (ADR-014, option B of ADR-002): there is no queue and no executor loop. Each caller
/// runs its own work on its own thread, inside one global lock.
/// </summary>
/// <remarks>
/// <code>
/// connection task 1 ──► lock (_gate) { dispatch } ──► reply
/// connection task 2 ──► waits for _gate ... then runs
/// expiry cycle      ──► waits for _gate ... then runs
/// </code>
/// <para><b>Why it is still correct.</b> The lock lets one thread in at a time (mutual exclusion), so commands
/// never overlap, exactly as with the channel. Entering and leaving a lock are full memory barriers, so each
/// command sees the previous command's writes, even when it ran on another core.</para>
/// <para><b>What it trades.</b></para>
/// <list type="bullet">
/// <item><b>Gains:</b> no hand-off. The command runs immediately on the connection's thread, with no queue item, no
/// <see cref="TaskCompletionSource{T}"/> and no second thread-pool hop for the reply.</item>
/// <item><b>Costs:</b> under contention, waiting threads <i>block</i>. A blocked thread-pool thread cannot run
/// anything else, so with many busy clients the pool must inject more threads (slowly), which is the classic
/// thread-pool starvation risk. A <see cref="Lock"/> is also not fair: a thread that just released it can
/// grab it again before older waiters (the channel is first-in, first-out).</item>
/// <item><b>Why not <c>await</c> inside?</b> C# forbids <c>await</c> in a <c>lock</c> block: the continuation may
/// resume on another thread, which would then "release" a lock it never took. Our commands are synchronous, so
/// it does not matter here. Async code that needs mutual exclusion uses <see cref="SemaphoreSlim.WaitAsync()"/>,
/// which waits without blocking a thread.</item>
/// </list>
/// </remarks>
public sealed class LockCommandExecutor(TimeProvider timeProvider, ILogger<LockCommandExecutor> logger) : ICommandExecutor
{
    // System.Threading.Lock (.NET 9+): a dedicated lock type. `lock` on it compiles to Lock.EnterScope(), which is
    // slightly faster than locking on a plain object (Monitor) and makes the intent explicit.
    private readonly Lock _gate = new();
    private readonly Database _database = new(timeProvider);
    private readonly SafeCommandRunner _runner = new(logger);

    /// <inheritdoc/>
    public Task ExecuteBatchAsync(CommandBatch batch, CancellationToken cancellationToken) =>
        RunAsync(
            db =>
            {
                batch.Run(arguments => _runner.Execute(db, arguments));
                return true;
            },
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Synchronous under the hood: the returned task is already complete.</remarks>
    public Task<T> RunAsync<T>(Func<Database, T> work, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        try
        {
            lock (_gate)
            {
                return Task.FromResult(work(_database));
            }
        }
        catch (Exception ex)
        {
            return Task.FromException<T>(ex);
        }
    }
}
