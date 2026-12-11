using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace MiniRedis.Server;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the whole server. Used by <c>Program.cs</c> and by integration tests, so tests run exactly
    /// the same wiring as production.
    /// </summary>
    public static IServiceCollection AddMiniRedisServer(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ServerOptions>()
            .Bind(configuration.GetSection(ServerOptions.SectionName))
            .Validate(o => o.Port is >= 0 and <= 65535, "Port must be between 0 and 65535.")
            .Validate(o => System.Net.IPAddress.TryParse(o.BindAddress, out _), "BindAddress must be an IP address.")
            .Validate(o => o.MaxClients > 0, "MaxClients must be positive.")
            .Validate(o => o.CommandQueueCapacity > 0, "CommandQueueCapacity must be positive.")
            .Validate(o => Enum.IsDefined(o.ExecutionMode), "ExecutionMode must be Channel or Lock.")
            .Validate(o => o.MaxBulkLength > 0, "MaxBulkLength must be positive.")
            .Validate(o => o.MaxArguments > 0, "MaxArguments must be positive.")
            .Validate(o => o.ExpiryCycleIntervalMs > 0, "ExpiryCycleIntervalMs must be positive.")
            .Validate(o => o.ExpiryCycleBudget > 0, "ExpiryCycleBudget must be positive.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.DataDirectory), "DataDirectory must be set.")
            .Validate(
                o => !string.IsNullOrWhiteSpace(o.SnapshotFileName) && o.SnapshotFileName == Path.GetFileName(o.SnapshotFileName),
                "SnapshotFileName must be a plain file name; put the folder in DataDirectory.")
            .Validate(o => o.SnapshotIntervalSeconds >= 0, "SnapshotIntervalSeconds must be 0 (off) or positive.")
            .Validate(o => o.SnapshotMinChanges > 0, "SnapshotMinChanges must be positive.")
            .ValidateOnStart(); // fail fast at startup, not on the first client

        services.AddSingleton(TimeProvider.System);

        // Registration order = start order; the host stops services in REVERSE order:
        //   start: executor → snapshot (loads the file) → TCP server (accepts clients) → expiry timer
        //   stop:  expiry timer → TCP server (closes clients) → snapshot (final save) → executor
        // So clients can only connect after the data is loaded, and the final save sees every write while the
        // executor is still running to serialize it.
        // The executor is chosen from configuration when it is first resolved (ADR-014).
        services.AddSingleton<ICommandExecutor>(sp =>
            sp.GetRequiredService<IOptions<ServerOptions>>().Value.ExecutionMode == ExecutionMode.Lock
                ? ActivatorUtilities.CreateInstance<LockCommandExecutor>(sp)
                : ActivatorUtilities.CreateInstance<ChannelCommandExecutor>(sp));

        // The channel executor's loop must be started and stopped by the host; the lock executor has no loop.
        // (Registered as a plain IHostedService because AddHostedService refuses the interface type itself.)
        services.AddSingleton<IHostedService>(sp =>
            sp.GetRequiredService<ICommandExecutor>() as IHostedService ?? NoBackgroundWork.Instance);

        services.AddSingleton<SnapshotService>();
        services.AddHostedService(sp => sp.GetRequiredService<SnapshotService>());
        services.AddSingleton<ServerCommands>();

        services.AddSingleton<TcpServer>();
        services.AddHostedService(sp => sp.GetRequiredService<TcpServer>());

        services.AddHostedService<ExpiryCycleService>();

        return services;
    }

    private sealed class NoBackgroundWork : IHostedService
    {
        public static NoBackgroundWork Instance { get; } = new();

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
