namespace MiniRedis.Server;

/// <summary>
/// Server settings, bound from the <c>MiniRedis</c> configuration section
/// (appsettings.json, environment variables such as <c>MiniRedis__Port=6380</c>, or <c>--MiniRedis:Port 6380</c>).
/// </summary>
public sealed class ServerOptions
{
    public const string SectionName = "MiniRedis";

    /// <summary>
    /// Interface to listen on. Loopback by default: there is no authentication, so the server must not be
    /// reachable from other machines unless you choose that explicitly (e.g. <c>0.0.0.0</c> inside Docker).
    /// </summary>
    public string BindAddress { get; set; } = "127.0.0.1";

    /// <summary>TCP port. 6379 is the standard Redis port. 0 lets the OS pick a free port (used by tests).</summary>
    public int Port { get; set; } = 6379;

    /// <summary>Connections beyond this are refused with an error (Redis <c>maxclients</c>).</summary>
    public int MaxClients { get; set; } = 10_000;

    /// <summary>
    /// Capacity of the queue in front of the executor, in work items (a pipelined batch is one item). When full, connections wait to enqueue: backpressure
    /// instead of unbounded memory growth.
    /// </summary>
    public int CommandQueueCapacity { get; set; } = 10_000;

    /// <summary>
    /// <c>Channel</c> (default): one executor loop runs every command. <c>Lock</c>: each connection runs its command
    /// inside a global lock. An experiment for comparison (ADR-014); <see cref="CommandQueueCapacity"/> applies to
    /// <c>Channel</c> only.
    /// </summary>
    public ExecutionMode ExecutionMode { get; set; } = ExecutionMode.Channel;

    /// <summary>Largest single argument a client may send (Redis <c>proto-max-bulk-len</c>, 512 MB).</summary>
    public int MaxBulkLength { get; set; } = 512 * 1024 * 1024;

    /// <summary>Most arguments in one command, including the command name.</summary>
    public int MaxArguments { get; set; } = 1024 * 1024;

    /// <summary>How often the active expiry cycle runs (Redis runs it 10 times per second).</summary>
    public int ExpiryCycleIntervalMs { get; set; } = 100;

    /// <summary>Maximum expiry-heap entries examined per cycle, which bounds how long one cycle blocks commands.</summary>
    public int ExpiryCycleBudget { get; set; } = 200;

    /// <summary>
    /// Folder for the snapshot file (Redis <c>dir</c>). A relative path is resolved against the current working
    /// directory, as in Redis. Created on the first save.
    /// </summary>
    public string DataDirectory { get; set; } = "data";

    /// <summary>Snapshot file name inside <see cref="DataDirectory"/> (Redis <c>dbfilename</c>).</summary>
    public string SnapshotFileName { get; set; } = "dump.mrdb";

    /// <summary>
    /// How often to check whether a background snapshot is due, in seconds. 0 turns periodic snapshots off.
    /// Together with <see cref="SnapshotMinChanges"/> this is a simplified Redis <c>save 60 1</c> rule.
    /// </summary>
    public int SnapshotIntervalSeconds { get; set; } = 60;

    /// <summary>A periodic snapshot is taken only if at least this many write commands ran since the last one.</summary>
    public int SnapshotMinChanges { get; set; } = 1;

    /// <summary>Save a final snapshot during graceful shutdown (Ctrl+C, <c>docker stop</c>).</summary>
    public bool SaveOnShutdown { get; set; } = true;
}
