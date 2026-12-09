using MiniRedis.Protocol;

namespace MiniRedis.Tests.Integration;

/// <summary>End-to-end tests: a real TCP server and real sockets.</summary>
public sealed class ServerTests
{
    [Fact]
    public async Task Ping_over_tcp()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync("PING\r\n", "+PONG\r\n");
    }

    [Fact]
    public async Task Set_then_get()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync("SET greeting \"hello world\"\r\n", "+OK\r\n");
        await client.RoundTripAsync("GET greeting\r\n", "$11\r\nhello world\r\n");
        await client.RoundTripAsync("GET missing\r\n", "$-1\r\n");
    }

    [Fact]
    public async Task Command_sent_one_byte_at_a_time_is_reassembled()
    {
        // Worst-case partial reads: every byte may arrive in its own TCP segment.
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        foreach (char c in "SET k v\r\n")
        {
            await client.SendAsync(c.ToString());
        }

        await client.ExpectAsync("+OK\r\n");
        await client.RoundTripAsync("GET k\r\n", "$1\r\nv\r\n");
    }

    [Fact]
    public async Task Several_commands_in_one_write_get_replies_in_order()
    {
        // Pipelining: the client does not wait for each reply before sending the next command.
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.SendAsync("SET a 1\r\nSET b 2\r\nGET a\r\nGET b\r\n");

        await client.ExpectAsync("+OK\r\n+OK\r\n$1\r\n1\r\n$1\r\n2\r\n");
    }

    [Fact]
    public async Task Blank_lines_are_ignored()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync("\r\n\r\nPING\r\n", "+PONG\r\n");
    }

    [Fact]
    public async Task Many_concurrent_clients_all_get_correct_replies()
    {
        await using var server = await TestServer.StartAsync();
        const int clientCount = 50;

        await Task.WhenAll(Enumerable.Range(0, clientCount).Select(async i =>
        {
            await using var client = await server.ConnectAsync();
            await client.RoundTripAsync($"SET key:{i} value:{i}\r\n", "+OK\r\n");
            string expected = $"value:{i}";
            await client.RoundTripAsync($"GET key:{i}\r\n", $"${expected.Length}\r\n{expected}\r\n");
        }));

        await using var checker = await server.ConnectAsync();
        string allKeys = string.Join(' ', Enumerable.Range(0, clientCount).Select(i => $"key:{i}"));
        await checker.RoundTripAsync($"EXISTS {allKeys}\r\n", $":{clientCount}\r\n");
    }

    [Fact]
    public async Task Command_errors_are_replied_and_the_connection_stays_open()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync("FOO bar\r\n", "-ERR unknown command 'FOO', with args beginning with: 'bar' \r\n");
        await client.RoundTripAsync("PING\r\n", "+PONG\r\n");
    }

    [Fact]
    public async Task Quit_replies_ok_and_closes_the_connection()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync("QUIT\r\n", "+OK\r\n");

        Assert.True(await client.IsClosedByServerAsync());
    }

    [Fact]
    public async Task Protocol_error_replies_and_closes_the_connection()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync("SET k \"unclosed\r\n", $"-{InlineCommandParser.UnbalancedQuotesError}\r\n");

        Assert.True(await client.IsClosedByServerAsync());
    }

    [Fact]
    public async Task Oversized_line_is_rejected_and_the_connection_closed()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.SendAsync(new string('a', InlineCommandParser.MaxLineLength + 100)); // no newline, ever

        await client.ExpectAsync($"-{InlineCommandParser.TooBigError}\r\n");
        Assert.True(await client.IsClosedByServerAsync());
    }

    [Fact]
    public async Task A_client_vanishing_mid_command_does_not_affect_others()
    {
        await using var server = await TestServer.StartAsync();

        await using (var leaver = await server.ConnectAsync())
        {
            await leaver.SendAsync("SET k"); // half a command, then the connection is dropped
        }

        await using var client = await server.ConnectAsync();
        await client.RoundTripAsync("PING\r\n", "+PONG\r\n");
        await client.RoundTripAsync("EXISTS k\r\n", ":0\r\n"); // the half command never ran
    }

    [Fact]
    public async Task Clients_beyond_the_limit_are_refused()
    {
        await using var server = await TestServer.StartAsync(options => options.MaxClients = 1);

        await using var first = await server.ConnectAsync();
        await first.RoundTripAsync("PING\r\n", "+PONG\r\n"); // ensures the first client is registered

        await using var second = await server.ConnectAsync();
        await second.ExpectAsync("-ERR max number of clients reached\r\n");
        Assert.True(await second.IsClosedByServerAsync());
    }

    [Fact]
    public async Task Background_expiry_reclaims_keys_nobody_reads()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.RoundTripAsync("SET temp v PX 50\r\n", "+OK\r\n");

        // No GET: only the background cycle can remove it. Poll the database size (via the executor, which is
        // the only safe way to read it) until it drops to zero, or give up after 5 seconds.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        int count;
        do
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            count = await server.Executor.RunAsync(db => db.Count, TestContext.Current.CancellationToken);
        }
        while (count > 0 && DateTime.UtcNow < deadline);

        Assert.Equal(0, count);
    }
}
