using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MiniRedis.Server;

// The Generic Host gives us dependency injection, configuration (appsettings.json, environment variables,
// command-line arguments), logging, and graceful shutdown on Ctrl+C / SIGTERM.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    // Find appsettings.json next to the executable, wherever it is started from.
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Logging.AddSimpleConsole(console =>
{
    console.SingleLine = true;
    console.TimestampFormat = "HH:mm:ss.fff ";
});

builder.Services.AddMiniRedisServer(builder.Configuration);

await builder.Build().RunAsync();
