using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniRedis.Core.Storage;

namespace MiniRedis.Server;

/// <summary>
/// The default executor (ADR-002): one loop is the ONLY code that touches the <see cref="Database"/>.
/// </summary>
/// <remarks>
/// <code>
/// connection tasks ──► Channel&lt;WorkItem&gt; (bounded) ──► this loop, one item at a time ──► Database
///        ▲                                                         │
///        └──────────────── TaskCompletionSource ◄──────────────────┘
/// </code>
/// <para>
/// Many connections enqueue concurrently (multi-writer), but exactly one loop dequeues (single reader).
/// Work items run one after another, so every command is atomic and the database needs no locks.
/// </para>
/// <para>
/// <b>Memory visibility.</b> The loop is <i>logically</i> single-threaded: consecutive items may run on different
/// thread-pool threads, but never at the same time. Is item 2 guaranteed to see item 1's writes, if it runs on
/// another core? Yes: the channel's internal lock and the <c>await</c> machinery both issue full memory barriers,
/// which create a <i>happens-before</i> edge from the end of item 1 to the start of item 2.
/// </para>
/// </remarks>
public sealed class ChannelCommandExecutor : BackgroundService, ICommandExecutor
{
    private readonly Channel<WorkItem> _queue;
    private readonly Database _database;
    private readonly SafeCommandRunner _runner;

    public ChannelCommandExecutor(IOptions<ServerOptions> options, TimeProvider timeProvider, ILogger<ChannelCommandExecutor> logger)
    {
        _database = new Database(timeProvider);
        _runner = new SafeCommandRunner(logger);

        _queue = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(options.Value.CommandQueueCapacity)
        {
            SingleReader = true,                  // lets the channel use a faster internal implementation
            SingleWriter = false,                 // many connections write
            FullMode = BoundedChannelFullMode.Wait, // backpressure: writers wait when the queue is full
        });
    }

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
    public async Task<T> RunAsync<T>(Func<Database, T> work, CancellationToken cancellationToken)
    {
        var item = new WorkItem<T>(work);
        await _queue.Writer.WriteAsync(item, cancellationToken); // waits here while the queue is full

        // No token here, on purpose. Registering with a shared token takes a lock inside CancellationTokenSource,
        // and doing that for every command made all connections fight over it (Phase 8 profile). It is not needed:
        // a queued item always completes soon, because it either runs or is cancelled when the loop stops.
        return await item.Completion.Task;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                item.Run(_database);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            // Nothing new may enter, and nothing already queued may wait forever.
            _queue.Writer.TryComplete();
            while (_queue.Reader.TryRead(out var abandoned))
            {
                abandoned.Cancel();
            }
        }
    }

    private abstract class WorkItem
    {
        public abstract void Run(Database database);

        public abstract void Cancel();
    }

    private sealed class WorkItem<T>(Func<Database, T> work) : WorkItem
    {
        // RunContinuationsAsynchronously matters for throughput. Without it, SetResult would run the awaiting
        // connection's continuation INLINE on the executor thread: serialize the reply, parse that client's next
        // command, start the socket send... until the connection reaches an await that is not finished yet.
        // All of that per-connection work would then be serialized onto the one executor thread. With it, the
        // continuation is queued to the thread pool and the executor moves straight on to the next command.
        // (It is not a correctness issue: a mutation test that removes it still passes every test. But Phase 8
        // measured about 4 times less throughput without it at 50 connections, see BENCHMARKS.md.)
        public TaskCompletionSource<T> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Run(Database database)
        {
            try
            {
                Completion.SetResult(work(database));
            }
            catch (Exception ex)
            {
                Completion.SetException(ex);
            }
        }

        public override void Cancel() => Completion.TrySetCanceled();
    }
}
