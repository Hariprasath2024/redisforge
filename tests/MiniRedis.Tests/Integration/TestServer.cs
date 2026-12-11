using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MiniRedis.Server;

namespace MiniRedis.Tests.Integration;

/// <summary>
/// Runs the real server in-process, with exactly the production wiring (<see cref="ServiceCollectionExtensions.AddMiniRedisServer"/>),
/// on port 0 so the OS picks a free port: tests never collide with each other or with a real Redis on 6379.
/// </summary>
/// <remarks>
/// Persistence is quiet by default: each server gets its own empty temporary data folder (deleted on dispose),
/// no periodic snapshots and no save on shutdown. Persistence tests switch these on and pass their own folder,
/// so that a second server can find the first one's snapshot.
/// </remarks>
internal sealed class TestServer : IAsyncDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(10);

    private readonly IHost _host;
    private readonly string? _ownedDataDirectory;

    private TestServer(IHost host, IPEndPoint endPoint, string? ownedDataDirectory)
    {
        _host = host;
        EndPoint = endPoint;
        _ownedDataDirectory = ownedDataDirectory;
    }

    public IPEndPoint EndPoint { get; }

    public ICommandExecutor Executor => _host.Services.GetRequiredService<ICommandExecutor>();

    public SnapshotService Snapshots => _host.Services.GetRequiredService<SnapshotService>();

    public static async Task<TestServer> StartAsync(Action<ServerOptions>? configure = null)
    {
        string defaultDataDirectory = NewTempDirectory();

        // DisableDefaults: no appsettings.json, no console logging noise in test output.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddMiniRedisServer(builder.Configuration);
        builder.Services.Configure<ServerOptions>(options =>
        {
            options.Port = 0;
            options.ExpiryCycleIntervalMs = 20; // fast background expiry so tests finish quickly
            options.DataDirectory = defaultDataDirectory;
            options.SnapshotIntervalSeconds = 0;
            options.SaveOnShutdown = false;
            configure?.Invoke(options);
        });

        IHost host = builder.Build();
        bool ownsDirectory = host.Services.GetRequiredService<IOptions<ServerOptions>>().Value.DataDirectory == defaultDataDirectory;

        try
        {
            await host.StartAsync(TestContext.Current.CancellationToken);

            IPEndPoint endPoint = await host.Services.GetRequiredService<TcpServer>()
                .ListeningEndPoint.WaitAsync(StartupTimeout, TestContext.Current.CancellationToken);

            return new TestServer(host, endPoint, ownsDirectory ? defaultDataDirectory : null);
        }
        catch
        {
            host.Dispose();
            DeleteDirectory(defaultDataDirectory);
            throw;
        }
    }

    /// <summary>A unique folder under the system temp directory. Not created: the server creates it on first save.</summary>
    public static string NewTempDirectory() =>
        Path.Combine(Path.GetTempPath(), "miniredis-tests", Guid.NewGuid().ToString("N"));

    public static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    public Task<TestClient> ConnectAsync() => TestClient.ConnectAsync(EndPoint);

    public Task<RespClient> ConnectRespAsync() => RespClient.ConnectAsync(EndPoint);

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();

        if (_ownedDataDirectory is not null)
        {
            DeleteDirectory(_ownedDataDirectory);
        }
    }
}
