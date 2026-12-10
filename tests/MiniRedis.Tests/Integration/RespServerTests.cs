using System.Text;
using MiniRedis.Protocol;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Integration;

/// <summary>End-to-end RESP tests: requests encoded exactly as client libraries and redis-cli send them.</summary>
public sealed class RespServerTests
{
    [Fact]
    public async Task Resp_set_then_get()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync(RespText("SET", "greeting", "hello world"), "+OK\r\n");
        await client.RoundTripAsync(RespText("GET", "greeting"), "$11\r\nhello world\r\n");
    }

    [Fact]
    public async Task Binary_value_with_crlf_and_nul_round_trips_exactly()
    {
        // Impossible with inline commands: the \r\n would end the line. Length-prefix framing makes it trivial.
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();
        byte[] value = [(byte)'a', (byte)'\r', (byte)'\n', 0x00, (byte)'b'];

        await client.SendAsync(Resp("SET"u8.ToArray(), "bin"u8.ToArray(), value));
        await client.ExpectAsync("+OK\r\n");

        await client.SendAsync(Resp("GET"u8.ToArray(), "bin"u8.ToArray()));
        await client.ExpectAsync("$5\r\na\r\n\0b\r\n");
    }

    [Fact]
    public async Task Inline_and_resp_requests_can_be_mixed_on_one_connection()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.SendAsync("SET a 1\r\n" + RespText("SET", "b", "2") + "GET a\r\n" + RespText("GET", "b"));

        await client.ExpectAsync("+OK\r\n+OK\r\n$1\r\n1\r\n$1\r\n2\r\n");
    }

    [Fact]
    public async Task Ten_thousand_pipelined_commands_in_one_write()
    {
        // Pipelining: one network round trip instead of 10,000. The server parses everything that arrived
        // and answers in order.
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();
        const int count = 10_000;

        var pipeline = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            pipeline.Append(RespText("SET", $"key:{i}", $"{i}"));
        }

        await client.SendAsync(pipeline.ToString());
        await client.ExpectAsync(string.Concat(Enumerable.Repeat("+OK\r\n", count)));

        await client.RoundTripAsync(RespText("GET", "key:9999"), "$4\r\n9999\r\n");
    }

    [Fact]
    public async Task Empty_resp_array_is_ignored()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync("*0\r\n" + RespText("PING"), "+PONG\r\n");
    }

    [Fact]
    public async Task Resp_protocol_error_replies_and_closes()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync("*1\r\n:5\r\n", "-ERR Protocol error: expected '$', got ':'\r\n");

        Assert.True(await client.IsClosedByServerAsync());
    }

    [Fact]
    public async Task Argument_over_the_configured_size_limit_is_rejected()
    {
        await using var server = await TestServer.StartAsync(options => options.MaxBulkLength = 16);
        await using var client = await server.ConnectAsync();

        await client.SendAsync(RespText("SET", "k", new string('x', 17)));

        await client.ExpectAsync($"-{RespRequestParser.InvalidBulkLengthError}\r\n");
        Assert.True(await client.IsClosedByServerAsync());
    }

    [Fact]
    public async Task Large_value_arriving_in_many_reads_is_reassembled()
    {
        // 1 MB value: far bigger than the 4 KB starting buffer, so it arrives over many reads and the
        // connection buffer has to grow.
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();
        string big = new('v', 1024 * 1024);

        await client.RoundTripAsync(RespText("SET", "big", big), "+OK\r\n");
        await client.RoundTripAsync(RespText("STRLEN", "big"), "-ERR unknown command 'STRLEN', with args beginning with: 'big' \r\n");
        await client.RoundTripAsync(RespText("GET", "big"), $"${big.Length}\r\n{big}\r\n");
    }
}
