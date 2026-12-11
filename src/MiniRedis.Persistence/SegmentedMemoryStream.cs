using System.Buffers;
using System.IO.Hashing;

namespace MiniRedis.Persistence;

/// <summary>
/// A write-only, in-memory stream that stores its bytes in a list of 1 MB segments instead of one big array.
/// </summary>
/// <remarks>
/// <para><b>Why not <see cref="MemoryStream"/>?</b></para>
/// <list type="bullet">
/// <item><b>Copying.</b> A <see cref="MemoryStream"/> doubles its single array as it grows, copying everything each
/// time. A 1 GB snapshot would copy about 2 GB in total and briefly need about 3 GB. Segments never move.</item>
/// <item><b>Size limit.</b> One .NET array holds at most about 2 GB. A list of segments has no such limit.</item>
/// <item><b>Large Object Heap.</b> Arrays over 85 KB go on the LOH, which is only collected in expensive gen-2 GCs.
/// Segments are rented from <see cref="ArrayPool{T}"/> and returned on dispose, so periodic snapshots reuse
/// the same memory instead of creating new LOH garbage each time.</item>
/// </list>
/// </remarks>
public sealed class SegmentedMemoryStream : Stream
{
    public const int SegmentSize = 1024 * 1024;

    private readonly List<byte[]> _segments = [];
    private int _usedInLastSegment = SegmentSize; // "full", so the first write rents a segment
    private long _length;
    private bool _disposed;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => !_disposed;

    public override long Length => _length;

    public override long Position
    {
        get => _length;
        set => throw new NotSupportedException();
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        while (!buffer.IsEmpty)
        {
            if (_usedInLastSegment == SegmentSize)
            {
                _segments.Add(ArrayPool<byte>.Shared.Rent(SegmentSize));
                _usedInLastSegment = 0;
            }

            int count = Math.Min(buffer.Length, SegmentSize - _usedInLastSegment);
            buffer[..count].CopyTo(_segments[^1].AsSpan(_usedInLastSegment));
            _usedInLastSegment += count;
            _length += count;
            buffer = buffer[count..];
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void WriteByte(byte value) => Write([value]);

    /// <summary>CRC32 of everything written so far.</summary>
    public uint ComputeCrc32()
    {
        var crc = new Crc32();
        foreach (var segment in Segments())
        {
            crc.Append(segment.Span);
        }

        return crc.GetCurrentHashAsUInt32();
    }

    /// <summary>Writes the whole content to <paramref name="destination"/>, segment by segment.</summary>
    public async Task CopyContentToAsync(Stream destination, CancellationToken cancellationToken)
    {
        foreach (var segment in Segments())
        {
            await destination.WriteAsync(segment, cancellationToken);
        }
    }

    /// <summary>One array with all the bytes. For tests and small snapshots only.</summary>
    public byte[] ToArray()
    {
        byte[] result = new byte[_length];
        int position = 0;
        foreach (var segment in Segments())
        {
            segment.Span.CopyTo(result.AsSpan(position));
            position += segment.Length;
        }

        return result;
    }

    public override void Flush()
    {
        // Nothing to flush: the bytes are already in memory.
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            foreach (byte[] segment in _segments)
            {
                ArrayPool<byte>.Shared.Return(segment);
            }

            _segments.Clear();
        }

        base.Dispose(disposing);
    }

    private IEnumerable<ReadOnlyMemory<byte>> Segments()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        for (int i = 0; i < _segments.Count; i++)
        {
            int used = i == _segments.Count - 1 ? _usedInLastSegment : SegmentSize;
            yield return _segments[i].AsMemory(0, used);
        }
    }
}
