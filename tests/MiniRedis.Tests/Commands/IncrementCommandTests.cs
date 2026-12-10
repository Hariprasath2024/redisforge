using MiniRedis.Core.Replies;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class IncrementCommandTests : CommandTestBase
{
    private static readonly ErrorReply Overflow = new("ERR increment or decrement would overflow");

    [Fact]
    public void Incr_on_missing_key_starts_from_zero()
    {
        Assert.Equal(Int(1), Run("INCR", "counter"));
        Assert.Equal(Int(2), Run("INCR", "counter"));
        Assert.Equal(Bulk("2"), Run("GET", "counter"));
    }

    [Fact]
    public void Decr_goes_below_zero()
    {
        Assert.Equal(Int(-1), Run("DECR", "counter"));
        Assert.Equal(Bulk("-1"), Run("GET", "counter"));
    }

    [Fact]
    public void IncrBy_and_DecrBy_add_the_given_amount()
    {
        Run("SET", "counter", "10");

        Assert.Equal(Int(15), Run("INCRBY", "counter", "5"));
        Assert.Equal(Int(12), Run("DECRBY", "counter", "3"));
        Assert.Equal(Int(17), Run("DECRBY", "counter", "-5"));
        Assert.Equal(Int(7), Run("INCRBY", "counter", "-10"));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData(" 5")]
    [InlineData("05")]
    [InlineData("+5")]
    [InlineData("")]
    [InlineData("99999999999999999999")] // does not fit in 64 bits
    public void Stored_value_must_be_a_strict_integer(string stored)
    {
        Run("SET", "k", stored);

        Assert.Equal(ErrorReply.NotInteger, Run("INCR", "k"));
        Assert.Equal(Bulk(stored), Run("GET", "k")); // unchanged
    }

    [Theory]
    [InlineData("INCRBY", "x")]
    [InlineData("DECRBY", "1.5")]
    [InlineData("INCRBY", "")]
    public void Amount_must_be_a_strict_integer(string command, string amount)
    {
        Assert.Equal(ErrorReply.NotInteger, Run(command, "k", amount));
        Assert.Equal(NullReply.Instance, Run("GET", "k")); // the failed command created nothing
    }

    [Fact]
    public void Overflow_is_an_error_and_leaves_the_value_unchanged()
    {
        Run("SET", "max", long.MaxValue.ToString());
        Run("SET", "min", long.MinValue.ToString());

        Assert.Equal(Overflow, Run("INCR", "max"));
        Assert.Equal(Overflow, Run("DECR", "min"));
        Assert.Equal(Overflow, Run("INCRBY", "max", "1"));
        Assert.Equal(Overflow, Run("INCRBY", "min", "-1"));
        Assert.Equal(Overflow, Run("DECRBY", "min", "1"));

        Assert.Equal(Bulk(long.MaxValue.ToString()), Run("GET", "max"));
        Assert.Equal(Bulk(long.MinValue.ToString()), Run("GET", "min"));
    }

    [Fact]
    public void Reaching_the_exact_limits_is_allowed()
    {
        Run("SET", "k", (long.MaxValue - 1).ToString());
        Assert.Equal(Int(long.MaxValue), Run("INCR", "k"));

        Run("SET", "k", "0");
        Assert.Equal(Int(long.MinValue), Run("INCRBY", "k", long.MinValue.ToString()));
    }

    [Fact]
    public void DecrBy_the_minimum_long_is_rejected_because_it_cannot_be_negated()
    {
        Assert.Equal(new ErrorReply("ERR decrement would overflow"), Run("DECRBY", "k", long.MinValue.ToString()));
    }

    [Fact]
    public void Wrong_type_is_rejected()
    {
        Run("RPUSH", "list", "a");

        Assert.Equal(ErrorReply.WrongType, Run("INCR", "list"));
    }

    [Fact]
    public void Ttl_is_kept()
    {
        Run("SET", "k", "1", "EX", "100");

        Run("INCR", "k");

        Assert.Equal(Int(100), Run("TTL", "k"));
    }

    [Fact]
    public void A_reply_taken_before_incr_is_not_changed_by_it()
    {
        // GET hands out the stored bytes without copying. The connection serializes that reply later, possibly
        // after the next command ran. So INCR must store a NEW string, never overwrite the old bytes in place.
        Run("SET", "k", "9");
        var before = (BulkStringReply)Run("GET", "k");

        Run("INCR", "k");

        Assert.Equal(Bulk("9"), before);
        Assert.Equal(Bulk("10"), Run("GET", "k"));
    }

    [Theory]
    [InlineData("INCR")]
    [InlineData("DECR")]
    [InlineData("INCRBY", "k")]
    [InlineData("DECRBY", "k", "1", "2")]
    public void Wrong_arity_is_rejected(params string[] args)
    {
        Assert.Equal(ErrorReply.WrongArity(args[0]), Run(args));
    }
}
