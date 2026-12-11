using System.Text;
using MiniRedis.Core;
using MiniRedis.Core.Storage;

namespace MiniRedis.Persistence;

/// <summary>Serializes a <see cref="Database"/> into the snapshot format (<see cref="SnapshotFormat"/>), in memory.</summary>
/// <remarks>
/// <para>
/// <b>Must run with exclusive access to the database</b> (as one executor work item). That is what makes the
/// snapshot a consistent point in time: no command can run halfway through, so the file never contains half of
/// a command's changes. It is also why this step does no I/O. The caller writes the bytes to disk afterwards,
/// <i>outside</i> the executor, so clients wait only for this CPU work, never for the disk (ADR-015).
/// </para>
/// <para>
/// <see cref="BinaryWriter"/> always writes little-endian, whatever the CPU, so files move between machines.
/// </para>
/// </remarks>
public static class SnapshotWriter
{
    /// <summary>Returns the complete file content. The caller disposes it (it holds pooled memory).</summary>
    public static SegmentedMemoryStream Serialize(Database db)
    {
        var output = new SegmentedMemoryStream();
        try
        {
            // leaveOpen: disposing the writer must not dispose the stream we return.
            using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(SnapshotFormat.Magic);
                writer.Write(SnapshotFormat.Version);
                writer.Write(db.NowUnixMs);

                long count = 0;
                foreach (var (key, value, deadline) in db.Entries)
                {
                    WriteEntry(writer, key, value, deadline);
                    count++;
                }

                writer.Write(SnapshotFormat.EndOfFile);
                writer.Write7BitEncodedInt64(count);
            }

            // The checksum covers every byte before it, so it is computed last and appended.
            uint crc = output.ComputeCrc32();
            Span<byte> crcBytes = stackalloc byte[SnapshotFormat.ChecksumLength];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(crcBytes, crc);
            output.Write(crcBytes);

            return output;
        }
        catch
        {
            output.Dispose(); // return the pooled segments even if serialization failed
            throw;
        }
    }

    private static void WriteEntry(BinaryWriter writer, RedisKey key, RedisObject value, long? deadline)
    {
        writer.Write((byte)TypeOf(value));

        writer.Write(deadline.HasValue);
        if (deadline.HasValue)
        {
            writer.Write(deadline.Value);
        }

        WriteBytes(writer, key.Span);

        switch (value)
        {
            case RedisString str:
                WriteBytes(writer, str.Value.Span);
                break;

            case RedisList list:
                writer.Write7BitEncodedInt(list.Items.Count);
                for (int i = 0; i < list.Items.Count; i++)
                {
                    WriteBytes(writer, list.Items[i]);
                }

                break;

            case RedisSet set:
                writer.Write7BitEncodedInt(set.Members.Count);
                foreach (var member in set.Members)
                {
                    WriteBytes(writer, member.Span);
                }

                break;

            case RedisHash hash:
                writer.Write7BitEncodedInt(hash.Fields.Count);
                foreach (var (field, fieldValue) in hash.Fields)
                {
                    WriteBytes(writer, field.Span);
                    WriteBytes(writer, fieldValue);
                }

                break;
        }
    }

    /// <summary>Length as a varint, then the raw bytes.</summary>
    private static void WriteBytes(BinaryWriter writer, ReadOnlySpan<byte> bytes)
    {
        writer.Write7BitEncodedInt(bytes.Length);
        writer.Write(bytes);
    }

    private static SnapshotFormat.ValueType TypeOf(RedisObject value) => value switch
    {
        RedisString => SnapshotFormat.ValueType.String,
        RedisList => SnapshotFormat.ValueType.List,
        RedisSet => SnapshotFormat.ValueType.Set,
        RedisHash => SnapshotFormat.ValueType.Hash,
        // A new value type without snapshot support is our bug: fail loudly rather than write a file that
        // cannot be read back.
        _ => throw new InvalidOperationException($"No snapshot format for type '{value.TypeName}'."),
    };
}
