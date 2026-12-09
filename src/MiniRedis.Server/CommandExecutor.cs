using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniRedis.Core.Commands;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Server;

/// <summary>
/// The single command executor (ADR-002): the ONLY code that touches the <see cref="Database"/>.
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
/// The loop is <i>logically</i> single-threaded: consecutive items may run on different thread-pool
/// threads, but never at the same time, and the channel's synchronization makes each item's writes
/// visible to the next.
/// </para>
/// </remarks>
public sealed class CommandExecutor : BackgroundService
{
    private static readonly ErrorReply InternalError = new("ERR internal error");

    private readonly Channel<WorkItem> _queue;
    private readonly Database _database;
    private readonly CommandDispatcher _dispatcher;
    private readonly ILogger<CommandExecutor> _logger;

    public CommandExecutor(IOptions<ServerOptions> options, TimeProvider timeProvider, ILogger<CommandExecutor> logger)
    {
        _logger = logger;
        _database = new Database(timeProvider);
        _dispatcher = new CommandDispatcher(BuiltInCommands.All);

        _queue = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(options.Value.CommandQueueCapacity)
        {
            SingleReader = true,                  // lets the channel use a faster internal implementation
            SingleWriter = false,                 // many connections write
            FullMode = BoundedChannelFullMode.Wait, // backpressure: writers wait when the queue is full
        });
    }

    /// <summary>Queues a client command and waits for its reply.</summary>
    /// <remarks>
    /// Once queued, a command runs even if the client disconnects meanwhile (Redis behaves the same):
    /// cancellation stops the <i>waiting</i>, not the work.
    /// </remarks>
    public async Task<Reply> ExecuteCommandAsync(byte[][] arguments, CancellationToken cancellationToken)
    {
        try
        {
            return await RunAsync(db => _dispatcher.Execute(db, arguments), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ChannelClosedException)
        {
            // A bug in a command must cost one error reply, not the connection or the server.
            _logger.LogError(ex, "Command {Command} failed", Encoding.UTF8.GetString(arguments[0]));
            return InternalError;
        }
    }

    /// <summary>
    /// Runs arbitrary work on the executor: used for client commands, the expiry cycle, and in tests to
    /// inspect the database safely.
    /// </summary>
    public async Task<T> RunAsync<T>(Func<Database, T> work, CancellationToken cancellationToken)
    {
        var item = new WorkItem<T>(work);
        await _queue.Writer.WriteAsync(item, cancellationToken);
        return await item.Completion.Task.WaitAsync(cancellationToken);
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
        // RunContinuationsAsynchronously is essential. Without it, SetResult would run the awaiting
        // connection's continuation (serialize the reply, write to its socket...) INLINE on the executor,
        // so one slow client would stall every other client. With it, the continuation is queued to the
        // thread pool and the executor moves straight on to the next command.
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
