using MiniRedis.Core;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class StringCommandTests : CommandTestBase
{
    // ---------- GET / SET ----------

    [Fact]
    public void Get_returns_what_set_stored()
    {
        Assert.Equal(Reply.Ok, Run("SET", "name", "alice"));
        Assert.Equal(Bulk("alice"), Run("GET", "name"));
    }

    [Fact]
    public void Get_missing_key_returns_null()
    {
        Assert.Equal(NullReply.Instance, Run("GET", "missing"));
    }

    [Fact]
    public void Set_overwrites_previous_value()
    {
        Run("SET", "k", "v1");
        Run("SET", "k", "v2");

        Assert.Equal(Bulk("v2"), Run("GET", "k"));
    }

    [Fact]
    public void Values_are_binary_safe()
    {
        byte[] binary = [0x00, 0xFF, 0x0D, 0x0A, 0x80]; // NUL, invalid UTF-8, \r\n
        RunBytes([.. "SET"u8], [.. "bin"u8], binary);

        Assert.Equal(new BulkStringReply(binary), Run("GET", "bin"));
    }

    [Fact]
    public void Empty_value_is_allowed()
    {
        Run("SET", "k", "");

        Assert.Equal(Bulk(""), Run("GET", "k"));
    }

    [Fact]
    public void Nx_sets_only_when_key_is_missing()
    {
        Assert.Equal(Reply.Ok, Run("SET", "k", "first", "NX"));
        Assert.Equal(NullReply.Instance, Run("SET", "k", "second", "NX"));
        Assert.Equal(Bulk("first"), Run("GET", "k"));
    }

    [Fact]
    public void Xx_sets_only_when_key_exists()
    {
        Assert.Equal(NullReply.Instance, Run("SET", "k", "v", "XX"));
        Assert.Equal(NullReply.Instance, Run("GET", "k"));

        Run("SET", "k", "v1");
        Assert.Equal(Reply.Ok, Run("SET", "k", "v2", "xx")); // options are case-insensitive
        Assert.Equal(Bulk("v2"), Run("GET", "k"));
    }

    [Theory]
    [InlineData("NX", "XX")]
    [InlineData("BOGUS")]
    [InlineData("NX", "BOGUS")]
    public void Invalid_options_return_syntax_error(params string[] options)
    {
        var reply = Run(["SET", "k", "v", .. options]);

        Assert.Equal(ErrorReply.Syntax, reply);
        Assert.Equal(NullReply.Instance, Run("GET", "k")); // nothing was written
    }

    [Fact]
    public void Get_on_non_string_returns_wrongtype()
    {
        Run("LPUSH", "k", "x");

        Assert.Equal(ErrorReply.WrongType, Run("GET", "k"));
    }

    [Fact]
    public void Set_replaces_a_value_of_any_type()
    {
        Run("LPUSH", "k", "x");

        Assert.Equal(Reply.Ok, Run("SET", "k", "now-a-string"));
        Assert.Equal(Bulk("now-a-string"), Run("GET", "k"));
    }

    // ---------- APPEND ----------

    [Fact]
    public void Append_creates_missing_key_and_returns_length()
    {
        Assert.Equal(Int(5), Run("APPEND", "k", "Hello"));
        Assert.Equal(Bulk("Hello"), Run("GET", "k"));
    }

    [Fact]
    public void Append_extends_existing_string()
    {
        Run("SET", "k", "Hello");

        Assert.Equal(Int(11), Run("APPEND", "k", " World"));
        Assert.Equal(Bulk("Hello World"), Run("GET", "k"));
    }

    [Fact]
    public void Append_empty_value_keeps_string_unchanged()
    {
        Run("SET", "k", "abc");

        Assert.Equal(Int(3), Run("APPEND", "k", ""));
        Assert.Equal(Bulk("abc"), Run("GET", "k"));
    }

    [Fact]
    public void Append_on_non_string_returns_wrongtype()
    {
        Run("SADD", "k", "member");

        Assert.Equal(ErrorReply.WrongType, Run("APPEND", "k", "x"));
    }

    [Fact]
    public void Many_appends_produce_correct_content_with_few_reallocations()
    {
        var capacities = new HashSet<int>();
        for (int i = 0; i < 1_000; i++)
        {
            Run("APPEND", "k", "x");
            Assert.True(Db.TryGet(RedisKey.FromString("k"), out var value));
            capacities.Add(((RedisString)value).Capacity);
        }

        Assert.Equal(Bulk(new string('x', 1_000)), Run("GET", "k"));

        // Doubling means about log2(1000) ≈ 10 distinct buffer sizes, not 1000.
        Assert.True(capacities.Count <= 12, $"Too many reallocations: {capacities.Count}");
    }

    [Fact]
    public void Earlier_get_reply_is_not_changed_by_later_appends()
    {
        // GET hands out a slice of the internal buffer without copying.
        // This proves later appends (with and without reallocation) never overwrite that slice.
        Run("SET", "k", "abc");
        var before = Run("GET", "k");

        Run("APPEND", "k", "def"); // reallocates (initial buffer has no spare room)
        var middle = Run("GET", "k");
        Run("APPEND", "k", "ghi"); // writes into spare capacity, in place

        Assert.Equal(Bulk("abc"), before);
        Assert.Equal(Bulk("abcdef"), middle);
        Assert.Equal(Bulk("abcdefghi"), Run("GET", "k"));
    }
}
