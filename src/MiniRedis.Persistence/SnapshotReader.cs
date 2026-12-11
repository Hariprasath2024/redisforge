using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;
using MiniRedis.Core;
using MiniRedis.Core.Storage;

namespace MiniRedis.Persistence;

/// <summary>
/// Reads and fully validates a snapshot file. Throws <see cref="SnapshotCorruptedException"/> for any damage;
/// never returns a partial result.
/// </summary>
/// <remarks>
/// <para><b>Two passes</b>, the same idea as the RESP parser (ADR-013): check first, then build.</para>
/// <list type="number">
/// <item><b>Integrity pass.</b> Check the magic, then stream through the whole file computing CRC32 and compare it with
/// the trailer. A truncated, torn or bit-flipped file is rejected here, before any of its content is trusted.</item>
/// <item><b>Parse pass.</b> Decode every entry into a list. Even with a valid checksum, every length, count and type
/// is checked: a CRC proves the bytes are the ones that were written, not that the writer was bug-free.
/// A length is never allowed to exceed the bytes that remain, so a bad length cannot trigger a huge allocation.</item>
/// </list>
/// <para>Only after both passes does the caller apply the entries (<see cref="Snapshot.LoadInto"/>), so loading is
/// all or nothing: a damaged file never leaves a half-loaded database.</para>
/// </remarks>
public static class SnapshotReader
{
    private const int ReadBufferSize = 64 * 1024;

    /// <param name="stream">A readable, seekable stream positioned anywhere (typically a <see cref="FileStream"/>).</param>
    public static Snapshot Read(Stream stream)
    {
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("The stream must be readable and seekable.", nameof(stream));
        }

        long length = stream.Length;
        if (length < SnapshotFormat.MinimumFileLength)
        {
            throw new SnapshotCorruptedException(
                $"File is too short to be a snapshot ({length} bytes; the minimum is {SnapshotFormat.MinimumFileLength}).");
        }

        CheckMagic(stream);
        CheckIntegrity(stream, length);

        try
        {
            stream.Position = SnapshotFormat.Magic.Length;
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            return Parse(reader, contentEnd: length - SnapshotFormat.ChecksumLength);
        }
        catch (Exception ex) when (ex is EndOfStreamException or FormatException)
        {
            // FormatException: a varint longer than its type allows.
            throw new SnapshotCorruptedException($"Malformed snapshot at byte {stream.Position}: {ex.Message}", ex);
        }
    }

    private static void CheckMagic(Stream stream)
    {
        Span<byte> magic = stackalloc byte[SnapshotFormat.Magic.Length];
        stream.Position = 0;
        stream.ReadExactly(magic);

        if (!magic.SequenceEqual(SnapshotFormat.Magic))
        {
            throw new SnapshotCorruptedException("Not a MiniRedis snapshot: the file does not start with \"MREDIS\".");
        }
    }

    private static void CheckIntegrity(Stream stream, long length)
    {
        long contentLength = length - SnapshotFormat.ChecksumLength;
        var crc = new Crc32();
        byte[] buffer = new byte[ReadBufferSize];

        stream.Position = 0;
        for (long remaining = contentLength; remaining > 0;)
        {
            int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read == 0)
            {
                throw new SnapshotCorruptedException("File ended early while computing the checksum.");
            }

            crc.Append(buffer.AsSpan(0, read));
            remaining -= read;
        }

        Span<byte> stored = stackalloc byte[SnapshotFormat.ChecksumLength];
        stream.ReadExactly(stored);

        uint expected = BinaryPrimitives.ReadUInt32LittleEndian(stored);
        uint actual = crc.GetCurrentHashAsUInt32();
        if (expected != actual)
        {
            throw new SnapshotCorruptedException(
                $"Checksum mismatch (stored 0x{expected:X8}, computed 0x{actual:X8}): the file is damaged or incomplete.");
        }
    }

    private static Snapshot Parse(BinaryReader reader, long contentEnd)
    {
        ushort version = reader.ReadUInt16();
        if (version != SnapshotFormat.Version)
        {
            throw new SnapshotCorruptedException(
                $"Unsupported snapshot version {version}; this MiniRedis reads version {SnapshotFormat.Version}.");
        }

        long createdAt = reader.ReadInt64();
        var entries = new List<SnapshotEntry>();
        var seenKeys = new HashSet<RedisKey>();

        while (true)
        {
            byte tag = reader.ReadByte();
            if (tag == SnapshotFormat.EndOfFile)
            {
                break;
            }

            if (!Enum.IsDefined((SnapshotFormat.ValueType)tag))
            {
                throw Corrupt(reader, $"unknown value type {tag}");
            }

            long? deadline = reader.ReadByte() switch
            {
                0 => null,
                1 => reader.ReadInt64(),
                var flag => throw Corrupt(reader, $"invalid TTL flag {flag}"),
            };

            var key = RedisKey.From(ReadBytes(reader, contentEnd));
            if (!seenKeys.Add(key))
            {
                throw Corrupt(reader, $"duplicate key '{key}'");
            }

            RedisObject value = (SnapshotFormat.ValueType)tag switch
            {
                SnapshotFormat.ValueType.String => new RedisString(ReadBytes(reader, contentEnd)),
                SnapshotFormat.ValueType.List => ReadList(reader, contentEnd, key),
                SnapshotFormat.ValueType.Set => ReadSet(reader, contentEnd, key),
                _ => ReadHash(reader, contentEnd, key),
            };

            entries.Add(new SnapshotEntry(key, value, deadline));
        }

        long count = reader.Read7BitEncodedInt64();
        if (count != entries.Count)
        {
            throw Corrupt(reader, $"the footer says {count} entries but the file contains {entries.Count}");
        }

        if (reader.BaseStream.Position != contentEnd)
        {
            throw Corrupt(reader, "unexpected bytes after the end marker");
        }

        return new Snapshot(createdAt, entries);
    }

    private static RedisList ReadList(BinaryReader reader, long contentEnd, RedisKey key)
    {
        int count = ReadCount(reader, contentEnd, key, bytesPerItem: 1);
        var list = new RedisList();
        for (int i = 0; i < count; i++)
        {
            list.Items.PushBack(ReadBytes(reader, contentEnd));
        }

        return list;
    }

    private static RedisSet ReadSet(BinaryReader reader, long contentEnd, RedisKey key)
    {
        int count = ReadCount(reader, contentEnd, key, bytesPerItem: 1);
        var set = new RedisSet();
        for (int i = 0; i < count; i++)
        {
            if (!set.Members.Add(RedisKey.From(ReadBytes(reader, contentEnd))))
            {
                throw Corrupt(reader, $"duplicate member in set '{key}'");
            }
        }

        return set;
    }

    private static RedisHash ReadHash(BinaryReader reader, long contentEnd, RedisKey key)
    {
        int count = ReadCount(reader, contentEnd, key, bytesPerItem: 2);
        var hash = new RedisHash();
        for (int i = 0; i < count; i++)
        {
            var field = RedisKey.From(ReadBytes(reader, contentEnd));
            if (!hash.Fields.TryAdd(field, ReadBytes(reader, contentEnd)))
            {
                throw Corrupt(reader, $"duplicate field in hash '{key}'");
            }
        }

        return hash;
    }

    /// <summary>
    /// Reads an element count. Every element takes at least <paramref name="bytesPerItem"/> bytes (its length
    /// varint), so a count larger than the remaining bytes is impossible and rejected before any allocation.
    /// </summary>
    private static int ReadCount(BinaryReader reader, long contentEnd, RedisKey key, int bytesPerItem)
    {
        int count = reader.Read7BitEncodedInt();
        long remaining = contentEnd - reader.BaseStream.Position;

        if (count <= 0)
        {
            // The keyspace never holds empty collections (DATABASE_INTERNALS.md §2.1), so a valid file cannot either.
            throw Corrupt(reader, $"collection '{key}' has {count} elements");
        }

        if ((long)count * bytesPerItem > remaining)
        {
            throw Corrupt(reader, $"collection '{key}' claims {count} elements but only {remaining} bytes remain");
        }

        return count;
    }

    private static byte[] ReadBytes(BinaryReader reader, long contentEnd)
    {
        int length = reader.Read7BitEncodedInt();
        long remaining = contentEnd - reader.BaseStream.Position;

        if (length < 0 || length > remaining)
        {
            throw Corrupt(reader, $"length {length} is beyond the end of the file ({remaining} bytes remain)");
        }

        return reader.ReadBytes(length);
    }

    private static SnapshotCorruptedException Corrupt(BinaryReader reader, string problem) =>
        new($"Malformed snapshot at byte {reader.BaseStream.Position}: {problem}.");
}
