using MiniRedis.Core.Replies;

namespace MiniRedis.Server;

/// <summary>
/// Commands from one connection that the executor runs in a single turn, and their replies in the same order (ADR-016).
/// </summary>
/// <remarks>
/// <para><b>Why batch?</b> Handing work to the executor costs several times more than running a small command. A
/// pipelined client sends many commands in one packet, so one hand-off can carry all of them.</para>
/// <para><b>Ownership.</b> The connection fills the batch, hands it over, and must not touch it until the returned
/// task completes. Then it reads the replies and reuses the object. So no locking is needed here.</para>
/// </remarks>
public sealed class CommandBatch
{
    /// <summary>
    /// Upper limit per turn. Without it, one client pipelining 100,000 commands would make every other client wait
    /// for all of them (head-of-line blocking).
    /// </summary>
    public const int MaxCommands = 128;

    private readonly List<byte[][]> _commands = [];
    private readonly List<Reply> _replies = [];

    public int Count => _commands.Count;

    public bool IsFull => _commands.Count >= MaxCommands;

    /// <summary>One reply per command, in command order, once the batch has been executed.</summary>
    public IReadOnlyList<Reply> Replies => _replies;

    public void Add(byte[][] arguments) => _commands.Add(arguments);

    /// <summary>Forgets commands and replies (so the GC can reclaim them) but keeps the lists' capacity.</summary>
    public void Clear()
    {
        _commands.Clear();
        _replies.Clear();
    }

    /// <summary>Called by the executor, with exclusive access to the database.</summary>
    internal void Run(Func<byte[][], Reply> execute)
    {
        foreach (byte[][] arguments in _commands)
        {
            _replies.Add(execute(arguments));
        }
    }
}
