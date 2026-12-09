using System.Text;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Strings;

/// <summary>
/// <c>SET key value [NX | XX]</c>. Average O(1).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>NX</c>: only set if the key does <b>not</b> exist.</item>
/// <item><c>XX</c>: only set if the key <b>already</b> exists.</item>
/// <item>Returns <c>OK</c> if the value was set, or null if a condition prevented it.</item>
/// <item>Overwrites a value of <b>any</b> type (a list becomes a string). This matches Redis.</item>
/// </list>
/// <c>EX</c>, <c>PX</c> and <c>KEEPTTL</c> arrive in Phase 3. <c>GET</c> and <c>EXAT</c> are not planned.
/// </remarks>
public sealed class SetCommand : ICommand
{
    public string Name => "SET";

    public int Arity => -3;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        bool onlyIfMissing = false; // NX
        bool onlyIfExists = false;  // XX

        // Options start after "SET key value". Options are case-insensitive ASCII.
        // Comparing bytes directly avoids allocating a string per option.
        for (int i = 3; i < args.Length; i++)
        {
            ReadOnlySpan<byte> option = args[i];

            if (Ascii.EqualsIgnoreCase(option, "NX"u8))
            {
                onlyIfMissing = true;
            }
            else if (Ascii.EqualsIgnoreCase(option, "XX"u8))
            {
                onlyIfExists = true;
            }
            else
            {
                return ErrorReply.Syntax;
            }
        }

        if (onlyIfMissing && onlyIfExists)
        {
            return ErrorReply.Syntax;
        }

        var key = RedisKey.From(args[1]);

        if (onlyIfMissing || onlyIfExists)
        {
            bool exists = db.ContainsKey(key);
            if ((onlyIfMissing && exists) || (onlyIfExists && !exists))
            {
                return NullReply.Instance;
            }
        }

        // The value array is stored without copying (see RedisString remarks on ownership).
        db.Set(key, new RedisString(args[2]));
        return Reply.Ok;
    }
}
