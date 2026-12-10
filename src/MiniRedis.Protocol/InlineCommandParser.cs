namespace MiniRedis.Protocol;

/// <summary>
/// Parses Redis <b>inline commands</b>: one command per line, arguments separated by spaces.
/// This is what you type in <c>telnet</c>: <c>SET greeting "hello world"\r\n</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Framing:</b> a command ends at <c>\n</c> (a preceding <c>\r</c> is optional and stripped).
/// If there is no <c>\n</c> yet, the command is incomplete: TCP delivered only part of it.
/// </para>
/// <para>
/// <b>Argument splitting</b> follows Redis's <c>sdssplitargs</c>:
/// </para>
/// <list type="bullet">
/// <item>Whitespace separates arguments.</item>
/// <item><c>"double quotes"</c> allow spaces and escapes: <c>\n \r \t \b \a \\ \"</c> and hex <c>\x41</c>.</item>
/// <item><c>'single quotes'</c> allow spaces; only <c>\'</c> is an escape.</item>
/// <item>A closing quote must be followed by whitespace or the end of the line.</item>
/// </list>
/// RESP requests (what <c>redis-cli</c> sends) arrive in Phase 5.
/// </remarks>
public static class InlineCommandParser
{
    /// <summary>Redis's <c>PROTO_INLINE_MAX_SIZE</c>: 64 KB. Protects memory from endless lines.</summary>
    public const int MaxLineLength = 64 * 1024;

    public const string TooBigError = "ERR Protocol error: too big inline request";
    public const string UnbalancedQuotesError = "ERR Protocol error: unbalanced quotes in request";

    /// <summary>Tries to parse one command from the start of <paramref name="buffer"/>, with the default 64 KB limit.</summary>
    public static ParseResult Parse(ReadOnlySpan<byte> buffer) => Parse(buffer, MaxLineLength);

    /// <summary>Tries to parse one command from the start of <paramref name="buffer"/>.</summary>
    public static ParseResult Parse(ReadOnlySpan<byte> buffer, int maxLineLength)
    {
        int newline = buffer.IndexOf((byte)'\n');

        if (newline < 0)
        {
            // No complete line yet. If the partial line is already too long, the client is broken or hostile.
            return buffer.Length > maxLineLength ? ParseResult.Error(TooBigError) : ParseResult.Incomplete;
        }

        if (newline > maxLineLength)
        {
            return ParseResult.Error(TooBigError);
        }

        var line = buffer[..newline];
        if (!line.IsEmpty && line[^1] == (byte)'\r')
        {
            line = line[..^1];
        }

        return TrySplitArguments(line, out var arguments)
            ? ParseResult.Complete(arguments, consumed: newline + 1)
            : ParseResult.Error(UnbalancedQuotesError);
    }

    /// <summary>Splits a line into arguments with Redis's quoting rules. A small state machine.</summary>
    private static bool TrySplitArguments(ReadOnlySpan<byte> line, out byte[][] arguments)
    {
        var result = new List<byte[]>();
        var current = new List<byte>();
        int i = 0;

        while (true)
        {
            // Skip whitespace between arguments.
            while (i < line.Length && IsSpace(line[i]))
            {
                i++;
            }

            if (i == line.Length)
            {
                break;
            }

            current.Clear();
            var state = QuoteState.None;

            while (true)
            {
                if (state == QuoteState.None)
                {
                    if (i == line.Length || IsSpace(line[i]))
                    {
                        break; // argument ends
                    }

                    byte c = line[i++];
                    if (c == (byte)'"')
                    {
                        state = QuoteState.Double;
                    }
                    else if (c == (byte)'\'')
                    {
                        state = QuoteState.Single;
                    }
                    else
                    {
                        current.Add(c);
                    }

                    continue;
                }

                if (i == line.Length)
                {
                    arguments = [];
                    return false; // the line ended inside quotes
                }

                byte b = line[i];
                byte quote = state == QuoteState.Double ? (byte)'"' : (byte)'\'';

                if (b == quote)
                {
                    i++;
                    if (i < line.Length && !IsSpace(line[i]))
                    {
                        arguments = [];
                        return false; // closing quote glued to more text: "abc"def
                    }

                    break; // argument ends at the closing quote
                }

                if (state == QuoteState.Double && b == (byte)'\\' && i + 1 < line.Length)
                {
                    i += ReadDoubleQuoteEscape(line, i, current);
                    continue;
                }

                if (state == QuoteState.Single && b == (byte)'\\' && i + 1 < line.Length && line[i + 1] == (byte)'\'')
                {
                    current.Add((byte)'\'');
                    i += 2;
                    continue;
                }

                current.Add(b);
                i++;
            }

            result.Add(current.ToArray());
        }

        arguments = result.ToArray();
        return true;
    }

    /// <summary>Decodes the escape at <paramref name="i"/> (a backslash). Returns the bytes consumed.</summary>
    private static int ReadDoubleQuoteEscape(ReadOnlySpan<byte> line, int i, List<byte> output)
    {
        byte next = line[i + 1];

        if (next == (byte)'x' && i + 3 < line.Length && IsHex(line[i + 2]) && IsHex(line[i + 3]))
        {
            output.Add((byte)((HexValue(line[i + 2]) << 4) | HexValue(line[i + 3])));
            return 4;
        }

        output.Add(next switch
        {
            (byte)'n' => (byte)'\n',
            (byte)'r' => (byte)'\r',
            (byte)'t' => (byte)'\t',
            (byte)'b' => (byte)'\b',
            (byte)'a' => (byte)'\a',
            _ => next, // \\ → \, \" → ", and any other \c → c
        });
        return 2;
    }

    private static bool IsSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\v' or (byte)'\f';

    private static bool IsHex(byte b) => char.IsAsciiHexDigit((char)b);

    private static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        _ => b - 'A' + 10,
    };

    private enum QuoteState
    {
        None,
        Double,
        Single,
    }
}
