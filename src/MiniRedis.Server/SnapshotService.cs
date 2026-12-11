using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniRedis.Persistence;

namespace MiniRedis.Server;

/// <summary>Outcome of a <c>SAVE</c>.</summary>
public enum SaveStatus
{
    Saved,
    AlreadyInProgress,
    Failed,
}

/// <summary>
/// Owns the snapshot lifecycle: load on startup, periodic background saves, <c>SAVE</c>/<c>BGSAVE</c>, and a final
/// save on shutdown (ADR-015).
/// </summary>
/// <remarks>
/// <para><b>How one save works</b> (option B of the Phase 7 briefing):</para>
/// <code>
/// executor work item (clients wait)      background (clients served normally)
/// ─────────────────────────────────      ──────────────────────────────────────
/// serialize database → memory buffer ──► write .tmp → fsync → rename → done
/// capture ChangeCount
/// </code>
/// <para>The serialization runs as ONE executor work item, so it is a consistent point in time. The slow part, the
/// disk, runs after the executor has moved on.</para>
/// <para><b>One save at a time.</b> <see cref="_saveGate"/> is a <see cref="SemaphoreSlim"/> with one slot, used with
/// <c>Wait(0)</c> ("take it if free, never wait"). Two saves at once would write the same .tmp file.</para>
/// <para><b>Lifecycle and ordering.</b> The host starts services in registration order and stops them in reverse:</para>
/// <code>
/// start: executor → SnapshotService.StartAsync (LOAD, awaited) → TcpServer accepts clients → expiry
/// stop:  expiry → TcpServer (all clients gone) → SnapshotService.StopAsync (FINAL SAVE) → executor
/// </code>
/// <para>So the snapshot is loaded before the first client can connect, and the final save sees every write and
/// still has a running executor to serialize with.</para>
/// </remarks>
public sealed class SnapshotService(
    ICommandExecutor executor,
    IOptions<ServerOptions> options,
    TimeProvider timeProvider,
    ILogger<SnapshotService> logger) : BackgroundService
{
    private readonly ServerOptions _settings = options.Value;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private Task _backgroundSave = Task.CompletedTask;
    private long _changeCountAtLastSave;
    private long _lastSaveUnixSeconds;

    /// <summary>Absolute path of the snapshot file.</summary>
    public string SnapshotPath { get; } =
        Path.GetFullPath(Path.Combine(options.Value.DataDirectory, options.Value.SnapshotFileName));

    /// <summary>Unix time of the last successful save, or of startup (as in Redis <c>LASTSAVE</c>).</summary>
    public long LastSaveUnixSeconds => Interlocked.Read(ref _lastSaveUnixSeconds);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        await base.StartAsync(cancellationToken); // starts ExecuteAsync: the periodic loop
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken); // stops the periodic loop
        await _backgroundSave;                   // never leave a half-done background save behind

        if (_settings.SaveOnShutdown && await ChangesSinceLastSaveAsync() > 0)
        {
            logger.LogInformation("Saving the final snapshot before shutdown");
            await SaveAsync(CancellationToken.None);
        }
    }

    /// <summary><c>SAVE</c>: saves now and completes once the file is durable on disk.</summary>
    public async Task<SaveStatus> SaveAsync(CancellationToken cancellationToken)
    {
        if (!await _saveGate.WaitAsync(0, cancellationToken))
        {
            return SaveStatus.AlreadyInProgress;
        }

        try
        {
            await SaveCoreAsync(cancellationToken);
            return SaveStatus.Saved;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Snapshot to {Path} failed", SnapshotPath);
            return SaveStatus.Failed;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    /// <summary><c>BGSAVE</c>: starts a save and returns at once. <c>false</c> if a save is already running.</summary>
    public bool TryStartBackgroundSave()
    {
        if (!_saveGate.Wait(0))
        {
            return false;
        }

        _backgroundSave = Task.Run(async () =>
        {
            try
            {
                await SaveCoreAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                // Nobody awaits a background save's result, so it must log its own failure.
                logger.LogError(ex, "Background snapshot to {Path} failed", SnapshotPath);
            }
            finally
            {
                _saveGate.Release();
            }
        });

        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_settings.SnapshotIntervalSeconds <= 0)
        {
            return; // periodic snapshots are off
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_settings.SnapshotIntervalSeconds), timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                long changes = await ChangesSinceLastSaveAsync();
                if (changes >= _settings.SnapshotMinChanges && TryStartBackgroundSave())
                {
                    logger.LogInformation("{Changes} changes since the last snapshot: background save started", changes);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        Snapshot? snapshot;
        try
        {
            snapshot = SnapshotFile.TryRead(SnapshotPath);
        }
        catch (SnapshotCorruptedException ex)
        {
            // Refuse to start (Redis does the same). Starting empty would be worse: the next save would REPLACE the
            // damaged file with an empty one, destroying data that might still be recoverable.
            logger.LogCritical(
                "Snapshot {Path} is damaged: {Reason} Refusing to start. Move the file away to start with an empty " +
                "database, or restore a backup.",
                SnapshotPath,
                ex.Message);
            throw;
        }

        Interlocked.Exchange(ref _lastSaveUnixSeconds, timeProvider.GetUtcNow().ToUnixTimeSeconds());

        if (snapshot is null)
        {
            logger.LogInformation("No snapshot at {Path}: starting with an empty database", SnapshotPath);
            return;
        }

        var (loaded, expired) = await executor.RunAsync(snapshot.LoadInto, cancellationToken);
        _changeCountAtLastSave = await executor.RunAsync(db => db.ChangeCount, cancellationToken);
        logger.LogInformation(
            "Loaded {Loaded} keys from {Path} in {Elapsed} ms ({Expired} expired while the server was down)",
            loaded,
            SnapshotPath,
            stopwatch.ElapsedMilliseconds,
            expired);
    }

    private async Task<long> ChangesSinceLastSaveAsync() =>
        await executor.RunAsync(db => db.ChangeCount, CancellationToken.None) - Interlocked.Read(ref _changeCountAtLastSave);

    /// <summary>Callers must hold <see cref="_saveGate"/>.</summary>
    private async Task SaveCoreAsync(CancellationToken cancellationToken)
    {
        var total = Stopwatch.StartNew();

        // Step 1, on the executor: clients wait only for this in-memory serialization.
        // CancellationToken.None: once the buffer exists we must receive it, or its pooled memory would leak.
        var (content, changeCount, keys) = await executor.RunAsync(
            db => (SnapshotWriter.Serialize(db), db.ChangeCount, db.Count),
            CancellationToken.None);
        long blockedMs = total.ElapsedMilliseconds;

        // Step 2, in the background: temp file, fsync, atomic rename.
        long bytes = content.Length;
        using (content)
        {
            await SnapshotFile.WriteAtomicallyAsync(SnapshotPath, content, cancellationToken);
        }

        // The count captured in step 1, NOT the current one: writes made during step 2 are not in the file.
        Interlocked.Exchange(ref _changeCountAtLastSave, changeCount);
        Interlocked.Exchange(ref _lastSaveUnixSeconds, timeProvider.GetUtcNow().ToUnixTimeSeconds());

        logger.LogInformation(
            "Snapshot saved to {Path}: {Keys} keys, {Bytes} bytes in {TotalMs} ms (clients blocked for {BlockedMs} ms)",
            SnapshotPath,
            keys,
            bytes,
            total.ElapsedMilliseconds,
            blockedMs);
    }

    public override void Dispose()
    {
        _saveGate.Dispose();
        base.Dispose();
    }
}
