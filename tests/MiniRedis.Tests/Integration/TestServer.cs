using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MiniRedis.Server;

namespace MiniRedis.Tests.Integration;

/// <summary>
/// Runs the real server in-process, with exactly the production wiring (<see cref="ServiceCollectionExtensions.AddMiniRedisServer"/>),
/// on port 0 so the OS picks a free port: tests never collide with each other or with a real Redis on 6379.
/// </summary>
internal sealed class TestServer : IAsyncDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(10);

    private readonly IHost _host;

    private TestServer(IHost host, IPEndPoint endPoint)
    {
        _host = host;
        EndPoint = endPoint;
    }

    public IPEndPoint EndPoint { get; }

    public ICommandExecutor Executor => _host.Services.GetRequiredService<ICommandExecutor>();

    public static async Task<TestServer> StartAsync(Action<ServerOptions>? configure = null)
    {
        // DisableDefaults: no appsettings.json, no console logging noise in test output.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddMiniRedisServer(builder.Configuration);
        builder.Services.Configure<ServerOptions>(options =>
        {
            options.Port = 0;
            options.ExpiryCycleIntervalMs = 20; // fast background expiry so tests finish quickly
            configure?.Invoke(options);
        });

        IHost host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        IPEndPoint endPoint = await host.Services.GetRequiredService<TcpServer>()
            .ListeningEndPoint.WaitAsync(StartupTimeout, TestContext.Current.CancellationToken);

        return new TestServer(host, endPoint);
    }

    public Task<TestClient> ConnectAsync() => TestClient.ConnectAsync(EndPoint);

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync(CancellationToken.None);
        _host.Dispose();
    }
}
