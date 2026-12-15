using MiniRedis.Persistence;
using MiniRedis.Server;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Integration;

/// <summary>
/// Commands that arrive together are executed as one batch (ADR-016). Clients must not be able to tell: replies
/// keep their order, and every command sees the effects of the ones before it.
/// </summary>
public sealed class BatchingTests
{
    [Fact]
    public async Task A_server_command_runs_after_the_commands_pipelined_before_it()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectRespAsync();

        object?[] replies = await client.PipelineAsync(
            [["SET", "before", "1"], ["SAVE"], ["SET", "after", "2"], ["GET", "after"]]);

        Assert.Equal(new object?[] { "OK", "OK", "OK", "2" }, replies);
        var saved = SnapshotFile.TryRead(server.Snapshots.SnapshotPath)!;
        Assert.Equal(["before"], saved.Entries.Select(e => e.Key.ToString()));
    }

    [Fact]
    public async Task A_failing_command_does_not_stop_or_reorder_the_rest_of_the_batch()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectRespAsync();

        object?[] replies = await client.PipelineAsync(
            [["SET", "k", "v"], ["LPUSH", "k", "x"], ["NOSUCH"], ["GET", "k"]]);

        Assert.Equal("OK", replies[0]);
        Assert.StartsWith("WRONGTYPE", Assert.IsType<RespError>(replies[1]).Message);
        Assert.StartsWith("ERR unknown command", Assert.IsType<RespError>(replies[2]).Message);
        Assert.Equal("v", replies[3]);
    }

    [Theory]
    [InlineData(CommandBatch.MaxCommands - 1)]
    [InlineData(CommandBatch.MaxCommands)]
    [InlineData(CommandBatch.MaxCommands + 1)]
    [InlineData(CommandBatch.MaxCommands * 3)]
    public async Task Pipelines_around_the_batch_limit_get_every_reply_in_order(int commands)
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectRespAsync();

        object?[] replies = await client.PipelineAsync([.. Enumerable.Repeat(new[] { "INCR", "n" }, commands)]);

        Assert.Equal(Enumerable.Range(1, commands).Select(i => (object?)(long)i), replies);
    }

    [Fact]
    public async Task Quit_and_protocol_errors_come_after_the_replies_of_earlier_commands()
    {
        await using var server = await TestServer.StartAsync();

        await using var quitting = await server.ConnectAsync();
        await quitting.RoundTripAsync(RespText("INCR", "n") + RespText("QUIT"), ":1\r\n+OK\r\n");
        Assert.True(await quitting.IsClosedByServerAsync());

        await using var broken = await server.ConnectAsync();
        await broken.RoundTripAsync(
            RespText("INCR", "n") + "*1\r\n!oops\r\n",
            ":2\r\n-ERR Protocol error: expected '$', got '!'\r\n");
        Assert.True(await broken.IsClosedByServerAsync());
    }
}
