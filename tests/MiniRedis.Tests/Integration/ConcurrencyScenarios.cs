namespace MiniRedis.Tests.Integration;

/// <summary>
/// Concurrency scenarios, written once and run at two sizes: quick (every <c>dotnet test</c>, both execution
/// modes) and large (on demand, <see cref="ConcurrencyStressTests"/>).
/// </summary>
/// <remarks>
/// <para><b>How to test something non-deterministic.</b> We cannot predict the interleaving: it changes on every run.
/// So no assertion depends on it. Each scenario checks an <b>invariant</b>, a fact that must hold for EVERY possible
/// interleaving if commands are atomic, and that a race would break. For example: after 10,000 increments the
/// counter is exactly 10,000.</para>
/// <para><b>Maximizing overlap.</b> All clients connect first, then wait on one start gate, so they really run at the
/// same time instead of one finishing before the next has connected.</para>
/// </remarks>
internal static class ConcurrencyScenarios
{
    /// <summary>Commands are sent in pipelined batches of this size: high load, few round trips.</summary>
    private const int BatchSize = 50;

    /// <summary>
    /// Every client increments one shared counter. Invariant: the final value equals the total number of INCRs,
    /// and the replies are exactly 1..total, each seen once. So every INCR saw a different state, which is
    /// another way of saying that no two of them overlapped.
    /// </summary>
    public static async Task IncrIsAtomicAsync(TestServer server, int clients, int incrementsPerClient)
    {
        long[][] replies = await RunClientsAsync(server, clients, async (_, client) =>
        {
            var seen = new List<long>(incrementsPerClient);
            foreach (var batch in Batches(incrementsPerClient, _ => new[] { "INCR", "counter" }))
            {
                foreach (object? reply in await client.PipelineAsync(batch))
                {
                    seen.Add(Assert.IsType<long>(reply));
                }
            }

            return seen.ToArray();
        });

        int total = clients * incrementsPerClient;
        await using var check = await RespClient.ConnectAsync(server.EndPoint);
        Assert.Equal(total.ToString(), await check.CallAsync("GET", "counter"));

        long[] all = [.. replies.SelectMany(r => r).Order()];
        Assert.Equal(Enumerable.Range(1, total).Select(i => (long)i), all);
    }

    /// <summary>
    /// Every client appends numbered items to one shared list. Invariants: no item is lost or duplicated, and each
    /// client's own items appear in the order it sent them (pipelined commands from one connection run in order,
    /// even while other connections' commands interleave between them).
    /// </summary>
    public static async Task RpushKeepsEveryElementAndEachClientsOrderAsync(TestServer server, int clients, int itemsPerClient)
    {
        await RunClientsAsync(server, clients, async (id, client) =>
        {
            foreach (var batch in Batches(itemsPerClient, n => new[] { "RPUSH", "list", $"{id}:{n}" }))
            {
                Assert.All(await client.PipelineAsync(batch), reply => Assert.IsType<long>(reply));
            }

            return 0;
        });

        await using var check = await RespClient.ConnectAsync(server.EndPoint);
        var items = Assert.IsType<object?[]>(await check.CallAsync("LRANGE", "list", "0", "-1"))
            .Select(item => Assert.IsType<string>(item).Split(':'))
            .ToArray();

        Assert.Equal(clients * itemsPerClient, items.Length);
        for (int id = 0; id < clients; id++)
        {
            int[] mine = [.. items.Where(item => item[0] == id.ToString()).Select(item => int.Parse(item[1]))];
            Assert.Equal(Enumerable.Range(0, itemsPerClient), mine);
        }
    }

    /// <summary>
    /// Every client tries to take the same lock with <c>SET lock name NX</c> at the same moment.
    /// Invariant: exactly one wins, and the lock holds the winner's name.
    /// </summary>
    public static async Task SetNxHasExactlyOneWinnerAsync(TestServer server, int clients)
    {
        object?[] replies = await RunClientsAsync(server, clients,
            (id, client) => client.CallAsync("SET", "lock", $"client-{id}", "NX"));

        int[] winners = [.. Enumerable.Range(0, clients).Where(id => replies[id] is "OK")];
        int winner = Assert.Single(winners);
        Assert.All(replies.Where((_, id) => id != winner), Assert.Null);

        await using var check = await RespClient.ConnectAsync(server.EndPoint);
        Assert.Equal($"client-{winner}", await check.CallAsync("GET", "lock"));
    }

    /// <summary>
    /// Clients hammer a few shared keys with very short TTLs while the active expiry cycle runs as often as
    /// possible. Invariants: no command ever fails (a race inside the expiry data structures would surface as an
    /// internal error or a crash), and once the TTLs pass, active expiry removes every key.
    /// </summary>
    public static async Task ExpiryDoesNotRaceWithCommandsAsync(TestServer server, int clients, int operationsPerClient)
    {
        const int Keys = 20;

        await RunClientsAsync(server, clients, async (id, client) =>
        {
            var random = new Random(1000 + id); // seeded: the same command mix on every run
            var batch = new List<string[]>();
            for (int n = 0; n < operationsPerClient; n++)
            {
                string key = $"k{random.Next(Keys)}";
                batch.Add(random.Next(3) switch
                {
                    0 => ["SET", key, "v", "PX", random.Next(1, 6).ToString()],
                    1 => ["PEXPIRE", key, random.Next(1, 6).ToString()],
                    _ => ["GET", key],
                });

                if (batch.Count == BatchSize || n == operationsPerClient - 1)
                {
                    Assert.All(await client.PipelineAsync(batch), reply => Assert.IsNotType<RespError>(reply));
                    batch.Clear();
                }
            }

            return 0;
        });

        // Every key that exists has a TTL of at most 5 ms, so active expiry alone must empty the keyspace.
        // Nobody reads the keys any more, so lazy expiry cannot help: this checks the background cycle.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        int remaining;
        while ((remaining = await server.Executor.RunAsync(db => db.Count, TestContext.Current.CancellationToken)) > 0
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, remaining);
    }

    /// <summary>
    /// Connects all clients, releases them at the same moment, and returns each client's result (by client id).
    /// </summary>
    public static async Task<T[]> RunClientsAsync<T>(TestServer server, int clients, Func<int, RespClient, Task<T>> work)
    {
        var connected = await Task.WhenAll(Enumerable.Range(0, clients).Select(_ => RespClient.ConnectAsync(server.EndPoint)));
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            // Task.Run: each client loop starts on its own thread-pool thread, not one after another on the test's.
            var running = connected.Select((client, id) => Task.Run(async () =>
            {
                await startGate.Task;
                return await work(id, client);
            })).ToArray();

            startGate.SetResult();
            return await Task.WhenAll(running);
        }
        finally
        {
            foreach (var client in connected)
            {
                await client.DisposeAsync();
            }
        }
    }

    private static IEnumerable<List<string[]>> Batches(int count, Func<int, string[]> command)
    {
        for (int start = 0; start < count; start += BatchSize)
        {
            yield return [.. Enumerable.Range(start, Math.Min(BatchSize, count - start)).Select(command)];
        }
    }
}
