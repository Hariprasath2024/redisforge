using System.Diagnostics;

namespace MiniRedis.LoadTest;

/// <param name="Requests">Commands completed in the measured period.</param>
/// <param name="Seconds">Length of the measured period.</param>
/// <param name="Latency">Closed loop: send → reply. Open loop: INTENDED send time → reply.</param>
/// <param name="ServiceTime">Always actual send → reply. In open loop, comparing it with Latency shows coordinated omission.</param>
/// <param name="Errors">Error replies, including during warm-up.</param>
public sealed record LoadResult(long Requests, double Seconds, LatencyHistogram Latency, LatencyHistogram ServiceTime, long Errors)
{
    public double RequestsPerSecond => Requests / Seconds;
}

/// <summary>Runs the load: fill, warm up, measure.</summary>
/// <remarks>
/// <para><b>Closed loop</b> (default): each connection sends the next batch when the previous reply arrives. Measures
/// the maximum throughput. But if the server freezes, the clients stop sending too, so the freeze produces only one
/// slow sample per connection: the requests that WOULD have been sent are never counted. This is
/// <b>coordinated omission</b>: the load generator and the server "cooperate" to hide the bad period.</para>
/// <para><b>Open loop</b> (<c>--rate</c>): every batch has an intended send time fixed in advance. Latency is measured
/// from that time, so batches that had to wait behind a freeze report their waiting time, as a real user who
/// clicked at that moment would have experienced it. (This is the wrk2 method.)</para>
/// </remarks>
public static class LoadRunner
{
    private static readonly double NanosecondsPerTick = 1e9 / Stopwatch.Frequency;

    public static async Task<LoadResult> RunAsync(LoadOptions options)
    {
        if (!options.SkipFill && options.Mix is not ("ping" or "incr"))
        {
            await FillAsync(options);
        }

        var connections = new LoadConnection[options.Connections];
        for (int i = 0; i < connections.Length; i++)
        {
            connections[i] = await LoadConnection.ConnectAsync(options.Host, options.Port, options.ValueSize);
        }

        long start = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 10; // 100 ms for all tasks to get ready
        long measureFrom = start + (long)(options.WarmupSeconds * Stopwatch.Frequency);
        long end = measureFrom + (long)(options.DurationSeconds * Stopwatch.Frequency);

        using var pacer = options.Rate > 0 ? new Pacer(options, start, end) : null;
        Task bgsave = TriggerBgsaveAsync(options, measureFrom);

        var workers = connections.Select((connection, id) => Task.Run(() =>
            RunConnectionAsync(connection, id, options, start, measureFrom, end, pacer))).ToArray();
        pacer?.Start();

        var results = await Task.WhenAll(workers);
        await bgsave;

        var latency = new LatencyHistogram();
        var serviceTime = new LatencyHistogram();
        foreach (var (connectionLatency, connectionServiceTime) in results)
        {
            latency.Add(connectionLatency);
            serviceTime.Add(connectionServiceTime);
        }

        long errors = connections.Sum(c => c.Errors);
        foreach (var connection in connections)
        {
            connection.Dispose();
        }

        return new LoadResult(latency.Count * options.Pipeline, options.DurationSeconds, latency, serviceTime, errors);
    }

    private static async Task<(LatencyHistogram Latency, LatencyHistogram ServiceTime)> RunConnectionAsync(
        LoadConnection connection, int id, LoadOptions options, long start, long measureFrom, long end, Pacer? pacer)
    {
        var latency = new LatencyHistogram();
        var serviceTime = new LatencyHistogram();
        var random = new Random(id); // seeded: every run sends the same commands

        for (long n = 0; ; n++)
        {
            long intended = 0;
            if (pacer is not null)
            {
                intended = pacer.IntendedTime(id, n);
                if (intended >= end)
                {
                    break;
                }

                await pacer.WaitForTurnAsync(id);
            }

            connection.BeginRequest();
            for (int i = 0; i < options.Pipeline; i++)
            {
                AddCommand(connection, random, options);
            }

            long sent = Stopwatch.GetTimestamp();
            if (pacer is null && sent >= end)
            {
                break;
            }

            await connection.SendAndReceiveAsync(options.Pipeline);
            long done = Stopwatch.GetTimestamp();

            // Open loop: select by INTENDED time, so batches delayed past the end still count. Dropping them would
            // be coordinated omission again. Closed loop: count what completed inside the measured period.
            bool measured = pacer is not null ? intended >= measureFrom : done >= measureFrom && done < end;
            if (measured)
            {
                serviceTime.Record((long)((done - sent) * NanosecondsPerTick));
                latency.Record((long)((done - (pacer is not null ? intended : sent)) * NanosecondsPerTick));
            }
        }

        return (latency, serviceTime);
    }

    private static void AddCommand(LoadConnection connection, Random random, LoadOptions options)
    {
        int key = random.Next(options.Keys);
        switch (options.Mix)
        {
            case "ping":
                connection.AddPing();
                break;
            case "get":
                connection.AddGet(key);
                break;
            case "set":
                connection.AddSet(key);
                break;
            case "incr":
                connection.AddIncr(key);
                break;
            default:
                if (random.Next(100) < 80)
                {
                    connection.AddGet(key);
                }
                else
                {
                    connection.AddSet(key);
                }

                break;
        }
    }

    private static async Task FillAsync(LoadOptions options)
    {
        const int Batch = 500;
        using var connection = await LoadConnection.ConnectAsync(options.Host, options.Port, options.ValueSize);
        for (int key = 0; key < options.Keys; key += Batch)
        {
            int count = Math.Min(Batch, options.Keys - key);
            connection.BeginRequest();
            for (int i = 0; i < count; i++)
            {
                connection.AddSet(key + i);
            }

            await connection.SendAndReceiveAsync(count);
        }
    }

    private static async Task TriggerBgsaveAsync(LoadOptions options, long measureFrom)
    {
        if (options.BgsaveAtSeconds <= 0)
        {
            return;
        }

        using var connection = await LoadConnection.ConnectAsync(options.Host, options.Port, 0);
        long at = measureFrom + (long)(options.BgsaveAtSeconds * Stopwatch.Frequency);
        await Task.Delay(Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), at));
        connection.BeginRequest();
        connection.AddSimple("BGSAVE");
        await connection.SendAndReceiveAsync(1);
        if (connection.Errors > 0)
        {
            throw new InvalidOperationException("BGSAVE was refused.");
        }
    }

    /// <summary>
    /// Releases each connection at its intended times. One dedicated thread spins on the clock, because timers on
    /// Windows tick only about every 15 ms, which would add up to 15 ms of fake latency to every request.
    /// </summary>
    private sealed class Pacer : IDisposable
    {
        private readonly SemaphoreSlim[] _turns;
        private readonly double _ticksPerBatch;
        private readonly long _start;
        private readonly long _end;
        private readonly Thread _thread;

        public Pacer(LoadOptions options, long start, long end)
        {
            _turns = [.. Enumerable.Range(0, options.Connections).Select(_ => new SemaphoreSlim(0))];
            _ticksPerBatch = Stopwatch.Frequency * (double)options.Pipeline / options.Rate;
            _start = start;
            _end = end;
            _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "pacer" };
        }

        public void Start() => _thread.Start();

        /// <summary>The n-th batch of a connection. Batches are dealt to connections in turn, evenly spaced.</summary>
        public long IntendedTime(int connection, long n) =>
            _start + (long)((n * _turns.Length + connection) * _ticksPerBatch);

        public Task WaitForTurnAsync(int connection) => _turns[connection].WaitAsync();

        public void Dispose()
        {
            _thread.Join();
            foreach (var turn in _turns)
            {
                turn.Dispose();
            }
        }

        private void Run()
        {
            for (long batch = 0; ; batch++)
            {
                long due = _start + (long)(batch * _ticksPerBatch);
                if (due >= _end)
                {
                    return;
                }

                while (Stopwatch.GetTimestamp() < due)
                {
                    Thread.SpinWait(20);
                }

                _turns[batch % _turns.Length].Release();
            }
        }
    }
}
