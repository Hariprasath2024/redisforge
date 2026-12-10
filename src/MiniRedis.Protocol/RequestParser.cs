namespace MiniRedis.Protocol;

/// <summary>
/// Entry point for parsing client requests. Picks the format <b>per request</b>, exactly like Redis:
/// a request starting with <c>*</c> is RESP (what client libraries and <c>redis-cli</c> send); anything else is
/// an inline command (what a human types in telnet). Both may be mixed on one connection.
/// </summary>
public static class RequestParser
{
    public static ParseResult Parse(ReadOnlySpan<byte> buffer, ProtocolLimits limits)
    {
        if (buffer.IsEmpty)
        {
            return ParseResult.Incomplete;
        }

        return buffer[0] == (byte)'*'
            ? RespRequestParser.Parse(buffer, limits)
            : InlineCommandParser.Parse(buffer, limits.MaxInlineLength);
    }
}
