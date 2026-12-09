using MiniRedis.Core.Replies;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class ListCommandTests : CommandTestBase
{
    private string[] All(string key) => Strings(Run("LRANGE", key, "0", "-1"));

    // ---------- LPUSH / RPUSH ----------

    [Fact]
    public void Lpush_inserts_each_element_at_the_head_so_order_reverses()
    {
        Assert.Equal(Int(3), Run("LPUSH", "k", "a", "b", "c"));
        Assert.Equal(new[] { "c", "b", "a" }, All("k"));
    }

    [Fact]
    public void Rpush_appends_in_order()
    {
        Assert.Equal(Int(3), Run("RPUSH", "k", "a", "b", "c"));
        Assert.Equal(new[] { "a", "b", "c" }, All("k"));
    }

    [Fact]
    public void Push_returns_the_new_length_across_calls()
    {
        Run("RPUSH", "k", "a");
        Assert.Equal(Int(2), Run("LPUSH", "k", "z"));
        Assert.Equal(Int(4), Run("RPUSH", "k", "b", "c"));
        Assert.Equal(new[] { "z", "a", "b", "c" }, All("k"));
    }

    // ---------- LPOP / RPOP ----------

    [Fact]
    public void Pop_without_count_returns_one_element_from_the_right_end()
    {
        Run("RPUSH", "k", "a", "b", "c");

        Assert.Equal(Bulk("a"), Run("LPOP", "k"));
        Assert.Equal(Bulk("c"), Run("RPOP", "k"));
        Assert.Equal(new[] { "b" }, All("k"));
    }

    [Fact]
    public void Pop_on_missing_key_returns_null_or_null_array()
    {
        Assert.Equal(NullReply.Instance, Run("LPOP", "missing"));
        Assert.Equal(NullArrayReply.Instance, Run("RPOP", "missing", "2"));
    }

    [Fact]
    public void Pop_with_count_returns_elements_in_pop_order_and_clamps()
    {
        Run("RPUSH", "k", "a", "b", "c", "d");

        Assert.Equal(new[] { "a", "b" }, Strings(Run("LPOP", "k", "2")));
        Assert.Equal(new[] { "d", "c" }, Strings(Run("RPOP", "k", "100")));
        Assert.Equal(Int(0), Run("EXISTS", "k"));
    }

    [Fact]
    public void Pop_with_count_zero_returns_empty_array_and_keeps_the_list()
    {
        Run("RPUSH", "k", "a");

        Assert.Equal(ArrayReply.Empty, Run("LPOP", "k", "0"));
        Assert.Equal(Int(1), Run("LLEN", "k"));
    }

    [Fact]
    public void Pop_validates_count()
    {
        Assert.Equal(ErrorReply.MustBePositive, Run("LPOP", "k", "-1"));
        Assert.Equal(ErrorReply.NotInteger, Run("LPOP", "k", "abc"));
        Assert.Equal(ErrorReply.WrongArity("LPOP"), Run("LPOP", "k", "1", "extra"));
    }

    [Fact]
    public void Popping_the_last_element_deletes_the_key()
    {
        Run("RPUSH", "k", "only");
        Run("LPOP", "k");

        Assert.Equal(Int(0), Run("EXISTS", "k"));
        Assert.Equal(new SimpleStringReply("none"), Run("TYPE", "k"));
    }

    // ---------- LRANGE ----------

    [Theory]
    [InlineData("0", "-1", "a,b,c,d,e")]   // everything
    [InlineData("1", "2", "b,c")]           // both ends inclusive
    [InlineData("-2", "-1", "d,e")]         // negative = from the end
    [InlineData("-1", "-1", "e")]
    [InlineData("-100", "1", "a,b")]        // start clamped to 0
    [InlineData("3", "100", "d,e")]         // stop clamped to last
    [InlineData("2", "1", "")]              // start after stop
    [InlineData("5", "10", "")]             // start after the end
    [InlineData("0", "-100", "")]           // stop before the start
    public void Lrange_handles_negative_and_out_of_range_indexes(string start, string stop, string expected)
    {
        Run("RPUSH", "k", "a", "b", "c", "d", "e");

        Assert.Equal(expected, string.Join(",", Strings(Run("LRANGE", "k", start, stop))));
    }

    [Fact]
    public void Lrange_on_missing_key_returns_empty_array()
    {
        Assert.Equal(ArrayReply.Empty, Run("LRANGE", "missing", "0", "-1"));
    }

    [Theory]
    [InlineData("x", "1")]
    [InlineData("0", "1.5")]
    [InlineData("05", "1")] // strict parsing: leading zero is not an integer in Redis
    public void Lrange_rejects_non_integer_indexes(string start, string stop)
    {
        Run("RPUSH", "k", "a");

        Assert.Equal(ErrorReply.NotInteger, Run("LRANGE", "k", start, stop));
    }

    // ---------- LLEN ----------

    [Fact]
    public void Llen_returns_length_or_zero()
    {
        Assert.Equal(Int(0), Run("LLEN", "k"));

        Run("RPUSH", "k", "a", "b");
        Assert.Equal(Int(2), Run("LLEN", "k"));
    }

    // ---------- types ----------

    [Theory]
    [InlineData("LPUSH", "k", "x")]
    [InlineData("RPUSH", "k", "x")]
    [InlineData("LPOP", "k")]
    [InlineData("RPOP", "k", "1")]
    [InlineData("LRANGE", "k", "0", "-1")]
    [InlineData("LLEN", "k")]
    public void List_commands_on_a_string_return_wrongtype(params string[] command)
    {
        Run("SET", "k", "v");

        Assert.Equal(ErrorReply.WrongType, Run(command));
        Assert.Equal(Bulk("v"), Run("GET", "k")); // untouched
    }

    [Fact]
    public void Elements_are_binary_safe()
    {
        byte[] element = [0x00, 0xFF, 0x0D, 0x0A];
        RunBytes([.. "RPUSH"u8], [.. "k"u8], element);

        Assert.Equal(new BulkStringReply(element), Run("LPOP", "k"));
    }
}
