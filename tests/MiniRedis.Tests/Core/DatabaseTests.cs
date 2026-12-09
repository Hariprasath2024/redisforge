using MiniRedis.Core;
using MiniRedis.Core.Storage;

namespace MiniRedis.Tests.Core;

public sealed class DatabaseTests
{
    private readonly Database _db = new();

    [Fact]
    public void Set_then_get_returns_the_same_object()
    {
        var value = new RedisString([1, 2, 3]);
        _db.Set(RedisKey.FromString("k"), value);

        Assert.True(_db.TryGet(RedisKey.FromString("k"), out var found));
        Assert.Same(value, found);
    }

    [Fact]
    public void Set_overwrites_existing_key_without_growing()
    {
        _db.Set(RedisKey.FromString("k"), new RedisString([1]));
        _db.Set(RedisKey.FromString("k"), new RedisString([2]));

        Assert.Equal(1, _db.Count);
    }

    [Fact]
    public void Remove_reports_whether_the_key_existed()
    {
        _db.Set(RedisKey.FromString("k"), new RedisString([1]));

        Assert.True(_db.Remove(RedisKey.FromString("k")));
        Assert.False(_db.Remove(RedisKey.FromString("k")));
        Assert.Equal(0, _db.Count);
    }

    [Fact]
    public void Missing_key_is_not_found()
    {
        Assert.False(_db.TryGet(RedisKey.FromString("nope"), out _));
        Assert.False(_db.ContainsKey(RedisKey.FromString("nope")));
    }
}
