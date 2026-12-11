using System.Text;
using MiniRedis.Core;
using MiniRedis.Core.Storage;
using MiniRedis.Persistence;
using static MiniRedis.Tests.Persistence.SnapshotTestHelpers;

namespace MiniRedis.Tests.Persistence;

/// <summary>
/// A damaged file must ALWAYS produce <see cref="SnapshotCorruptedException"/>: never another exception, never a
/// partial database, never a hang or a huge allocation.
/// </summary>
public sealed class SnapshotCorruptionTests
{
    private static readonly byte[] ValidFile = BuildValidFile();

    [Fact]
    public void The_valid_file_used_below_really_is_valid()
    {
        Assert.Equal(4, SnapshotReader.Read(new MemoryStream(ValidFile)).Entries.Count);
    }

    /// <summary>
    /// Exhaustive: damage every single byte in turn. CRC32 detects every error burst of 32 bits or less, so every
    /// one of these files must be rejected. Not "most of them": all.
    /// </summary>
    [Fact]
    public void Damaging_any_single_byte_is_detected()
    {
        for (int position = 0; position < ValidFile.Length; position++)
        {
            byte[] damaged = [.. ValidFile];
            damaged[position] ^= 0xFF;

            var error = Record.Exception(() => SnapshotReader.Read(new MemoryStream(damaged)));
            Assert.True(error is SnapshotCorruptedException, $"Byte {position}: expected corruption, got {error?.GetType().Name ?? "success"}");
        }
    }

    /// <summary>Exhaustive: a file cut short at every possible length (what a crash mid-write could leave).</summary>
    [Fact]
    public void Truncation_at_any_length_is_detected()
    {
        for (int length = 0; length < ValidFile.Length; length++)
        {
            byte[] truncated = ValidFile[..length];

            var error = Record.Exception(() => SnapshotReader.Read(new MemoryStream(truncated)));
            Assert.True(error is SnapshotCorruptedException, $"Length {length}: expected corruption, got {error?.GetType().Name ?? "success"}");
        }
    }

    [Fact]
    public void Another_programs_file_is_rejected_by_the_magic()
    {
        byte[] notOurs = Encoding.ASCII.GetBytes("REDIS0011 this is an RDB file, not ours........");

        var error = Assert.Throws<SnapshotCorruptedException>(() => SnapshotReader.Read(new MemoryStream(notOurs)));
        Assert.Contains("MREDIS", error.Message);
    }

    [Fact]
    public void A_newer_format_version_is_rejected_with_a_clear_message()
    {
        byte[] future = [.. ValidFile];
        future[6] = 2; // the version field follows the 6-byte magic

        var error = Assert.Throws<SnapshotCorruptedException>(() => Read(WithValidChecksum(future)));
        Assert.Contains("Unsupported snapshot version 2", error.Message);
    }

    // The tests below build files whose checksum is VALID, so the damage reaches the structural checks.
    // A CRC proves the bytes are what was written, not that the writer had no bug.

    [Fact]
    public void Unknown_value_type_is_rejected()
    {
        AssertCorrupt(Build(w => w.Write((byte)9)), "unknown value type 9");
    }

    [Fact]
    public void Invalid_ttl_flag_is_rejected()
    {
        AssertCorrupt(Build(w => { w.Write((byte)0); w.Write((byte)7); }), "invalid TTL flag 7");
    }

    [Fact]
    public void A_length_beyond_the_end_of_the_file_is_rejected_without_allocating_it()
    {
        // Claims a 2 GB key. Must be rejected by comparing with the remaining bytes, not by trying to allocate.
        AssertCorrupt(Build(w => { w.Write((byte)0); w.Write((byte)0); w.Write7BitEncodedInt(int.MaxValue); }), "beyond the end of the file");
    }

    [Fact]
    public void A_collection_claiming_more_elements_than_bytes_is_rejected()
    {
        AssertCorrupt(
            Build(w => { w.Write((byte)SnapshotFormat.ValueType.List); w.Write((byte)0); WriteBytes(w, "k"); w.Write7BitEncodedInt(1_000_000); }),
            "claims 1000000 elements");
    }

    [Fact]
    public void An_empty_collection_is_rejected()
    {
        AssertCorrupt(
            Build(w => { w.Write((byte)SnapshotFormat.ValueType.Set); w.Write((byte)0); WriteBytes(w, "k"); w.Write7BitEncodedInt(0); }),
            "has 0 elements");
    }

    [Fact]
    public void A_duplicate_key_is_rejected()
    {
        AssertCorrupt(Build(w => { WriteString(w, "k", "1"); WriteString(w, "k", "2"); }, count: 2), "duplicate key 'k'");
    }

    [Fact]
    public void A_duplicate_set_member_is_rejected()
    {
        AssertCorrupt(
            Build(w => { w.Write((byte)SnapshotFormat.ValueType.Set); w.Write((byte)0); WriteBytes(w, "s"); w.Write7BitEncodedInt(2); WriteBytes(w, "m"); WriteBytes(w, "m"); }),
            "duplicate member");
    }

    [Fact]
    public void A_wrong_entry_count_in_the_footer_is_rejected()
    {
        AssertCorrupt(Build(w => WriteString(w, "k", "v"), count: 5), "footer says 5 entries");
    }

    [Fact]
    public void Bytes_after_the_footer_are_rejected()
    {
        AssertCorrupt(Build(_ => { }, count: 0, extraAfterFooter: [0x00]), "unexpected bytes after the end marker");
    }

    [Fact]
    public void An_overlong_varint_is_reported_as_corruption()
    {
        // A varint for an int may use at most 5 bytes; BinaryReader throws FormatException for longer ones.
        AssertCorrupt(Build(w => { w.Write((byte)0); w.Write((byte)0); w.Write(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 }); }), "Malformed snapshot");
    }

    private static Snapshot Read(byte[] file) => SnapshotReader.Read(new MemoryStream(file));

    private static void AssertCorrupt(byte[] file, string expectedMessagePart)
    {
        var error = Assert.Throws<SnapshotCorruptedException>(() => Read(file));
        Assert.Contains(expectedMessagePart, error.Message);
    }

    /// <summary>Header + hand-written entries + footer + a correct CRC.</summary>
    private static byte[] Build(Action<BinaryWriter> entries, long count = 1, byte[]? extraAfterFooter = null)
    {
        var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(SnapshotFormat.Magic);
            w.Write(SnapshotFormat.Version);
            w.Write(0L);
            entries(w);
            w.Write(SnapshotFormat.EndOfFile);
            w.Write7BitEncodedInt64(count);
            w.Write(extraAfterFooter ?? []);
            w.Write(0u); // CRC placeholder
        }

        return WithValidChecksum(stream.ToArray());
    }

    private static void WriteString(BinaryWriter w, string key, string value)
    {
        w.Write((byte)SnapshotFormat.ValueType.String);
        w.Write((byte)0);
        WriteBytes(w, key);
        WriteBytes(w, value);
    }

    private static void WriteBytes(BinaryWriter w, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        w.Write7BitEncodedInt(bytes.Length);
        w.Write(bytes);
    }

    private static byte[] BuildValidFile()
    {
        var db = new Database(NewClock());
        db.Set(RedisKey.FromString("s"), new RedisString("v"u8.ToArray()));
        db.SetExpiry(RedisKey.FromString("s"), db.NowUnixMs + 1000);

        var list = new RedisList();
        list.Items.PushBack("a"u8.ToArray());
        db.Set(RedisKey.FromString("l"), list);

        var set = new RedisSet();
        set.Members.Add(RedisKey.FromString("m"));
        db.Set(RedisKey.FromString("set"), set);

        var hash = new RedisHash();
        hash.Fields[RedisKey.FromString("f")] = "v"u8.ToArray();
        db.Set(RedisKey.FromString("h"), hash);

        return Save(db);
    }
}
