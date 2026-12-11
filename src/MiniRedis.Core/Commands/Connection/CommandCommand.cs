using System.Text;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Connection;

/// <summary>
/// A minimal <c>COMMAND</c>: just enough for clients that introspect the server when they connect.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>COMMAND COUNT</c>: the number of commands MiniRedis implements.</item>
/// <item><c>COMMAND DOCS [name ...]</c>: an empty result. <c>redis-cli</c> 7+ sends this when it starts, to show
/// typing hints. An empty answer means "no hints", which is honest: we publish no documentation.</item>
/// <item>Anything else, including bare <c>COMMAND</c> (the full command table with key specs), is not
/// supported and returns an error. Faking that table could mislead cluster-aware clients.</item>
/// </list>
/// </remarks>
public sealed class CommandCommand : ICommand
{
    public string Name => "COMMAND";

    public int Arity => -1;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        if (args.Length == 1)
        {
            return new ErrorReply("ERR COMMAND without a subcommand is not supported by MiniRedis");
        }

        ReadOnlySpan<byte> subcommand = args[1];

        if (Ascii.EqualsIgnoreCase(subcommand, "COUNT"u8))
        {
            return args.Length == 2
                ? new IntegerReply(BuiltInCommands.All.Count)
                : ErrorReply.WrongArity("COMMAND|COUNT");
        }

        if (Ascii.EqualsIgnoreCase(subcommand, "DOCS"u8))
        {
            return ArrayReply.Empty;
        }

        return new ErrorReply($"ERR unknown subcommand '{Encoding.UTF8.GetString(subcommand)}'. Try COMMAND HELP.");
    }
}
