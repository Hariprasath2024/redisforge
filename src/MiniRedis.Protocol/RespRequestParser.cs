using MiniRedis.Core.Parsing;

namespace MiniRedis.Protocol;

/// <summary>
/// Parses a RESP request: an array of bulk strings, which is how every real Redis client sends commands.
/// </summary>
/// <remarks>
/// <code>
/// *3\r\n            ← array of 3 arguments
/// $3\r\nSET\r\n     ← bulk string: 3 bytes, then the bytes, then \r\n
/// $1\r\nk\r\n
/// $4\r\na\r\nb\r\n  ← 4 bytes that happen to contain \r\n: fine, the length says where the data ends
/// </code>
/// <para>
/// <b>Length-prefix framing.</b> Unlike inline commands, the parser never scans the data looking for a
/// delimiter: it reads the length and jumps. That makes it binary-safe, and O(1) per argument regardless
/// of argument size.
/// </para>
/// <para>
/// <b>Stateless and resumable</b> (ADR-013). If the buffer ends mid-command, the result is
/// <see cref="ParseStatus.Incomplete"/> and the caller retries from the start of the command after the
/// next read. Re-walking costs O(arguments), never O(bytes), because data is skipped by length.
/// </para>
/// <para>
/// <b>Two passes.</b> Pass 1 only validates and finds the end, allocating nothing. So a client that announces
/// <c>*1000000</c> or <c>$500000000</c> and then trickles bytes does not make us allocate on every retry.
/// Pass 2 runs once, when the command is complete, and copies the arguments out.
/// </para>
/// </remarks>
public static class RespRequestParser
{
    public const string InvalidMultibulkLengthError = "ERR Protocol error: invalid multibulk length";
    public const string InvalidBulkLengthError = "ERR Protocol error: invalid bulk length";
    public const string TooBigCountError = "ERR Protocol error: too big mbulk count string";
    public const string TooBigBulkCountError = "ERR Protocol error: too big bulk count string";
    public const string MissingCrLfError = "ERR Protocol error: expected CRLF after bulk string";

    /// <summary>Parses one command. The buffer must start with <c>*</c> (see <see cref="RequestParser"/>).</summary>
    public static ParseResult Parse(ReadOnlySpan<byte> buffer, ProtocolLimits limits)
    {
        // Pass 1: validate and locate the end, without allocating.
        var scan = Walk(buffer, limits, output: null);
        if (scan.Status != ParseStatus.Complete || scan.ArgumentCount == 0)
        {
            return scan.ToResult(); // incomplete, error, or an ignored empty request (*0)
        }

        // Pass 2: the whole command is in the buffer; copy the arguments.
        var arguments = new byte[scan.ArgumentCount][];
        Walk(buffer, limits, arguments);
        return ParseResult.Complete(arguments, scan.Consumed);
    }

    private static WalkResult Walk(ReadOnlySpan<byte> buffer, ProtocolLimits limits, byte[][]? output)
    {
        // ---- Header: *<count>\r\n ----
        var header = ReadHeaderLine(buffer, 0, limits, TooBigCountError);
        if (header.Status != ParseStatus.Complete)
        {
            return header.AsWalk();
        }

        if (!IntegerParser.TryParse(buffer.Slice(1, header.LineLength - 1), out long count) || count > limits.MaxArguments)
        {
            return WalkResult.Error(InvalidMultibulkLengthError);
        }

        int position = header.Next;

        if (count <= 0)
        {
            // *0 and *-1 (any count ≤ 0): Redis silently ignores the request. No arguments, no reply.
            return WalkResult.Complete(argumentCount: 0, consumed: position);
        }

        // ---- Arguments: $<length>\r\n<bytes>\r\n, count times ----
        for (int i = 0; i < count; i++)
        {
            if (position >= buffer.Length)
            {
                return WalkResult.Incomplete;
            }

            if (buffer[position] != (byte)'$')
            {
                return WalkResult.Error($"ERR Protocol error: expected '$', got '{Printable(buffer[position])}'");
            }

            var bulkHeader = ReadHeaderLine(buffer, position, limits, TooBigBulkCountError);
            if (bulkHeader.Status != ParseStatus.Complete)
            {
                return bulkHeader.AsWalk();
            }

            var lengthText = buffer.Slice(position + 1, bulkHeader.LineLength - 1);
            if (!IntegerParser.TryParse(lengthText, out long length) || length < 0 || length > limits.MaxBulkLength)
            {
                return WalkResult.Error(InvalidBulkLengthError);
            }

            int dataStart = bulkHeader.Next;

            // long arithmetic: dataStart + length + 2 could exceed int.MaxValue for a 512 MB argument.
            if ((long)dataStart + length + 2 > buffer.Length)
            {
                return WalkResult.Incomplete; // the data has not fully arrived yet
            }

            int dataEnd = dataStart + (int)length;
            if (buffer[dataEnd] != (byte)'\r' || buffer[dataEnd + 1] != (byte)'\n')
            {
                return WalkResult.Error(MissingCrLfError);
            }

            if (output is not null)
            {
                output[i] = buffer[dataStart..dataEnd].ToArray();
            }

            position = dataEnd + 2;
        }

        return WalkResult.Complete((int)count, position);
    }

    /// <summary>Reads a <c>*N\r\n</c> or <c>$N\r\n</c> line starting at <paramref name="start"/>.</summary>
    private static HeaderLine ReadHeaderLine(ReadOnlySpan<byte> buffer, int start, ProtocolLimits limits, string tooBigError)
    {
        var rest = buffer[start..];
        int crlf = rest.IndexOf("\r\n"u8);

        if (crlf < 0)
        {
            // A header is a few digits long. Kilobytes without \r\n mean a broken or hostile client.
            return rest.Length > limits.MaxInlineLength
                ? new HeaderLine(ParseStatus.Error, 0, 0, tooBigError)
                : new HeaderLine(ParseStatus.Incomplete, 0, 0, null);
        }

        return new HeaderLine(ParseStatus.Complete, LineLength: crlf, Next: start + crlf + 2, null);
    }

    /// <summary>Error messages echo the unexpected byte; show it only if it is a visible ASCII character.</summary>
    private static char Printable(byte b) => b is >= 0x21 and <= 0x7E ? (char)b : '?';

    private readonly record struct HeaderLine(ParseStatus Status, int LineLength, int Next, string? ErrorMessage)
    {
        public WalkResult AsWalk() => Status == ParseStatus.Error ? WalkResult.Error(ErrorMessage!) : WalkResult.Incomplete;
    }

    private readonly record struct WalkResult(ParseStatus Status, int ArgumentCount, int Consumed, string? ErrorMessage)
    {
        public static WalkResult Incomplete => new(ParseStatus.Incomplete, 0, 0, null);

        public static WalkResult Error(string message) => new(ParseStatus.Error, 0, 0, message);

        public static WalkResult Complete(int argumentCount, int consumed) =>
            new(ParseStatus.Complete, argumentCount, consumed, null);

        public ParseResult ToResult() => Status switch
        {
            ParseStatus.Incomplete => ParseResult.Incomplete,
            ParseStatus.Error => ParseResult.Error(ErrorMessage!),
            _ => ParseResult.Complete([], Consumed), // count ≤ 0: an ignored, empty request
        };
    }
}
