using MiniRedis.Core.Replies;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class KeyCommandTests : CommandTestBase
{
    [Fact]
    public void Del_returns_number_of_keys_removed()
    {
        Run("SET", "a", "1");
        Run("SET", "b", "2");

        Assert.Equal(Int(2), Run("DEL", "a", "b", "missing"));
        Assert.Equal(NullReply.Instance, Run("GET", "a"));
    }

    [Fact]
    public void Del_counts_a_repeated_key_once()
    {
        Run("SET", "a", "1");

        Assert.Equal(Int(1), Run("DEL", "a", "a"));
    }

    [Fact]
    public void Del_removes_keys_of_any_type()
    {
        Run("RPUSH", "list", "x");
        Run("SADD", "set", "x");
        Run("HSET", "hash", "f", "v");

        Assert.Equal(Int(3), Run("DEL", "list", "set", "hash"));
        Assert.Empty(Strings(Run("KEYS", "*")));
    }

    [Fact]
    public void Exists_counts_repeated_keys_every_time()
    {
        Run("SET", "a", "1");

        Assert.Equal(Int(2), Run("EXISTS", "a", "a"));
        Assert.Equal(Int(1), Run("EXISTS", "a", "missing"));
        Assert.Equal(Int(0), Run("EXISTS", "missing"));
    }

    [Fact]
    public void Keys_returns_matching_keys()
    {
        Run("SET", "user:1", "a");
        Run("SET", "user:2", "b");
        Run("SET", "order:1", "c");

        Assert.Equal(new[] { "user:1", "user:2" }, SortedStrings(Run("KEYS", "user:*")));
        Assert.Equal(new[] { "order:1", "user:1" }, SortedStrings(Run("KEYS", "*:1")));
        Assert.Equal(new[] { "order:1", "user:1", "user:2" }, SortedStrings(Run("KEYS", "*")));
    }

    [Fact]
    public void Keys_with_no_match_returns_empty_array()
    {
        Assert.Empty(Strings(Run("KEYS", "*")));

        Run("SET", "a", "1");
        Assert.Empty(Strings(Run("KEYS", "zzz*")));
    }

    [Fact]
    public void Type_reports_the_value_type()
    {
        Run("SET", "s", "v");
        Run("RPUSH", "l", "v");
        Run("SADD", "st", "v");
        Run("HSET", "h", "f", "v");

        Assert.Equal(new SimpleStringReply("string"), Run("TYPE", "s"));
        Assert.Equal(new SimpleStringReply("list"), Run("TYPE", "l"));
        Assert.Equal(new SimpleStringReply("set"), Run("TYPE", "st"));
        Assert.Equal(new SimpleStringReply("hash"), Run("TYPE", "h"));
        Assert.Equal(new SimpleStringReply("none"), Run("TYPE", "missing"));
    }
}
