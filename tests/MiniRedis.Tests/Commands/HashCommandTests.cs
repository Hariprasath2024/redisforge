using MiniRedis.Core.Replies;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class HashCommandTests : CommandTestBase
{
    /// <summary>Turns HGETALL's flat [f1, v1, f2, v2] into a dictionary.</summary>
    private Dictionary<string, string> GetAll(string key)
    {
        string[] flat = Strings(Run("HGETALL", key));
        Assert.True(flat.Length % 2 == 0, "HGETALL must return field/value pairs");

        return flat.Chunk(2).ToDictionary(pair => pair[0], pair => pair[1]);
    }

    [Fact]
    public void Hset_returns_only_newly_created_fields()
    {
        Assert.Equal(Int(2), Run("HSET", "user:1", "name", "alice", "age", "30"));
        Assert.Equal(Int(1), Run("HSET", "user:1", "name", "bob", "city", "paris")); // name overwritten, city new

        Assert.Equal(Bulk("bob"), Run("HGET", "user:1", "name"));
    }

    [Fact]
    public void Hset_with_unpaired_field_is_rejected_and_creates_nothing()
    {
        Assert.Equal(ErrorReply.WrongArity("HSET"), Run("HSET", "k", "f1", "v1", "f2"));
        Assert.Equal(Int(0), Run("EXISTS", "k")); // no empty hash left behind
    }

    [Fact]
    public void Hget_missing_key_or_field_returns_null()
    {
        Run("HSET", "k", "f", "v");

        Assert.Equal(NullReply.Instance, Run("HGET", "k", "other"));
        Assert.Equal(NullReply.Instance, Run("HGET", "missing", "f"));
    }

    [Fact]
    public void Hgetall_returns_all_pairs()
    {
        Run("HSET", "k", "a", "1", "b", "2");

        var all = GetAll("k");

        Assert.Equal(2, all.Count);
        Assert.Equal("1", all["a"]);
        Assert.Equal("2", all["b"]);
    }

    [Fact]
    public void Hgetall_on_missing_key_returns_empty_array()
    {
        Assert.Equal(ArrayReply.Empty, Run("HGETALL", "missing"));
    }

    [Fact]
    public void Hdel_returns_number_removed_and_deletes_empty_hash()
    {
        Run("HSET", "k", "a", "1", "b", "2");

        Assert.Equal(Int(1), Run("HDEL", "k", "a", "zzz"));
        Assert.Equal(Int(1), Run("HDEL", "k", "b"));
        Assert.Equal(Int(0), Run("EXISTS", "k"));
        Assert.Equal(Int(0), Run("HDEL", "missing", "a"));
    }

    [Theory]
    [InlineData("HSET", "k", "f", "v")]
    [InlineData("HGET", "k", "f")]
    [InlineData("HDEL", "k", "f")]
    [InlineData("HGETALL", "k")]
    public void Hash_commands_on_a_set_return_wrongtype(params string[] command)
    {
        Run("SADD", "k", "v");

        Assert.Equal(ErrorReply.WrongType, Run(command));
    }
}
