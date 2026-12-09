using MiniRedis.Core.Replies;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class SetCommandTests : CommandTestBase
{
    [Fact]
    public void Sadd_returns_number_of_new_members()
    {
        Assert.Equal(Int(2), Run("SADD", "k", "a", "b", "a")); // duplicate within one call counts once
        Assert.Equal(Int(1), Run("SADD", "k", "b", "c"));      // "b" already present
        Assert.Equal(new[] { "a", "b", "c" }, SortedStrings(Run("SMEMBERS", "k")));
    }

    [Fact]
    public void Members_are_case_sensitive_bytes()
    {
        Assert.Equal(Int(2), Run("SADD", "k", "a", "A"));
    }

    [Fact]
    public void Smembers_on_missing_key_returns_empty_array()
    {
        Assert.Equal(ArrayReply.Empty, Run("SMEMBERS", "missing"));
    }

    [Fact]
    public void Sismember_reports_membership()
    {
        Run("SADD", "k", "a");

        Assert.Equal(Int(1), Run("SISMEMBER", "k", "a"));
        Assert.Equal(Int(0), Run("SISMEMBER", "k", "b"));
        Assert.Equal(Int(0), Run("SISMEMBER", "missing", "a"));
    }

    [Fact]
    public void Srem_returns_number_removed()
    {
        Run("SADD", "k", "a", "b", "c");

        Assert.Equal(Int(2), Run("SREM", "k", "a", "b", "zzz"));
        Assert.Equal(new[] { "c" }, SortedStrings(Run("SMEMBERS", "k")));
        Assert.Equal(Int(0), Run("SREM", "missing", "a"));
    }

    [Fact]
    public void Removing_the_last_member_deletes_the_key()
    {
        Run("SADD", "k", "a");
        Run("SREM", "k", "a");

        Assert.Equal(Int(0), Run("EXISTS", "k"));
    }

    [Theory]
    [InlineData("SADD", "k", "x")]
    [InlineData("SREM", "k", "x")]
    [InlineData("SMEMBERS", "k")]
    [InlineData("SISMEMBER", "k", "x")]
    public void Set_commands_on_a_list_return_wrongtype(params string[] command)
    {
        Run("RPUSH", "k", "v");

        Assert.Equal(ErrorReply.WrongType, Run(command));
    }
}
