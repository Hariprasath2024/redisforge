using Microsoft.Extensions.Time.Testing;
using MiniRedis.Core;
using MiniRedis.Core.Storage;

namespace MiniRedis.Tests.Core;

/// <summary>Tests the active expiry cycle and heap maintenance directly on <see cref="Database"/>.</summary>
public sealed class DatabaseExpiryTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly Database _db;

    public DatabaseExpiryTests()
    {
        _db = new Database(_time);
    }

    private static RedisKey Key(int i) => RedisKey.FromString($"key:{i}");

    /// <summary>Creates keys 0..count-1, each expiring <paramref name="ttlMs"/> from now.</summary>
    private void AddExpiringKeys(int count, long ttlMs)
    {
        for (int i = 0; i < count; i++)
        {
            _db.Set(Key(i), new RedisString([1]));
            _db.SetExpiry(Key(i), _db.NowUnixMs + ttlMs);
        }
    }

    [Fact]
    public void Lazy_expiry_alone_does_not_reclaim_memory()
    {
        AddExpiringKeys(10, ttlMs: 1_000);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Nobody read the keys, so they are still stored (invisible, but using memory).
        Assert.Equal(10, _db.Count);
        Assert.Empty(_db.Keys);
    }

    [Fact]
    public void Active_cycle_reclaims_expired_keys_nobody_reads()
    {
        AddExpiringKeys(10, ttlMs: 1_000);
        _time.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(10, _db.RemoveExpiredKeys(maxEntries: 100));
        Assert.Equal(0, _db.Count);
        Assert.Equal(0, _db.ExpiryQueueSize);
    }

    [Fact]
    public void Active_cycle_only_removes_keys_that_are_due()
    {
        _db.Set(Key(1), new RedisString([1]));
        _db.Set(Key(2), new RedisString([1]));
        _db.Set(Key(3), new RedisString([1])); // no TTL
        _db.SetExpiry(Key(1), _db.NowUnixMs + 1_000);
        _db.SetExpiry(Key(2), _db.NowUnixMs + 5_000);

        _time.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(1, _db.RemoveExpiredKeys(maxEntries: 100));
        Assert.False(_db.ContainsKey(Key(1)));
        Assert.True(_db.ContainsKey(Key(2)));
        Assert.True(_db.ContainsKey(Key(3)));
    }

    [Fact]
    public void Active_cycle_respects_its_work_budget()
    {
        AddExpiringKeys(100, ttlMs: 1_000);
        _time.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(30, _db.RemoveExpiredKeys(maxEntries: 30));
        Assert.Equal(70, _db.Count);

        Assert.Equal(70, _db.RemoveExpiredKeys(maxEntries: 1_000));
        Assert.Equal(0, _db.Count);
    }

    [Fact]
    public void Repeatedly_extending_a_ttl_does_not_grow_the_heap_without_bound()
    {
        // A client refreshing a session TTL on every request adds one heap entry per call.
        _db.Set(Key(0), new RedisString([1]));
        for (int i = 0; i < 10_000; i++)
        {
            _db.SetExpiry(Key(0), _db.NowUnixMs + 60_000 + i);
        }

        // Compaction keeps stale entries at most about equal to the threshold, not 10,000.
        Assert.True(_db.ExpiryQueueSize <= 1_025, $"Heap grew to {_db.ExpiryQueueSize}");
    }

    [Fact]
    public void Deleted_keys_stale_entries_are_compacted_by_the_cycle()
    {
        // Far-future TTLs: without compaction these entries would sit in the heap for a year.
        AddExpiringKeys(5_000, ttlMs: (long)TimeSpan.FromDays(365).TotalMilliseconds);
        for (int i = 0; i < 5_000; i++)
        {
            _db.Remove(Key(i));
        }

        Assert.Equal(5_000, _db.ExpiryQueueSize); // all stale, none due

        _db.RemoveExpiredKeys(maxEntries: 100);

        Assert.Equal(0, _db.ExpiryQueueSize);
    }

    [Fact]
    public void Deadline_in_the_past_deletes_immediately()
    {
        _db.Set(Key(1), new RedisString([1]));

        Assert.True(_db.SetExpiry(Key(1), _db.NowUnixMs));
        Assert.False(_db.ContainsKey(Key(1)));
    }

    [Fact]
    public void SetExpiry_on_missing_key_returns_false()
    {
        Assert.False(_db.SetExpiry(Key(1), _db.NowUnixMs + 1_000));
        Assert.Equal(0, _db.ExpiryQueueSize);
    }
}
