using System.IO.Hashing;
using MiniRedis.Persistence;

namespace MiniRedis.Tests.Persistence;

public sealed class SegmentedMemoryStreamTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(SegmentedMemoryStream.SegmentSize - 1)]
    [InlineData(SegmentedMemoryStream.SegmentSize)]
    [InlineData(SegmentedMemoryStream.SegmentSize + 1)]
    [InlineData(SegmentedMemoryStream.SegmentSize * 3 + 17)]
    public async Task Content_crc_and_copy_match_what_was_written_across_segment_boundaries(int size)
    {
        byte[] data = new byte[size];
        new Random(size).NextBytes(data);

        using var stream = new SegmentedMemoryStream();
        // Odd-sized writes, so writes straddle segment boundaries.
        for (int offset = 0; offset < size; offset += 70_001)
        {
            stream.Write(data.AsSpan(offset, Math.Min(70_001, size - offset)));
        }

        var copy = new MemoryStream();
        await stream.CopyContentToAsync(copy, TestContext.Current.CancellationToken);

        Assert.Equal(size, stream.Length);
        Assert.Equal(data, stream.ToArray());
        Assert.Equal(data, copy.ToArray());
        Assert.Equal(Crc32.HashToUInt32(data), stream.ComputeCrc32());
    }

    [Fact]
    public void Using_it_after_dispose_throws()
    {
        var stream = new SegmentedMemoryStream();
        stream.WriteByte(1);
        stream.Dispose();

        Assert.Throws<ObjectDisposedException>(() => stream.WriteByte(2));
        Assert.Throws<ObjectDisposedException>(() => stream.ToArray());
    }
}
