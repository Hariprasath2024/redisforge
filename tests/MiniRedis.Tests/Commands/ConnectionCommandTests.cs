using MiniRedis.Core.Replies;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class ConnectionCommandTests : CommandTestBase
{
    [Fact]
    public void Ping_returns_pong() => Assert.Equal(new SimpleStringReply("PONG"), Run("PING"));

    [Fact]
    public void Ping_with_message_echoes_it_as_bulk() => Assert.Equal(Bulk("hi"), Run("PING", "hi"));

    [Fact]
    public void Ping_with_two_arguments_is_an_arity_error() =>
        Assert.Equal(ErrorReply.WrongArity("PING"), Run("PING", "a", "b"));

    [Fact]
    public void Echo_returns_the_message() => Assert.Equal(Bulk("hello"), Run("ECHO", "hello"));

    [Fact]
    public void Command_count_reports_the_number_of_commands() =>
        Assert.Equal(Int(MiniRedis.Core.Commands.BuiltInCommands.All.Count), Run("COMMAND", "COUNT"));

    [Fact]
    public void Command_docs_returns_an_empty_result() =>
        Assert.Equal(ArrayReply.Empty, Run("COMMAND", "DOCS", "get"));

    [Fact]
    public void Unsupported_command_subcommands_return_errors()
    {
        Assert.IsType<ErrorReply>(Run("COMMAND"));
        Assert.Equal(
            new ErrorReply("ERR unknown subcommand 'INFO'. Try COMMAND HELP."),
            Run("COMMAND", "INFO", "get"));
    }
}
