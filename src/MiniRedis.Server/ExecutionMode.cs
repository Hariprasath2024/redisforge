namespace MiniRedis.Server;

/// <summary>How commands get exclusive access to the database (ADR-014).</summary>
public enum ExecutionMode
{
    /// <summary>One loop runs queued commands one by one (<see cref="ChannelCommandExecutor"/>). The default.</summary>
    Channel,

    /// <summary>Each connection runs its own command inside one global lock (<see cref="LockCommandExecutor"/>).</summary>
    Lock,
}
