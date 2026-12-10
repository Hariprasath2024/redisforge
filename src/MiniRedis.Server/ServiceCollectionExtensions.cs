using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
            .Validate(o => o.MaxBulkLength > 0, "MaxBulkLength must be positive.")
            .Validate(o => o.MaxArguments > 0, "MaxArguments must be positive.")
            .Validate(o => o.ExpiryCycleIntervalMs > 0, "ExpiryCycleIntervalMs must be positive.")
            .Validate(o => o.ExpiryCycleBudget > 0, "ExpiryCycleBudget must be positive.")
            .ValidateOnStart(); // fail fast at startup, not on the first client

        services.AddSingleton(TimeProvider.System);

        // Registration order = start order; the host stops services in REVERSE order. So on shutdown the
        // expiry timer stops first, then the TCP server (closing clients), and the executor stops last,
        // after nothing can enqueue work any more.
        services.AddSingleton<CommandExecutor>();
        services.AddHostedService(sp => sp.GetRequiredService<CommandExecutor>());

        services.AddSingleton<TcpServer>();
        services.AddHostedService(sp => sp.GetRequiredService<TcpServer>());

        services.AddHostedService<ExpiryCycleService>();

        return services;
    }
}
