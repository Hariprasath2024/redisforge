using MiniRedis.Core.Matching;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Keys;

/// <summary>
/// <c>KEYS pattern</c>: all keys matching a glob pattern, in no particular order.
/// </summary>
/// <remarks>
/// O(N) over the <b>whole</b> keyspace, whatever the pattern. With a single executor (ADR-002),
/// every other client waits while this runs. That is why Redis warns never to use <c>KEYS</c> in
/// production (it offers <c>SCAN</c> instead, which is out of scope here).
/// </remarks>
public sealed class KeysCommand : ICommand
{
    public string Name => "KEYS";

    public int Arity => 2;


    public bool IsWrite => false;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        ReadOnlySpan<byte> pattern = args[1];
        var matches = new List<Reply>();

        foreach (var key in db.Keys)
        {
            if (GlobMatcher.IsMatch(pattern, key.Span))
            {
                // ToArray copies, so the reply can never alias the key's private bytes.
                matches.Add(new BulkStringReply(key.ToArray()));
            }
        }

        return new ArrayReply(matches);
    }
}
