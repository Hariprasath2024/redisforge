using System.Text;
using Microsoft.Extensions.Logging;
using MiniRedis.Core.Commands;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Server;

/// <summary>Runs one client command, turning a bug (an exception) into an error reply. Shared by both executors.</summary>
internal sealed class SafeCommandRunner(ILogger logger)
{
    private static readonly ErrorReply InternalError = new("ERR internal error");

    private readonly CommandDispatcher _dispatcher = new(BuiltInCommands.All);

    public Reply Execute(Database database, byte[][] arguments)
    {
        try
        {
            return _dispatcher.Execute(database, arguments);
        }
        catch (Exception ex)
        {
            // A bug in a command must cost one error reply, not the connection or the server.
            logger.LogError(ex, "Command {Command} failed", Encoding.UTF8.GetString(arguments[0]));
            return InternalError;
        }
    }
}
