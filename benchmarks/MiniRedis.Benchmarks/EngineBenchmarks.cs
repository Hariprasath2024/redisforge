using System.Text;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MiniRedis.Core;
using MiniRedis.Core.Commands;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;
using MiniRedis.Persistence;
using MiniRedis.Server;

namespace MiniRedis.Benchmarks;

/// <summary>Command lookup + execution on one thread: no network, no hand-off. The engine's upper limit.</summary>
[MemoryDiagnoser]
public class DispatcherBenchmarks
{
    private readonly CommandDispatcher _dispatcher = new(BuiltInCommands.All);
    private readonly Database _db = new();
    private readonly byte[][] _get = Args("GET", "key:00000001");
    private readonly byte[][] _set = Args("SET", "key:00000001", new string('x', 64));
    private readonly byte[][] _incr = Args("INCR", "counter");

    [GlobalSetup]
    public void Setup()
    {
        for (int i = 0; i < 100_000; i++)
        {
            _dispatcher.Execute(_db, Args("SET", $"key:{i:D8}", new string('x', 64)));
        }
    }

    [Benchmark]
    public Reply Get() => _dispatcher.Execute(_db, _get);

    [Benchmark]
    public Reply Set() => _dispatcher.Execute(_db, _set);

    [Benchmark]
    public Reply Incr() => _dispatcher.Execute(_db, _incr);

    internal static byte[][] Args(params string[] arguments) => [.. arguments.Select(Encoding.ASCII.GetBytes)];
}

/// <summary>
/// The cost of getting exclusive access (ADR-014): the same GET through each executor, with different numbers of
/// concurrent callers. The result is the time per command.
/// </summary>
[MemoryDiagnoser]
public class ExecutorBenchmarks
{
    private const int TotalCommands = 64 * 1024; // divisible by every Callers × BatchSize combination

    private readonly byte[][] _get = DispatcherBenchmarks.Args("GET", "key");
    private ICommandExecutor _executor = null!;

    [Params(ExecutionMode.Channel, ExecutionMode.Lock)]
    public ExecutionMode Mode { get; set; }

    [Params(1, 8, 64)]
    public int Callers { get; set; }

    /// <summary>Commands per hand-off: 1 = no pipelining.</summary>
    [Params(1, 16)]
    public int BatchSize { get; set; }

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _executor = Mode == ExecutionMode.Lock
            ? new LockCommandExecutor(TimeProvider.System, NullLogger<LockCommandExecutor>.Instance)
            : new ChannelCommandExecutor(
                Options.Create(new ServerOptions()), TimeProvider.System, NullLogger<ChannelCommandExecutor>.Instance);

        if (_executor is IHostedService hosted)
        {
            await hosted.StartAsync(CancellationToken.None);
        }

        var setup = new CommandBatch();
        setup.Add(DispatcherBenchmarks.Args("SET", "key", "value"));
        await _executor.ExecuteBatchAsync(setup, CancellationToken.None);
    }

    [GlobalCleanup]
    public async Task CleanupAsync()
    {
        if (_executor is IHostedService hosted)
        {
            await hosted.StopAsync(CancellationToken.None);
        }
    }

    [Benchmark(OperationsPerInvoke = TotalCommands)]
    public Task Execute_get() => Task.WhenAll(Enumerable.Range(0, Callers).Select(_ => Task.Run(async () =>
    {
        var batch = new CommandBatch();
        for (int i = 0; i < TotalCommands / Callers / BatchSize; i++)
        {
            for (int j = 0; j < BatchSize; j++)
            {
                batch.Add(_get);
            }

            await _executor.ExecuteBatchAsync(batch, CancellationToken.None);
            batch.Clear();
        }
    })));
}

/// <summary>Serialization runs on the executor, so this is exactly how long clients wait during a save (ADR-015).</summary>
[MemoryDiagnoser]
public class SnapshotBenchmarks
{
    private readonly Database _db = new();

    [Params(10_000, 100_000, 1_000_000)]
    public int Keys { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        for (int i = 0; i < Keys; i++)
        {
            _db.Set(RedisKey.FromString($"key:{i:D8}"), new RedisString(new byte[64]));
        }
    }

    [Benchmark]
    public long Serialize()
    {
        using var content = SnapshotWriter.Serialize(_db);
        return content.Length;
    }
}
