using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MiniRedis.Tests.Integration;

/// <summary>A raw TCP client for tests: sends exact bytes and checks exact reply bytes.</summary>
/// <remarks>
/// Every read has a timeout, so a server bug that never replies fails the test instead of hanging it.
/// </remarks>
internal sealed class TestClient : IAsyncDisposable
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;

    private TestClient(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
    }

    public static async Task<TestClient> ConnectAsync(IPEndPoint endPoint)
    {
        // NoDelay: every SendAsync leaves as its own packet, so byte-at-a-time tests really split the data.
        var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(endPoint, TestContext.Current.CancellationToken);
        return new TestClient(client);
    }

    public Task SendAsync(string text) => SendAsync(Encoding.UTF8.GetBytes(text));

    public async Task SendAsync(byte[] bytes) =>
        await _stream.WriteAsync(bytes, TestContext.Current.CancellationToken);

    /// <summary>Reads exactly as many bytes as <paramref name="expected"/> has and compares them.</summary>
    public async Task ExpectAsync(string expected)
    {
        byte[] buffer = new byte[Encoding.UTF8.GetByteCount(expected)];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(ReadTimeout);

        await _stream.ReadExactlyAsync(buffer, timeout.Token);

        Assert.Equal(expected, Encoding.UTF8.GetString(buffer));
    }

    /// <summary>Sends a command and checks the reply in one call.</summary>
    public async Task RoundTripAsync(string command, string expectedReply)
    {
        await SendAsync(command);
        await ExpectAsync(expectedReply);
    }

    /// <summary>True if the server closed the connection (a read returns 0 bytes or the socket is reset).</summary>
    public async Task<bool> IsClosedByServerAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(ReadTimeout);

        try
        {
            return await _stream.ReadAsync(new byte[1], timeout.Token) == 0;
        }
        catch (IOException)
        {
            return true; // connection reset also means closed
        }
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}
