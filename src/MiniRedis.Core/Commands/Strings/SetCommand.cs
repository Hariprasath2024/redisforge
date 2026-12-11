using System.Text;
using MiniRedis.Core.Commands.Expiration;
using MiniRedis.Core.Parsing;
using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Strings;

/// <summary>
/// <c>SET key value [NX | XX] [EX seconds | PX milliseconds | KEEPTTL]</c>. Average O(1).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>NX</c>: only set if the key does <b>not</b> exist. <c>XX</c>: only if it <b>already</b> exists.</item>
/// <item><c>EX</c> / <c>PX</c>: also set a TTL. <c>KEEPTTL</c>: keep the key's existing TTL.</item>
/// <item>Without <c>KEEPTTL</c>, <c>SET</c> <b>clears</b> any existing TTL: the new value starts fresh.</item>
/// <item>Returns <c>OK</c>, or null if <c>NX</c>/<c>XX</c> prevented the write.</item>
/// <item>Overwrites a value of <b>any</b> type, matching Redis.</item>
/// </list>
/// Not supported: <c>GET</c>, <c>EXAT</c>, <c>PXAT</c>.
/// </remarks>
public sealed class SetCommand : ICommand
{
    public string Name => "SET";

    public int Arity => -3;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        // ---- 1. Parse and validate every option. Nothing is modified until all of them are valid. ----
        bool onlyIfMissing = false; // NX
        bool onlyIfExists = false;  // XX
        bool keepTtl = false;       // KEEPTTL
        long? deadline = null;      // from EX / PX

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
            else if (Ascii.EqualsIgnoreCase(option, "KEEPTTL"u8))
            {
                if (deadline is not null)
                {
                    return ErrorReply.Syntax; // KEEPTTL together with EX/PX makes no sense
                }

                keepTtl = true;
            }
            else if (Ascii.EqualsIgnoreCase(option, "EX"u8) || Ascii.EqualsIgnoreCase(option, "PX"u8))
            {
                // EX/PX take a value, so they consume the NEXT argument as well.
                if (keepTtl || deadline is not null || i + 1 >= args.Length)
                {
                    return ErrorReply.Syntax;
                }

                var unit = Ascii.EqualsIgnoreCase(option, "EX"u8) ? TimeUnit.Seconds : TimeUnit.Milliseconds;
                var error = ParseDeadline(db, args[++i], unit, out long parsed);
                if (error is not null)
                {
                    return error;
                }

                deadline = parsed;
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

        // ---- 2. Check NX / XX conditions. ----
        var key = RedisKey.From(args[1]);

        if (onlyIfMissing || onlyIfExists)
        {
            bool exists = db.ContainsKey(key);
            if ((onlyIfMissing && exists) || (onlyIfExists && !exists))
            {
                return NullReply.Instance;
            }
        }

        // ---- 3. Write. The value array is stored without copying (see RedisString ownership). ----
        db.Set(key, new RedisString(args[2]), keepTtl);

        if (deadline is { } when)
        {
            db.SetExpiry(key, when);
        }

        return Reply.Ok;
    }

    /// <summary>Returns an error, or <c>null</c> on success. Unlike EXPIRE, SET rejects a TTL of 0 or less.</summary>
    private ErrorReply? ParseDeadline(Database db, ReadOnlySpan<byte> text, TimeUnit unit, out long deadline)
    {
        deadline = 0;

        if (!IntegerParser.TryParse(text, out long amount))
        {
            return ErrorReply.NotInteger;
        }

        if (amount <= 0 || !Deadline.TryCompute(db.NowUnixMs, amount, unit, out deadline))
        {
            return ErrorReply.InvalidExpireTime(Name);
        }

        return null;
    }
}
