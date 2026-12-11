using MiniRedis.Core;
using MiniRedis.Core.Storage;
using MiniRedis.Persistence;
using MiniRedis.Tests.Integration;
using static MiniRedis.Tests.Persistence.SnapshotTestHelpers;

namespace MiniRedis.Tests.Persistence;

/// <summary>The crash-safe write: whatever happens during a save, the previous snapshot survives.</summary>
public sealed class SnapshotFileTests : IDisposable
{
    private readonly string _directory = TestServer.NewTempDirectory();

    private string SnapshotPath => Path.Combine(_directory, "dump.mrdb");

    public void Dispose() => TestServer.DeleteDirectory(_directory);

    [Fact]
    public void Missing_file_reads_as_no_snapshot()
    {
        Assert.Null(SnapshotFile.TryRead(SnapshotPath));
    }

    [Fact]
    public async Task Write_then_read_round_trips_and_leaves_no_temp_file()
    {
        await WriteAsync(DatabaseWith("k", "v1"));

        var snapshot = SnapshotFile.TryRead(SnapshotPath);

        Assert.Equal("k", Assert.Single(snapshot!.Entries).Key.ToString());
        Assert.False(File.Exists(SnapshotFile.TempPathFor(SnapshotPath)));
    }

    [Fact]
    public async Task A_new_save_replaces_the_old_snapshot()
    {
        await WriteAsync(DatabaseWith("old", "v"));
        await WriteAsync(DatabaseWith("new", "v"));

        Assert.Equal("new", Assert.Single(SnapshotFile.TryRead(SnapshotPath)!.Entries).Key.ToString());
    }

    /// <summary>The key test of the phase: a crash halfway through writing must not touch the existing snapshot.</summary>
    [Fact]
    public async Task A_failure_halfway_through_the_write_leaves_the_previous_snapshot_intact()
    {
        await WriteAsync(DatabaseWith("precious", "data"));
        byte[] before = await File.ReadAllBytesAsync(SnapshotPath, TestContext.Current.CancellationToken);

        using var content = SnapshotWriter.Serialize(DatabaseWith("new", new string('x', 10_000)));
        await Assert.ThrowsAsync<IOException>(() => SnapshotFile.WriteAtomicallyAsync(
            SnapshotPath,
            content,
            path => new FailingStream(File.Create(path), failAfterBytes: 5_000), // "the disk filled up / power cut"
            TestContext.Current.CancellationToken));

        Assert.Equal(before, await File.ReadAllBytesAsync(SnapshotPath, TestContext.Current.CancellationToken));
        Assert.Equal("precious", Assert.Single(SnapshotFile.TryRead(SnapshotPath)!.Entries).Key.ToString());
        Assert.False(File.Exists(SnapshotFile.TempPathFor(SnapshotPath)));
    }

    [Fact]
    public async Task A_leftover_temp_file_from_an_earlier_crash_is_ignored_and_overwritten()
    {
        await WriteAsync(DatabaseWith("good", "v"));
        await File.WriteAllTextAsync(SnapshotFile.TempPathFor(SnapshotPath), "half-written garbage", TestContext.Current.CancellationToken);

        Assert.Equal("good", Assert.Single(SnapshotFile.TryRead(SnapshotPath)!.Entries).Key.ToString());

        await WriteAsync(DatabaseWith("newer", "v"));
        Assert.Equal("newer", Assert.Single(SnapshotFile.TryRead(SnapshotPath)!.Entries).Key.ToString());
    }

    private async Task WriteAsync(Database db)
    {
        using var content = SnapshotWriter.Serialize(db);
        await SnapshotFile.WriteAtomicallyAsync(SnapshotPath, content, TestContext.Current.CancellationToken);
    }

    private static Database DatabaseWith(string key, string value)
    {
        var db = new Database(NewClock());
        db.Set(RedisKey.FromString(key), new RedisString(System.Text.Encoding.UTF8.GetBytes(value)));
        return db;
    }

    /// <summary>Writes through to a real file, then throws once <c>failAfterBytes</c> have been written.</summary>
    private sealed class FailingStream(Stream inner, int failAfterBytes) : Stream
    {
        private int _written;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => inner.Length;

        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            int allowed = Math.Min(buffer.Length, failAfterBytes - _written);
            inner.Write(buffer[..allowed]);
            _written += allowed;
            if (allowed < buffer.Length)
            {
                throw new IOException("Simulated failure: no space left on device.");
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
