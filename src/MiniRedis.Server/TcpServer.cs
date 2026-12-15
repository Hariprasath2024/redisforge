using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniRedis.Protocol;

namespace MiniRedis.Server;

/// <summary>
/// Accepts TCP clients and runs one <see cref="ClientConnection"/> task per client.
/// </summary>
/// <remarks>
/// <para>
/// One <c>async</c> task per client, <b>not</b> one thread per client. While a connection awaits
/// <c>ReadAsync</c> it holds no thread; the OS signals when bytes arrive. So 10,000 idle clients cost
/// 10,000 small task objects and buffers, not 10,000 threads with 1 MB stacks each.
/// </para>
/// <para>
/// <b>Graceful shutdown</b> (Ctrl+C or <c>docker stop</c>): the host cancels <c>stoppingToken</c>, which stops
/// the accept loop and every connection's pending read; we then wait for all connection tasks to finish.
/// </para>
/// </remarks>
public sealed class TcpServer(
    IOptions<ServerOptions> options,
    ICommandExecutor executor,
    ServerCommands serverCommands,
    ILogger<TcpServer> logger) : BackgroundService
{
    private static readonly byte[] MaxClientsError = "-ERR max number of clients reached\r\n"u8.ToArray();

    private readonly ConcurrentDictionary<long, Task> _connections = new();
    private readonly TaskCompletionSource<IPEndPoint> _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _lastClientId;

    /// <summary>Completes with the actual bound endpoint once listening (useful with port 0 in tests).</summary>
    public Task<IPEndPoint> ListeningEndPoint => _listening.Task;

    /// <summary>Number of currently connected clients.</summary>
    public int ConnectedClients => _connections.Count;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ServerOptions settings = options.Value;
        var limits = new ProtocolLimits
        {
            MaxBulkLength = settings.MaxBulkLength,
            MaxArguments = settings.MaxArguments,
        };
        var listener = new TcpListener(IPAddress.Parse(settings.BindAddress), settings.Port);

        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            _listening.TrySetException(ex); // e.g. port already in use
            throw;
        }

        var endPoint = (IPEndPoint)listener.LocalEndpoint;
        _listening.TrySetResult(endPoint);
        logger.LogInformation("MiniRedis listening on {EndPoint}", endPoint);

        try
        {
            while (true)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(stoppingToken);
                long clientId = Interlocked.Increment(ref _lastClientId);

                if (_connections.Count >= settings.MaxClients)
                {
                    _ = RejectAsync(client);
                    continue;
                }

                // Deliberately NOT awaited: the accept loop must immediately go back to accepting.
                // The task is tracked so shutdown can wait for it, and removed when it finishes.
                Task connectionTask = HandleClientAsync(clientId, client, limits, stoppingToken);
                _connections[clientId] = connectionTask;
                _ = connectionTask.ContinueWith(
                    _ => _connections.TryRemove(clientId, out Task? _),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            listener.Stop();
            logger.LogInformation("Stopped accepting clients; waiting for {Count} connections to close", _connections.Count);
            await Task.WhenAll(_connections.Values);
        }
    }

    private async Task HandleClientAsync(long clientId, TcpClient client, ProtocolLimits limits, CancellationToken stoppingToken)
    {
        using (client)
        {
            client.NoDelay = true; // send small replies immediately instead of waiting to batch them (Nagle)
            logger.LogDebug("Client {ClientId} connected from {RemoteEndPoint}", clientId, client.Client.RemoteEndPoint);

            // Every pending socket read and write registers a callback with its token, under a lock inside the
            // token's source. With one shared token, all connections contend for that one lock. A linked source per
            // connection registers with the shared token once and gives each connection its own, uncontended lock.
            using var connectionStopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var connection = new ClientConnection(clientId, client, executor, serverCommands, limits, logger);
            try
            {
                await connection.RunAsync(connectionStopping.Token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Server shutting down.
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                // The client vanished (reset, network failure). Routine for a server: log quietly.
                logger.LogDebug("Client {ClientId} connection lost: {Message}", clientId, ex.Message);
            }
            catch (Exception ex)
            {
                // Anything else is our bug. It must never take down the accept loop or other clients.
                logger.LogError(ex, "Client {ClientId} failed unexpectedly", clientId);
            }
        }
    }

    private async Task RejectAsync(TcpClient client)
    {
        using (client)
        {
            logger.LogWarning("Rejected client: max clients ({MaxClients}) reached", options.Value.MaxClients);
            try
            {
                await client.GetStream().WriteAsync(MaxClientsError);
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                // The client already left; nothing to do.
            }
        }
    }
}
