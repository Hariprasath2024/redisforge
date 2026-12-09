using MiniRedis.Core.Commands;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class KeyCommandTests
{
    private readonly Database _db = new();
    private readonly CommandDispatcher _dispatcher = new(BuiltInCommands.All);

    private Reply Run(params string[] args) => _dispatcher.Execute(_db, Args(args));

    [Fact]
    public void Del_returns_number_of_keys_removed()
    {
        Run("SET", "a", "1");
        Run("SET", "b", "2");

        Assert.Equal(new IntegerReply(2), Run("DEL", "a", "b", "missing"));
        Assert.Equal(NullReply.Instance, Run("GET", "a"));
    }

    [Fact]
    public void Del_counts_a_repeated_key_once()
    {
        Run("SET", "a", "1");

        Assert.Equal(new IntegerReply(1), Run("DEL", "a", "a"));
    }

    [Fact]
    public void Exists_counts_repeated_keys_every_time()
    {
        Run("SET", "a", "1");

        Assert.Equal(new IntegerReply(2), Run("EXISTS", "a", "a"));
        Assert.Equal(new IntegerReply(1), Run("EXISTS", "a", "missing"));
        Assert.Equal(new IntegerReply(0), Run("EXISTS", "missing"));
    }

    [Fact]
    public void Keys_returns_matching_keys()
    {
        Run("SET", "user:1", "a");
        Run("SET", "user:2", "b");
        Run("SET", "order:1", "c");

        Assert.Equal(["user:1", "user:2"], SortedStrings(Run("KEYS", "user:*")));
        Assert.Equal(["order:1", "user:1"], SortedStrings(Run("KEYS", "*:1")));
        Assert.Equal(["order:1", "user:1", "user:2"], SortedStrings(Run("KEYS", "*")));
    }

    [Fact]
    public void Keys_with_no_match_returns_empty_array()
    {
        Run("SET", "a", "1");

        Assert.Empty(SortedStrings(Run("KEYS", "zzz*")));
        Assert.Empty(SortedStrings(new CommandDispatcher(BuiltInCommands.All).Execute(new Database(), Args("KEYS", "*"))));
    }
}
