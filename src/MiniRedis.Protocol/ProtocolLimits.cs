namespace MiniRedis.Protocol;

/// <summary>
/// Hard limits on what a client may send. They protect the server's memory from broken or hostile clients:
/// without them, <c>*999999999\r\n</c> or <c>$2000000000\r\n</c> would make us reserve huge buffers.
/// </summary>
public sealed record ProtocolLimits
{
    public static ProtocolLimits Default { get; } = new();

    /// <summary>Longest inline command line, and longest RESP header line (<c>*N</c> / <c>$N</c>). Redis: 64 KB.</summary>
    public int MaxInlineLength { get; init; } = InlineCommandParser.MaxLineLength;

    /// <summary>Most arguments in one RESP command (including the command name). Stricter than Redis (INT_MAX).</summary>
    public int MaxArguments { get; init; } = 1024 * 1024;

    /// <summary>Largest single bulk string. Redis's default <c>proto-max-bulk-len</c>: 512 MB.</summary>
    public int MaxBulkLength { get; init; } = 512 * 1024 * 1024;
}
