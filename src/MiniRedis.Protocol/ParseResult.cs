namespace MiniRedis.Protocol;

public enum ParseStatus
{
    /// <summary>A whole command was parsed. <see cref="ParseResult.Consumed"/> bytes can be discarded.</summary>
    Complete,

    /// <summary>The buffer holds only part of a command. Read more bytes, then try again.</summary>
    Incomplete,

    /// <summary>The bytes violate the protocol. Reply with the error and close the connection.</summary>
    Error,
}

/// <summary>The outcome of trying to parse one command from the front of a buffer.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Arguments">For <see cref="ParseStatus.Complete"/>: command name and arguments. May be empty (a blank line).</param>
/// <param name="Consumed">For <see cref="ParseStatus.Complete"/>: bytes used, including the line ending.</param>
/// <param name="ErrorMessage">For <see cref="ParseStatus.Error"/>: the message to send to the client.</param>
public readonly record struct ParseResult(ParseStatus Status, byte[][] Arguments, int Consumed, string? ErrorMessage)
{
    public static ParseResult Incomplete { get; } = new(ParseStatus.Incomplete, [], 0, null);

    public static ParseResult Complete(byte[][] arguments, int consumed) =>
        new(ParseStatus.Complete, arguments, consumed, null);

    public static ParseResult Error(string message) => new(ParseStatus.Error, [], 0, message);
}
