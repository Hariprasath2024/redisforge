using MiniRedis.Core.Replies;
using MiniRedis.Core.Storage;

namespace MiniRedis.Core.Commands.Strings;

/// <summary>
/// <c>APPEND key value</c>: appends to the string (creating it if missing) and returns the new length.
/// Amortized O(1) for small appends (see <see cref="RedisString"/> growth policy).
/// </summary>
public sealed class AppendCommand : ICommand
{
    public string Name => "APPEND";

    public int Arity => 3;


    public bool IsWrite => true;

    public Reply Execute(Database db, ReadOnlySpan<byte[]> args)
    {
        var key = RedisKey.From(args[1]);
        byte[] data = args[2];

        if (!db.TryGetAs<RedisString>(key, out var str, out var error))
        {
            return error;
        }

        if (str is null)
        {
            if (data.Length > RedisString.MaxLength)
            {
                return ErrorReply.StringTooLong;
            }

            db.Set(key, new RedisString(data));
            return new IntegerReply(data.Length);
        }

        // Written as "data > max - length" rather than "length + data > max":
        // the subtraction cannot overflow, the addition could.
        if (data.Length > RedisString.MaxLength - str.Length)
        {
            return ErrorReply.StringTooLong;
        }

        str.Append(data);
        return new IntegerReply(str.Length);
    }
}
