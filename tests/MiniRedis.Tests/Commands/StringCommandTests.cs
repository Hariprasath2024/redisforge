using MiniRedis.Core;
using MiniRedis.Core.Commands;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Commands;

public sealed class StringCommandTests
{
    // xUnit creates a NEW instance of this class for every test,
    // so each test gets a fresh, empty database: tests cannot affect each other.
    private readonly Database _db = new();
    private readonly CommandDispatcher _dispatcher = new(BuiltInCommands.All);

    private Reply Run(params string[] args) => _dispatcher.Execute(_db, Args(args));

    /// <summary>A value type that is not a string, to test WRONGTYPE before Phase 2 adds real ones.</summary>
    private sealed class OtherTypeObject : RedisObject;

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
        _dispatcher.Execute(_db, [[.. "SET"u8], [.. "bin"u8], binary]);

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
        _db.Set(RedisKey.FromString("k"), new OtherTypeObject());

        Assert.Equal(ErrorReply.WrongType, Run("GET", "k"));
    }

    [Fact]
    public void Set_replaces_a_value_of_any_type()
    {
        _db.Set(RedisKey.FromString("k"), new OtherTypeObject());

        Assert.Equal(Reply.Ok, Run("SET", "k", "now-a-string"));
        Assert.Equal(Bulk("now-a-string"), Run("GET", "k"));
    }
}
