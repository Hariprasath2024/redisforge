using MiniRedis.Server;

namespace MiniRedis.Tests.Integration;

/// <summary>
/// Proves "every command is atomic with respect to every other command" (ARCHITECTURE.md §1), for BOTH execution
/// modes (ADR-014). Sizes are small so the default test run stays fast; see <see cref="ConcurrencyStressTests"/>.
/// </summary>
public sealed class ConcurrencyTests
{
    public static TheoryData<ExecutionMode> Modes => [ExecutionMode.Channel, ExecutionMode.Lock];

    [Theory]
    [InlineData(ExecutionMode.Channel, typeof(ChannelCommandExecutor))]
    [InlineData(ExecutionMode.Lock, typeof(LockCommandExecutor))]
    public async Task Execution_mode_setting_selects_the_executor(ExecutionMode mode, Type expected)
    {
        // Without this, every "Lock" test below could silently be running the channel executor.
        await using var server = await TestServer.StartAsync(o => o.ExecutionMode = mode);
        Assert.IsType(expected, server.Executor);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Incr_is_atomic_under_concurrent_clients(ExecutionMode mode)
    {
        await using var server = await TestServer.StartAsync(o => o.ExecutionMode = mode);
        await ConcurrencyScenarios.IncrIsAtomicAsync(server, clients: 20, incrementsPerClient: 500);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Rpush_keeps_every_element_and_each_clients_order(ExecutionMode mode)
    {
        await using var server = await TestServer.StartAsync(o => o.ExecutionMode = mode);
        await ConcurrencyScenarios.RpushKeepsEveryElementAndEachClientsOrderAsync(server, clients: 20, itemsPerClient: 250);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Set_nx_has_exactly_one_winner(ExecutionMode mode)
    {
        await using var server = await TestServer.StartAsync(o => o.ExecutionMode = mode);
        await ConcurrencyScenarios.SetNxHasExactlyOneWinnerAsync(server, clients: 50);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Expiry_cycle_does_not_race_with_commands(ExecutionMode mode)
    {
        await using var server = await TestServer.StartAsync(o =>
        {
            o.ExecutionMode = mode;
            o.ExpiryCycleIntervalMs = 1; // as often as the timer allows: maximum overlap with commands
        });
        await ConcurrencyScenarios.ExpiryDoesNotRaceWithCommandsAsync(server, clients: 10, operationsPerClient: 300);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task A_client_that_stops_reading_does_not_block_other_clients(ExecutionMode mode)
    {
        await using var server = await TestServer.StartAsync(o => o.ExecutionMode = mode);
        await using var slow = await RespClient.ConnectAsync(server.EndPoint);
        await using var fast = await RespClient.ConnectAsync(server.EndPoint);

        // 300 × 100 KB = 30 MB of replies, far more than the socket buffers hold. The slow client never reads,
        // so the server's write to it stalls. That must stall ONLY the slow client's own connection task.
        await slow.CallAsync("SET", "big", new string('x', 100 * 1024));
        await slow.SendWithoutReadingAsync([.. Enumerable.Repeat(new[] { "GET", "big" }, 300)]);

        for (int i = 0; i < 100; i++)
        {
            Assert.Equal("PONG", await fast.CallAsync("PING"));
        }

        Assert.Equal(1L, await fast.CallAsync("INCR", "still-working"));
    }

    [Fact]
    public async Task A_full_queue_makes_clients_wait_instead_of_failing()
    {
        // Capacity 1: almost every enqueue finds the queue full and must wait (backpressure).
        await using var server = await TestServer.StartAsync(o =>
        {
            o.ExecutionMode = ExecutionMode.Channel;
            o.CommandQueueCapacity = 1;
        });

        await ConcurrencyScenarios.IncrIsAtomicAsync(server, clients: 20, incrementsPerClient: 200);
    }

    /// <summary>
    /// A race is just a bad interleaving. Instead of hoping it happens, we force it with two clients and explicit
    /// steps. Each client's GET-then-SET is correct on its own; together they lose an update.
    /// </summary>
    [Fact]
    public async Task Get_then_set_from_clients_loses_an_update_but_incr_does_not()
    {
        await using var server = await TestServer.StartAsync();
        await using var a = await RespClient.ConnectAsync(server.EndPoint);
        await using var b = await RespClient.ConnectAsync(server.EndPoint);
        await a.CallAsync("SET", "counter", "0");

        // Read-modify-write split across round trips: the server cannot know the two commands belong together.
        string readByA = (string)(await a.CallAsync("GET", "counter"))!;  // A reads 0
        string readByB = (string)(await b.CallAsync("GET", "counter"))!;  // B reads 0
        await a.CallAsync("SET", "counter", (int.Parse(readByA) + 1).ToString()); // A writes 1
        await b.CallAsync("SET", "counter", (int.Parse(readByB) + 1).ToString()); // B writes 1: A's update is lost

        Assert.Equal("1", await a.CallAsync("GET", "counter")); // two increments, but the counter only moved by 1

        // The same two increments as single commands: read, add and write happen in ONE executor turn.
        await a.CallAsync("SET", "counter", "0");
        await a.CallAsync("INCR", "counter");
        await b.CallAsync("INCR", "counter");

        Assert.Equal("2", await a.CallAsync("GET", "counter"));
    }

    /// <summary>The check-then-act version of the same bug, and why <c>SET NX</c> exists.</summary>
    [Fact]
    public async Task Exists_then_set_lets_two_clients_take_the_lock_but_set_nx_does_not()
    {
        await using var server = await TestServer.StartAsync();
        await using var a = await RespClient.ConnectAsync(server.EndPoint);
        await using var b = await RespClient.ConnectAsync(server.EndPoint);

        // Check, then act, in two round trips: between them the answer can become wrong.
        Assert.Equal(0L, await a.CallAsync("EXISTS", "lock")); // A: free!
        Assert.Equal(0L, await b.CallAsync("EXISTS", "lock")); // B: free!
        Assert.Equal("OK", await a.CallAsync("SET", "lock", "a"));
        Assert.Equal("OK", await b.CallAsync("SET", "lock", "b")); // both now believe they hold the lock

        // Check and act in ONE command: the second client is refused.
        await a.CallAsync("DEL", "lock");
        Assert.Equal("OK", await a.CallAsync("SET", "lock", "a", "NX"));
        Assert.Null(await b.CallAsync("SET", "lock", "b", "NX"));
        Assert.Equal("a", await b.CallAsync("GET", "lock"));
    }
}

/// <summary>
/// The same scenarios at 10× the size. Not part of the default run; run them with:
/// <c>dotnet test --filter-trait "Category=Stress" --explicit only</c>.
/// </summary>
[Trait("Category", "Stress")]
public sealed class ConcurrencyStressTests
{
    public static TheoryData<ExecutionMode> Modes => ConcurrencyTests.Modes;

    [Theory(Explicit = true)]
    [MemberData(nameof(Modes))]
    public async Task Incr_is_atomic_under_heavy_load(ExecutionMode mode)
    {
        await using var server = await TestServer.StartAsync(o => o.ExecutionMode = mode);
        await ConcurrencyScenarios.IncrIsAtomicAsync(server, clients: 100, incrementsPerClient: 2_000);
    }

    [Theory(Explicit = true)]
    [MemberData(nameof(Modes))]
    public async Task Rpush_order_holds_under_heavy_load(ExecutionMode mode)
    {
        await using var server = await TestServer.StartAsync(o => o.ExecutionMode = mode);
        await ConcurrencyScenarios.RpushKeepsEveryElementAndEachClientsOrderAsync(server, clients: 100, itemsPerClient: 1_000);
    }

    [Theory(Explicit = true)]
    [MemberData(nameof(Modes))]
    public async Task Set_nx_has_one_winner_among_many(ExecutionMode mode)
    {
        await using var server = await TestServer.StartAsync(o => o.ExecutionMode = mode);
        await ConcurrencyScenarios.SetNxHasExactlyOneWinnerAsync(server, clients: 500);
    }

    [Theory(Explicit = true)]
    [MemberData(nameof(Modes))]
    public async Task Expiry_does_not_race_under_heavy_load(ExecutionMode mode)
    {
        await using var server = await TestServer.StartAsync(o =>
        {
            o.ExecutionMode = mode;
            o.ExpiryCycleIntervalMs = 1;
        });
        await ConcurrencyScenarios.ExpiryDoesNotRaceWithCommandsAsync(server, clients: 50, operationsPerClient: 3_000);
    }
}
