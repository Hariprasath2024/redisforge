using System.Diagnostics.CodeAnalysis;

namespace MiniRedis.Core.Storage;

/// <summary>
/// The keyspace: every key, its value, and its optional expiry deadline.
/// </summary>
/// <remarks>
/// <para>
/// <b>NOT thread-safe, on purpose.</b> The server guarantees that only one command (or one expiry cycle)
/// touches it at a time: the single executor loop, or the global lock in the comparison mode (ADR-002, ADR-014).
/// So plain collections are correct and faster than concurrent ones. It also means expiry can never
/// race with a command: the active cycle runs <i>between</i> commands, never during one.
/// </para>
/// <para><b>Expiry design</b> (ADR-006, DATABASE_INTERNALS.md §3):</para>
/// <list type="bullet">
/// <item><c>_expires</c>: key → absolute deadline in Unix milliseconds. Only keys with a TTL are in it.</item>
/// <item><b>Lazy expiry:</b> every read path checks the deadline first, so an expired key is never visible.</item>
/// <item><b>Active expiry:</b> <see cref="RemoveExpiredKeys"/> pops the min-heap <c>_expiryQueue</c> to reclaim
/// memory held by expired keys that nobody reads.</item>
/// </list>
/// A key is expired when <c>now &gt; deadline</c> (strictly greater, as in Redis).
/// </remarks>
public sealed class Database
{
    /// <summary>Never compact a heap smaller than this: rebuilding tiny heaps is pointless churn.</summary>
    private const int CompactionThreshold = 1024;

    private readonly Dictionary<RedisKey, RedisObject> _keyspace = new();
    private readonly Dictionary<RedisKey, long> _expires = new();

    // Min-heap of (key, deadline). It may contain STALE entries (the TTL was changed or removed, or
    // the key was deleted) because PriorityQueue cannot remove arbitrary items. Each entry is checked
    // against _expires before acting on it. Invariant: every entry in _expires has a matching heap entry.
    private readonly PriorityQueue<RedisKey, long> _expiryQueue = new();

    private readonly TimeProvider _time;

    /// <param name="timeProvider">Clock for expiry. Defaults to the system clock; tests pass a fake one.</param>
    public Database(TimeProvider? timeProvider = null)
    {
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Current wall-clock time in Unix milliseconds, from the injected clock.</summary>
    public long NowUnixMs => _time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>
    /// Number of stored keys. O(1). Like Redis <c>DBSIZE</c>, this <b>includes</b> expired keys that have not been
    /// reclaimed yet by lazy or active expiry.
    /// </summary>
    public int Count => _keyspace.Count;

    /// <summary>Entries in the expiry heap, including stale ones. Diagnostic; tests use it to verify compaction.</summary>
    public int ExpiryQueueSize => _expiryQueue.Count;

    /// <summary>
    /// How many successful write commands ever ran (Redis's <c>dirty</c> counter). Only ever grows.
    /// </summary>
    /// <remarks>
    /// Why never reset it to 0 after a save? A background save serializes at count 100, and writes continue while the
    /// file is written. If the save then reset the counter to 0, the writes made during the save would be forgotten,
    /// although they are NOT in the file. Instead, the saver remembers the count it captured, and
    /// "changes since the last save" = <c>ChangeCount - countAtLastSave</c>. Redis does the same.
    /// </remarks>
    public long ChangeCount { get; private set; }

    /// <summary>Called by the dispatcher after a write command succeeded.</summary>
    public void RecordChange() => ChangeCount++;

    /// <summary>
    /// Every live key with its value and deadline (Unix ms, or <c>null</c> without TTL). Expired keys are skipped.
    /// Used by snapshots. Do not modify the database while enumerating.
    /// </summary>
    public IEnumerable<(RedisKey Key, RedisObject Value, long? Deadline)> Entries
    {
        get
        {
            long now = NowUnixMs;
            foreach (var (key, value) in _keyspace)
            {
                if (_expires.TryGetValue(key, out long deadline))
                {
                    if (now <= deadline)
                    {
                        yield return (key, value, deadline);
                    }
                }
                else
                {
                    yield return (key, value, null);
                }
            }
        }
    }

    /// <summary>Removes every key (<c>FLUSHDB</c>). O(n).</summary>
    public void Clear()
    {
        _keyspace.Clear();
        _expires.Clear();
        _expiryQueue.Clear();
    }

    /// <summary>All live keys, in no guaranteed order. O(n). Expired keys are skipped.</summary>
    /// <remarks>
    /// Expired keys are skipped but not deleted: modifying a Dictionary while enumerating it throws.
    /// Do not modify the database while enumerating.
    /// </remarks>
    public IEnumerable<RedisKey> Keys
    {
        get
        {
            long now = NowUnixMs;
            foreach (var key in _keyspace.Keys)
            {
                if (!IsExpired(key, now))
                {
                    yield return key;
                }
            }
        }
    }

    /// <summary>Looks up a live key. Average O(1).</summary>
    public bool TryGet(RedisKey key, [MaybeNullWhen(false)] out RedisObject value)
    {
        if (ExpireIfNeeded(key))
        {
            value = null;
            return false;
        }

        return _keyspace.TryGetValue(key, out value);
    }

    /// <summary>Average O(1).</summary>
    public bool ContainsKey(RedisKey key) => !ExpireIfNeeded(key) && _keyspace.ContainsKey(key);

    /// <summary>Inserts or overwrites a value (any type). Average O(1).</summary>
    /// <param name="keepTtl">
    /// <c>false</c> (default): a new value starts without a TTL, like Redis <c>SET</c>.
    /// <c>true</c>: keep the existing TTL (<c>SET ... KEEPTTL</c>).
    /// </param>
    public void Set(RedisKey key, RedisObject value, bool keepTtl = false)
    {
        if (keepTtl)
        {
            // An already-expired key logically does not exist, so it has no TTL to keep.
            ExpireIfNeeded(key);
        }
        else
        {
            _expires.Remove(key); // its heap entry becomes stale; that is fine
        }

        _keyspace[key] = value;
    }

    /// <summary>Removes a key and its TTL. Returns <c>true</c> if a live key existed. Average O(1).</summary>
    public bool Remove(RedisKey key)
    {
        if (ExpireIfNeeded(key))
        {
            return false; // it was already logically gone: DEL on an expired key returns 0 in Redis
        }

        _expires.Remove(key);
        return _keyspace.Remove(key);
    }

    /// <summary>
    /// Sets an absolute deadline (Unix ms). Returns <c>false</c> if the key does not exist.
    /// A deadline that is not in the future deletes the key immediately (and returns <c>true</c>), like Redis.
    /// O(log n) for the heap insert.
    /// </summary>
    public bool SetExpiry(RedisKey key, long deadlineUnixMs)
    {
        if (!ContainsKey(key))
        {
            return false;
        }

        if (deadlineUnixMs <= NowUnixMs)
        {
            DeleteKeyAndExpiry(key);
            return true;
        }

        _expires[key] = deadlineUnixMs;
        _expiryQueue.Enqueue(key, deadlineUnixMs);
        CompactExpiryQueueIfMostlyStale();
        return true;
    }

    /// <summary>The key's deadline in Unix ms, or <c>null</c> if the key is missing or has no TTL.</summary>
    public long? GetExpiry(RedisKey key) =>
        ContainsKey(key) && _expires.TryGetValue(key, out long deadline) ? deadline : null;

    /// <summary>Removes the TTL. Returns <c>true</c> only if the key exists and had one.</summary>
    public bool Persist(RedisKey key) => ContainsKey(key) && _expires.Remove(key);

    /// <summary>
    /// The <b>active expiry cycle</b>: deletes keys whose deadline has passed, soonest first.
    /// </summary>
    /// <param name="maxEntries">
    /// Work budget: the maximum number of heap entries to examine (stale entries count too, because
    /// skipping them is work). This bounds how long the single executor is blocked.
    /// </param>
    /// <returns>The number of keys deleted.</returns>
    public int RemoveExpiredKeys(int maxEntries)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxEntries);

        long now = NowUnixMs;
        int examined = 0;
        int deleted = 0;

        while (examined < maxEntries
               && _expiryQueue.TryPeek(out var key, out long deadline)
               && now > deadline)
        {
            _expiryQueue.Dequeue();
            examined++;

            // Act only if this entry still describes the key's CURRENT deadline. Otherwise it is stale:
            // the TTL was changed (EXPIRE again), removed (PERSIST, SET), or the key was deleted.
            if (_expires.TryGetValue(key, out long current) && current == deadline)
            {
                DeleteKeyAndExpiry(key);
                deleted++;
            }
        }

        CompactExpiryQueueIfMostlyStale();
        return deleted;
    }

    /// <summary>Lazy expiry: deletes the key if its deadline has passed. Returns <c>true</c> if it did.</summary>
    private bool ExpireIfNeeded(RedisKey key)
    {
        // Fast path: most databases have few or no TTLs. Skip hashing the key a second time.
        if (_expires.Count == 0 || !IsExpired(key, NowUnixMs))
        {
            return false;
        }

        DeleteKeyAndExpiry(key);
        return true;
    }

    private bool IsExpired(RedisKey key, long now) =>
        _expires.TryGetValue(key, out long deadline) && now > deadline;

    private void DeleteKeyAndExpiry(RedisKey key)
    {
        _keyspace.Remove(key);
        _expires.Remove(key);
    }

    /// <summary>
    /// Rebuilds the heap from <c>_expires</c> when stale entries outnumber live ones.
    /// </summary>
    /// <remarks>
    /// Without this, a client calling <c>EXPIRE k 3600</c> in a loop adds one heap entry per call, all stale
    /// but one, and memory grows until the old deadlines pass. A rebuild is O(n), but it only happens after
    /// at least n stale entries accumulated, so it costs O(1) amortized per <c>EXPIRE</c>.
    /// </remarks>
    private void CompactExpiryQueueIfMostlyStale()
    {
        int live = _expires.Count; // each live TTL has exactly one matching heap entry
        if (_expiryQueue.Count <= CompactionThreshold || _expiryQueue.Count <= 2 * live)
        {
            return;
        }

        _expiryQueue.Clear();
        // EnqueueRange on an empty queue builds the heap bottom-up in O(n), cheaper than n × O(log n) inserts.
        _expiryQueue.EnqueueRange(_expires.Select(entry => (entry.Key, entry.Value)));
    }
}
