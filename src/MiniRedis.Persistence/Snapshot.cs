using MiniRedis.Core;
using MiniRedis.Core.Storage;

namespace MiniRedis.Persistence;

/// <summary>One key read from a snapshot file.</summary>
public sealed record SnapshotEntry(RedisKey Key, RedisObject Value, long? DeadlineUnixMs);

/// <summary>A fully validated snapshot, ready to load. Produced by <see cref="SnapshotReader"/>.</summary>
public sealed class Snapshot(long createdAtUnixMs, IReadOnlyList<SnapshotEntry> entries)
{
    public long CreatedAtUnixMs { get; } = createdAtUnixMs;

    public IReadOnlyList<SnapshotEntry> Entries { get; } = entries;

    /// <summary>
    /// Puts every entry into an empty database, skipping keys whose TTL passed while the server was down
    /// (Redis does the same when it loads an RDB file). Must run with exclusive access to the database.
    /// </summary>
    /// <returns>How many keys were loaded and how many were skipped because they had expired.</returns>
    public (int Loaded, int Expired) LoadInto(Database db)
    {
        if (db.Count != 0)
        {
            // Merging a snapshot into live data has no sensible meaning: a caller doing that is a bug.
            throw new InvalidOperationException("A snapshot can only be loaded into an empty database.");
        }

        long now = db.NowUnixMs;
        int loaded = 0;
        int expired = 0;

        foreach (var entry in Entries)
        {
            if (entry.DeadlineUnixMs is long deadline && deadline <= now)
            {
                expired++;
                continue;
            }

            db.Set(entry.Key, entry.Value);
            if (entry.DeadlineUnixMs is long liveDeadline)
            {
                db.SetExpiry(entry.Key, liveDeadline);
            }

            loaded++;
        }

        return (loaded, expired);
    }
}

/// <summary>The snapshot file is damaged or is not a MiniRedis snapshot.</summary>
/// <remarks>
/// An exception, unlike malformed RESP (which is a normal <c>ParseResult</c>): a client sending garbage is routine,
/// but a damaged database file is a rare, fatal condition that must stop the server and get a human's attention.
/// </remarks>
public sealed class SnapshotCorruptedException(string message, Exception? inner = null) : Exception(message, inner);
