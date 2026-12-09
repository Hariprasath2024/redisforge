using MiniRedis.Core.Commands;
using MiniRedis.Core.Commands.Strings;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class CommandDispatcherTests
{
    private readonly Database _db = new();
    private readonly CommandDispatcher _dispatcher = new(BuiltInCommands.All);

    private Reply Run(params string[] args) => _dispatcher.Execute(_db, Args(args));

    [Theory]
    [InlineData("SET")]
    [InlineData("set")]
    [InlineData("SeT")]
    public void Command_names_are_case_insensitive(string name)
    {
        Assert.Equal(Reply.Ok, Run(name, "k", "v"));
    }

    [Fact]
    public void Unknown_command_returns_redis_style_error()
    {
        var reply = Run("FOO", "a", "b");

        Assert.Equal(new ErrorReply("ERR unknown command 'FOO', with args beginning with: 'a' 'b' "), reply);
    }

    [Fact]
    public void Unknown_command_error_does_not_echo_huge_arguments()
    {
        var reply = Assert.IsType<ErrorReply>(Run("FOO", new string('x', 10_000)));

        Assert.True(reply.Message.Length < 400, $"Error message too long: {reply.Message.Length}");
    }

    [Theory]
    [InlineData("GET")]                // GET needs exactly 2
    [InlineData("GET", "a", "b")]
    [InlineData("SET", "k")]           // SET needs at least 3
    [InlineData("DEL")]                // DEL needs at least 2
    [InlineData("KEYS")]
    public void Wrong_argument_count_returns_arity_error(params string[] args)
    {
        var expected = new ErrorReply($"ERR wrong number of arguments for '{args[0].ToLowerInvariant()}' command");

        Assert.Equal(expected, Run(args));
    }

    [Fact]
    public void Empty_command_is_a_programming_error()
    {
        Assert.Throws<ArgumentException>(() => _dispatcher.Execute(_db, []));
    }

    [Fact]
    public void Registering_the_same_command_twice_throws()
    {
        Assert.Throws<ArgumentException>(() => new CommandDispatcher([new GetCommand(), new GetCommand()]));
    }
}
