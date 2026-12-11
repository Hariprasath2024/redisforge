using MiniRedis.Persistence;
using MiniRedis.Server;

namespace MiniRedis.Tests.Integration;

/// <summary>
/// Durability end to end: real servers, real files, restarts. Each test owns a data folder, so a second server
/// started on the same folder finds what the first one saved.
/// </summary>
public sealed class PersistenceTests : IDisposable
{
    private readonly string _dataDirectory = TestServer.NewTempDirectory();

    private string SnapshotPath => Path.Combine(_dataDirectory, "dump.mrdb");

    public void Dispose() => TestServer.DeleteDirectory(_dataDirectory);

    [Theory]
    [MemberData(nameof(ConcurrencyTests.Modes), MemberType = typeof(ConcurrencyTests))]
    public async Task Data_survives_a_graceful_restart(ExecutionMode mode)
    {
        await using (var first = await StartAsync(o => { o.SaveOnShutdown = true; o.ExecutionMode = mode; }))
        {
            await using var client = await first.ConnectRespAsync();
            await client.CallAsync("SET", "greeting", "hello");
            await client.CallAsync("SET", "session", "abc", "EX", "100");
            await client.CallAsync("RPUSH", "queue", "a", "b", "c");
            await client.CallAsync("SADD", "tags", "x", "y");
            await client.CallAsync("HSET", "user:1", "name", "alice", "age", "30");
        } // graceful stop: the final snapshot is saved here

        await using var second = await StartAsync(o => o.ExecutionMode = mode);
        await using var check = await second.ConnectRespAsync();

        Assert.Equal("hello", await check.CallAsync("GET", "greeting"));
        Assert.InRange(Assert.IsType<long>(await check.CallAsync("TTL", "session")), 95L, 100L);
        Assert.Equal(new object?[] { "a", "b", "c" }, await check.CallAsync("LRANGE", "queue", "0", "-1"));
        Assert.Equal(1L, await check.CallAsync("SISMEMBER", "tags", "y"));
        Assert.Equal("alice", await check.CallAsync("HGET", "user:1", "name"));
        Assert.Equal(5L, await check.CallAsync("DBSIZE"));
    }

    /// <summary>
    /// The honest trade-off of snapshots: a crash (here, a stop without the final save) loses the writes made after
    /// the last snapshot, and nothing before it.
    /// </summary>
    [Fact]
    public async Task After_a_crash_only_the_writes_before_the_last_save_survive()
    {
        await using (var first = await StartAsync(o => o.SaveOnShutdown = false))
        {
            await using var client = await first.ConnectRespAsync();
            await client.CallAsync("SET", "before", "1");
            Assert.Equal("OK", await client.CallAsync("SAVE"));
            await client.CallAsync("SET", "after", "2");
        } // "crash": no final save

        await using var second = await StartAsync();
        await using var check = await second.ConnectRespAsync();

        Assert.Equal("1", await check.CallAsync("GET", "before"));
        Assert.Null(await check.CallAsync("GET", "after"));
    }

    [Fact]
    public async Task Deleting_everything_is_persisted_too()
    {
        await using (var first = await StartAsync(o => o.SaveOnShutdown = true))
        {
            await using var client = await first.ConnectRespAsync();
            await client.CallAsync("SET", "k", "v");
            await client.CallAsync("SAVE");
            await client.CallAsync("FLUSHDB"); // the final save must write an EMPTY snapshot, not skip it
        }

        await using var second = await StartAsync();
        await using var check = await second.ConnectRespAsync();
        Assert.Equal(0L, await check.CallAsync("DBSIZE"));
    }

    [Fact]
    public async Task Save_bgsave_and_lastsave_reply_like_redis()
    {
        await using var server = await StartAsync();
        await using var client = await server.ConnectRespAsync();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        await client.CallAsync("SET", "k", "v");
        Assert.Equal("OK", await client.CallAsync("SAVE"));
        Assert.True(File.Exists(SnapshotPath));
        Assert.InRange(Assert.IsType<long>(await client.CallAsync("LASTSAVE")), now - 5, now + 5);

        Assert.Equal(new RespError("ERR wrong number of arguments for 'save' command"), await client.CallAsync("SAVE", "now"));
        Assert.Equal(new RespError("ERR syntax error"), await client.CallAsync("BGSAVE", "LATER"));

        // A BGSAVE may still be running when the next one arrives, so either reply is correct here.
        Assert.Equal("Background saving started", await client.CallAsync("BGSAVE"));
        Assert.Contains(await client.CallAsync("BGSAVE", "SCHEDULE"), new object?[]
        {
            "Background saving started",
            new RespError("ERR Background save already in progress"),
        });
    }

    [Fact]
    public async Task A_damaged_snapshot_stops_the_server_from_starting_and_is_left_untouched()
    {
        Directory.CreateDirectory(_dataDirectory);
        byte[] damaged = [.. "MREDIS"u8, 1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 0xFF, 0, 9, 9, 9, 9];
        await File.WriteAllBytesAsync(SnapshotPath, damaged, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<SnapshotCorruptedException>(() => StartAsync(o => o.SaveOnShutdown = true));

        // Starting empty and saving would have replaced the damaged file. It must still be there, byte for byte.
        Assert.Equal(damaged, await File.ReadAllBytesAsync(SnapshotPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Periodic_snapshots_happen_only_after_changes()
    {
        await using var server = await StartAsync(o => o.SnapshotIntervalSeconds = 1);
        await using var client = await server.ConnectRespAsync();

        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);
        Assert.False(File.Exists(SnapshotPath), "No writes yet, so there must be no snapshot.");

        await client.CallAsync("SET", "k", "v");

        Assert.True(await EventuallyAsync(() => File.Exists(SnapshotPath)), "A snapshot should follow the write.");
    }

    /// <summary>
    /// Snapshots taken WHILE clients write must each be one consistent point in time. Every HSET writes fields x and
    /// y with the same number in one command, so any snapshot showing x != y would have captured half a command.
    /// </summary>
    [Theory]
    [MemberData(nameof(ConcurrencyTests.Modes), MemberType = typeof(ConcurrencyTests))]
    public async Task Snapshots_taken_during_concurrent_writes_are_consistent(ExecutionMode mode)
    {
        await using var server = await StartAsync(o => o.ExecutionMode = mode);
        using var writersDone = new CancellationTokenSource();

        Task writers = ConcurrencyScenarios.RunClientsAsync(server, clients: 10, async (id, client) =>
        {
            for (int batch = 0; batch < 20; batch++)
            {
                var commands = Enumerable.Range(batch * 25, 25)
                    .Select(n => new[] { "HSET", $"pair:{id}", "x", n.ToString(), "y", n.ToString() })
                    .ToList();
                await client.PipelineAsync(commands);
            }

            return 0;
        }).ContinueWith(_ => writersDone.Cancel(), TaskScheduler.Default);

        int snapshotsChecked = 0;
        while (!writersDone.IsCancellationRequested || snapshotsChecked == 0)
        {
            Assert.Equal(SaveStatus.Saved, await server.Snapshots.SaveAsync(TestContext.Current.CancellationToken));

            var snapshot = SnapshotFile.TryRead(SnapshotPath)!;
            foreach (var entry in snapshot.Entries)
            {
                var hash = Assert.IsType<MiniRedis.Core.Storage.RedisHash>(entry.Value);
                byte[] x = hash.Fields[MiniRedis.Core.RedisKey.FromString("x")];
                byte[] y = hash.Fields[MiniRedis.Core.RedisKey.FromString("y")];
                Assert.Equal(x, y);
            }

            snapshotsChecked++;
        }

        await writers;
        Assert.True(snapshotsChecked > 0);
    }

    private Task<TestServer> StartAsync(Action<ServerOptions>? configure = null) =>
        TestServer.StartAsync(o =>
        {
            o.DataDirectory = _dataDirectory;
            configure?.Invoke(o);
        });

    private static async Task<bool> EventuallyAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return true;
    }
}
