using MiniRedis.Core.Commands;
using MiniRedis.Core.Replies;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class DatabaseCommandTests : CommandTestBase
{
    [Fact]
    public void DbSize_counts_keys_of_every_type()
    {
        Assert.Equal(Int(0), Run("DBSIZE"));

        Run("SET", "s", "v");
        Run("RPUSH", "l", "a");
        Run("SADD", "set", "m");

        Assert.Equal(Int(3), Run("DBSIZE"));
    }

    [Theory]
    [InlineData]
    [InlineData("ASYNC")]
    [InlineData("sync")]
    public void FlushDb_removes_every_key_and_ttl(params string[] options)
    {
        Run("SET", "a", "1", "EX", "100");
        Run("HSET", "h", "f", "v");

        Assert.Equal(Reply.Ok, Run(["FLUSHDB", .. options]));

        Assert.Equal(Int(0), Run("DBSIZE"));
        Assert.Equal(0, Db.ExpiryQueueSize);
    }

    [Theory]
    [InlineData("NOW")]
    [InlineData("ASYNC", "SYNC")]
    public void FlushDb_rejects_unknown_options(params string[] options)
    {
        Run("SET", "a", "1");

        Assert.Equal(ErrorReply.Syntax, Run(["FLUSHDB", .. options]));
        Assert.Equal(Int(1), Run("DBSIZE")); // nothing was deleted
    }

    [Fact]
    public void Successful_write_commands_are_counted_as_changes()
    {
        Run("SET", "k", "v");
        Run("RPUSH", "l", "a", "b");
        Run("EXPIRE", "k", "100");

        Assert.Equal(3, Db.ChangeCount);
    }

    [Fact]
    public void Reads_and_failed_writes_are_not_counted()
    {
        Run("SET", "k", "v");
        long afterSet = Db.ChangeCount;

        Run("GET", "k");
        Run("KEYS", "*");
        Run("LPUSH", "k", "x");        // WRONGTYPE
        Run("SET", "k", "v", "BOGUS"); // syntax error
        Run("INCR", "k");              // not an integer
        Run("NOSUCHCOMMAND");

        Assert.Equal(afterSet, Db.ChangeCount);
    }

    [Theory]
    [InlineData("SET")]
    [InlineData("APPEND")]
    [InlineData("INCR")]
    [InlineData("LPUSH")]
    [InlineData("RPOP")]
    [InlineData("SADD")]
    [InlineData("HDEL")]
    [InlineData("DEL")]
    [InlineData("EXPIRE")]
    [InlineData("PERSIST")]
    [InlineData("FLUSHDB")]
    public void Commands_that_modify_data_are_flagged_as_writes(string name)
    {
        Assert.True(BuiltInCommands.All.Single(c => c.Name == name).IsWrite);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("LRANGE")]
    [InlineData("SMEMBERS")]
    [InlineData("HGETALL")]
    [InlineData("EXISTS")]
    [InlineData("TTL")]
    [InlineData("DBSIZE")]
    [InlineData("PING")]
    public void Read_only_commands_are_not_flagged_as_writes(string name)
    {
        Assert.False(BuiltInCommands.All.Single(c => c.Name == name).IsWrite);
    }
}
