using System.Net;
using System.Net.Sockets;
using System.Text;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Integration;

/// <summary>An error reply, kept as a value so a test can assert on it.</summary>
internal sealed record RespError(string Message);

/// <summary>
/// A minimal RESP2 client for concurrency tests: sends commands (one at a time or pipelined) and parses whatever
/// comes back.
/// </summary>
/// <remarks>
/// Replies are decoded to plain .NET values so assertions stay short:
/// simple and bulk strings → <see cref="string"/>, integers → <see cref="long"/>, nulls → <c>null</c>,
/// arrays → <c>object?[]</c>, errors → <see cref="RespError"/>.
/// </remarks>
internal sealed class RespClient : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly byte[] _buffer = new byte[64 * 1024];
    private int _start;
    private int _end;

    private RespClient(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
    }

    public static async Task<RespClient> ConnectAsync(IPEndPoint endPoint)
    {
        var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(endPoint, TestContext.Current.CancellationToken);
        return new RespClient(client);
    }

    /// <summary>Sends one command and waits for its reply.</summary>
    public async Task<object?> CallAsync(params string[] command) => (await PipelineAsync([command]))[0];

    /// <summary>Sends all commands in one write, then reads one reply per command, in order.</summary>
    public async Task<object?[]> PipelineAsync(IReadOnlyList<string[]> commands)
    {
        await SendWithoutReadingAsync(commands);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(Timeout);

        var replies = new object?[commands.Count];
        for (int i = 0; i < replies.Length; i++)
        {
            replies[i] = await ReadReplyAsync(timeout.Token);
        }

        return replies;
    }

    /// <summary>Sends commands and does NOT read the replies (used to simulate a client that stopped reading).</summary>
    public async Task SendWithoutReadingAsync(IReadOnlyList<string[]> commands)
    {
        var request = new StringBuilder();
        foreach (string[] command in commands)
        {
            request.Append(RespText(command));
        }

        await _stream.WriteAsync(Encoding.UTF8.GetBytes(request.ToString()), TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<object?> ReadReplyAsync(CancellationToken cancellationToken)
    {
        string line = await ReadLineAsync(cancellationToken);
        string rest = line[1..];

        switch (line[0])
        {
            case '+':
                return rest;
            case '-':
                return new RespError(rest);
            case ':':
                return long.Parse(rest);
            case '$':
            {
                int length = int.Parse(rest);
                if (length < 0)
                {
                    return null;
                }

                byte[] data = await ReadExactlyAsync(length + 2, cancellationToken); // data + \r\n
                return Encoding.UTF8.GetString(data, 0, length);
            }

            case '*':
            {
                int count = int.Parse(rest);
                if (count < 0)
                {
                    return null;
                }

                var items = new object?[count];
                for (int i = 0; i < count; i++)
                {
                    items[i] = await ReadReplyAsync(cancellationToken);
                }

                return items;
            }

            default:
                throw new InvalidDataException($"Unexpected reply line: {line}");
        }
    }

    private async Task<string> ReadLineAsync(CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        while (true)
        {
            byte b = await ReadByteAsync(cancellationToken);
            if (b == '\r')
            {
                await ReadByteAsync(cancellationToken); // the \n
                return line.ToString();
            }

            line.Append((char)b);
        }
    }

    private async Task<byte[]> ReadExactlyAsync(int count, CancellationToken cancellationToken)
    {
        byte[] data = new byte[count];
        for (int i = 0; i < count; i++)
        {
            data[i] = await ReadByteAsync(cancellationToken);
        }

        return data;
    }

    private async ValueTask<byte> ReadByteAsync(CancellationToken cancellationToken)
    {
        if (_start == _end)
        {
            _start = 0;
            _end = await _stream.ReadAsync(_buffer, cancellationToken);
            if (_end == 0)
            {
                throw new EndOfStreamException("The server closed the connection.");
            }
        }

        return _buffer[_start++];
    }
}
