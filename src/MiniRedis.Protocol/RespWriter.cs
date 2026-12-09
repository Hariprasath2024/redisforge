using System.Buffers;
using System.Globalization;
using System.Text;
using MiniRedis.Core.Replies;

namespace MiniRedis.Protocol;

/// <summary>
/// Serializes a <see cref="Reply"/> into RESP2 bytes. Redis always replies in RESP, even to inline commands.
/// </summary>
/// <remarks>
/// <code>
/// SimpleStringReply("OK")    →  +OK\r\n
/// ErrorReply("ERR x")        →  -ERR x\r\n
/// IntegerReply(42)           →  :42\r\n
/// BulkStringReply("hello")   →  $5\r\nhello\r\n         ← length prefix: binary-safe
/// NullReply                  →  $-1\r\n
/// NullArrayReply             →  *-1\r\n
/// ArrayReply([:1, :2])       →  *2\r\n:1\r\n:2\r\n
/// </code>
/// Writes into an <see cref="IBufferWriter{T}"/>: the caller owns the memory, and many replies can be
/// collected in one buffer and sent with a single socket write.
/// </remarks>
public static class RespWriter
{
    private static readonly byte[] CrLf = "\r\n"u8.ToArray();

    public static void Write(IBufferWriter<byte> output, Reply reply)
    {
        switch (reply)
        {
            case SimpleStringReply simple:
                WriteLine(output, (byte)'+', simple.Value);
                break;

            case ErrorReply error:
                WriteLine(output, (byte)'-', error.Message);
                break;

            case IntegerReply integer:
                WritePrefixedNumber(output, (byte)':', integer.Value);
                break;

            case BulkStringReply bulk:
                WritePrefixedNumber(output, (byte)'$', bulk.Value.Length);
                output.Write(bulk.Value.Span);
                output.Write(CrLf);
                break;

            case NullReply:
                output.Write("$-1\r\n"u8);
                break;

            case NullArrayReply:
                output.Write("*-1\r\n"u8);
                break;

            case ArrayReply array:
                WritePrefixedNumber(output, (byte)'*', array.Items.Count);
                foreach (var item in array.Items)
                {
                    Write(output, item);
                }

                break;

            default:
                // A new Reply type without a case here is our bug, not a client problem.
                throw new ArgumentException($"Unsupported reply type {reply.GetType().Name}.", nameof(reply));
        }
    }

    /// <summary>Simple strings and errors end at the first \r\n, so they must not contain one.</summary>
    private static void WriteLine(IBufferWriter<byte> output, byte prefix, string text)
    {
        if (text.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            // Otherwise an error message that echoes client input could inject a fake reply.
            text = text.Replace('\r', ' ').Replace('\n', ' ');
        }

        output.Write([prefix]);
        int written = Encoding.UTF8.GetBytes(text, output.GetSpan(Encoding.UTF8.GetMaxByteCount(text.Length)));
        output.Advance(written);
        output.Write(CrLf);
    }

    private static void WritePrefixedNumber(IBufferWriter<byte> output, byte prefix, long value)
    {
        // 1 prefix + up to 20 digits/sign + 2 for \r\n
        Span<byte> span = output.GetSpan(23);
        span[0] = prefix;

        // InvariantCulture: some cultures format negative numbers with a different minus sign.
        value.TryFormat(span[1..], out int digits, provider: CultureInfo.InvariantCulture);

        span[1 + digits] = (byte)'\r';
        span[2 + digits] = (byte)'\n';
        output.Advance(3 + digits);
    }
}
