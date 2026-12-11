using Microsoft.Extensions.Time.Testing;
using MiniRedis.Core;
using MiniRedis.Core.Storage;
using MiniRedis.Persistence;

namespace MiniRedis.Tests.Persistence;

internal static class SnapshotTestHelpers
{
    /// <summary>A fixed, recognisable start time, so deadlines in failures are readable.</summary>
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static FakeTimeProvider NewClock() => new(Start);

    /// <summary>Serializes to bytes, as the server would write them to disk.</summary>
    public static byte[] Save(Database db)
    {
        using var content = SnapshotWriter.Serialize(db);
        return content.ToArray();
    }

    /// <summary>Reads bytes back into a NEW database that has its own clock.</summary>
    public static Database Load(byte[] file, TimeProvider clock)
    {
        var db = new Database(clock);
        SnapshotReader.Read(new MemoryStream(file)).LoadInto(db);
        return db;
    }

    /// <summary>Asserts both databases hold exactly the same live keys, types, contents and deadlines.</summary>
    public static void AssertSameContent(Database expected, Database actual)
    {
        var expectedEntries = expected.Entries.ToDictionary(e => e.Key);
        var actualEntries = actual.Entries.ToDictionary(e => e.Key);

        Assert.Equal(expectedEntries.Keys.OrderBy(Hex), actualEntries.Keys.OrderBy(Hex));

        foreach (var (key, (_, expectedValue, expectedDeadline)) in expectedEntries)
        {
            var (_, actualValue, actualDeadline) = actualEntries[key];
            Assert.Equal(expectedDeadline, actualDeadline);
            Assert.Equal(Describe(expectedValue), Describe(actualValue));
        }
    }

    /// <summary>A canonical text form of a value: order-insensitive for sets and hashes, ordered for lists.</summary>
    public static string Describe(RedisObject value) => value switch
    {
        RedisString s => $"string:{Convert.ToHexString(s.Value.Span)}",
        RedisList l => "list:" + string.Join(",", Enumerable.Range(0, l.Items.Count).Select(i => Convert.ToHexString(l.Items[i]))),
        RedisSet s => "set:" + string.Join(",", s.Members.Select(Hex).Order()),
        RedisHash h => "hash:" + string.Join(",", h.Fields.Select(f => $"{Hex(f.Key)}={Convert.ToHexString(f.Value)}").Order()),
        _ => throw new InvalidOperationException(),
    };

    /// <summary>
    /// Recomputes the CRC after a test edits the bytes on purpose, so the edit reaches the structural checks
    /// instead of being caught by the checksum.
    /// </summary>
    public static byte[] WithValidChecksum(byte[] file)
    {
        byte[] copy = [.. file];
        uint crc = System.IO.Hashing.Crc32.HashToUInt32(copy.AsSpan(0, copy.Length - 4));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(copy.Length - 4), crc);
        return copy;
    }

    private static string Hex(RedisKey key) => Convert.ToHexString(key.Span);
}
