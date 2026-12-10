using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MiniRedis.Server;

/// <summary>
/// Runs the active expiry cycle (DATABASE_INTERNALS.md §3.3) on a fixed interval.
/// </summary>
/// <remarks>
/// The timer never touches the database itself. It hands the cycle to the executor (posted to the queue, or run
/// under the global lock), so cleanup runs between client commands, never concurrently with one (ADR-002).
/// </remarks>
public sealed class ExpiryCycleService(
    ICommandExecutor executor,
    IOptions<ServerOptions> options,
    TimeProvider timeProvider,
    ILogger<ExpiryCycleService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ServerOptions settings = options.Value;
        int budget = settings.ExpiryCycleBudget;

        // PeriodicTimer: async ticks, no overlapping callbacks (unlike System.Threading.Timer), and the
        // TimeProvider overload lets tests control time.
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(settings.ExpiryCycleIntervalMs), timeProvider);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                int removed = await executor.RunAsync(db => db.RemoveExpiredKeys(budget), stoppingToken);
                if (removed > 0)
                {
                    logger.LogDebug("Active expiry removed {Count} keys", removed);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}
