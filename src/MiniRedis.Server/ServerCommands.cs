using System.Text;
using MiniRedis.Core.Replies;

namespace MiniRedis.Server;

/// <summary>
/// Commands that need the server rather than the database: <c>SAVE</c>, <c>BGSAVE</c>, <c>LASTSAVE</c> (ADR-012).
/// </summary>
/// <remarks>
/// Core commands are synchronous and do no I/O, by design. These commands do file I/O and must <c>await</c> it,
/// so they cannot live in Core. <see cref="ClientConnection"/> asks this class first and sends everything else to
/// the executor. <c>QUIT</c> stays in <see cref="ClientConnection"/> because it closes that connection.
/// </remarks>
public sealed class ServerCommands(SnapshotService snapshots)
{
    private static readonly ErrorReply SaveInProgress = new("ERR Background save already in progress");
    private static readonly ErrorReply SaveFailed = new("ERR snapshot failed, see the server log for details");
    private static readonly SimpleStringReply BackgroundSaveStarted = new("Background saving started");

    /// <summary>
    /// Whether this is a server command. The connection must know BEFORE running it, because commands it batched
    /// earlier have to run first: in the pipeline <c>SET k v</c>, <c>SAVE</c>, the snapshot must contain k.
    /// </summary>
    public static bool Handles(ReadOnlySpan<byte> name) =>
        Ascii.EqualsIgnoreCase(name, "SAVE"u8)
        || Ascii.EqualsIgnoreCase(name, "BGSAVE"u8)
        || Ascii.EqualsIgnoreCase(name, "LASTSAVE"u8);

    /// <summary>Executes a server command. Only call it if <see cref="Handles"/> returned <c>true</c>.</summary>
    public async ValueTask<Reply> ExecuteAsync(byte[][] arguments, CancellationToken cancellationToken)
    {
        ReadOnlySpan<byte> name = arguments[0];

        if (Ascii.EqualsIgnoreCase(name, "SAVE"u8))
        {
            if (arguments.Length != 1)
            {
                return ErrorReply.WrongArity("SAVE");
            }

            return await snapshots.SaveAsync(cancellationToken) switch
            {
                SaveStatus.Saved => Reply.Ok,
                SaveStatus.AlreadyInProgress => SaveInProgress,
                _ => SaveFailed,
            };
        }

        if (Ascii.EqualsIgnoreCase(name, "BGSAVE"u8))
        {
            // BGSAVE [SCHEDULE]. In Redis, SCHEDULE only matters while another background process (an AOF rewrite)
            // is running. MiniRedis has none, so it starts the save at once either way. redis-py sends it by default.
            if (arguments.Length > 2 || (arguments.Length == 2 && !Ascii.EqualsIgnoreCase(arguments[1], "SCHEDULE"u8)))
            {
                return ErrorReply.Syntax;
            }

            return snapshots.TryStartBackgroundSave() ? BackgroundSaveStarted : SaveInProgress;
        }

        if (Ascii.EqualsIgnoreCase(name, "LASTSAVE"u8))
        {
            return arguments.Length == 1
                ? new IntegerReply(snapshots.LastSaveUnixSeconds)
                : ErrorReply.WrongArity("LASTSAVE");
        }

        throw new ArgumentException("Not a server command.", nameof(arguments));
    }
}
