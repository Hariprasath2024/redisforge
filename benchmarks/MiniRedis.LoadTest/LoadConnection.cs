using System.Buffers.Text;
using System.Net.Sockets;
using System.Text;

namespace MiniRedis.LoadTest;

/// <summary>
/// One client connection: builds RESP requests into a reused buffer and counts the replies. It allocates nothing per
/// request, so the load generator's own garbage collections do not show up as server latency.
/// </summary>
public sealed class LoadConnection : IDisposable
{
    private readonly Socket _socket;
    private readonly byte[] _value;
    private byte[] _request = new byte[4096];
    private int _requestLength;
    private readonly byte[] _receive = new byte[64 * 1024];

    // Reply scanner state, kept between reads because a reply can be split anywhere.
    private bool _inLine;
    private byte _lineType;
    private long _lineNumber;
    private bool _lineNegative;
    private long _skip;

    private LoadConnection(Socket socket, int valueSize)
    {
        _socket = socket;
        _value = new byte[valueSize];
        Array.Fill(_value, (byte)'x');
    }

    /// <summary>Error replies seen. A benchmark with errors is not measuring what you think.</summary>
    public long Errors { get; private set; }

    public static async Task<LoadConnection> ConnectAsync(string host, int port, int valueSize)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        await socket.ConnectAsync(host, port);
        return new LoadConnection(socket, valueSize);
    }

    public void BeginRequest() => _requestLength = 0;

    public void AddPing() => Append("*1\r\n$4\r\nPING\r\n"u8);

    public void AddSimple(string command) => Append(Encoding.ASCII.GetBytes($"*1\r\n${command.Length}\r\n{command}\r\n"));

    public void AddGet(int key)
    {
        Append("*2\r\n$3\r\nGET\r\n"u8);
        AppendKey("key:"u8, key);
    }

    public void AddSet(int key)
    {
        Append("*3\r\n$3\r\nSET\r\n"u8);
        AppendKey("key:"u8, key);
        Append("$"u8);
        AppendNumber(_value.Length, minimumDigits: 1);
        Append("\r\n"u8);
        Append(_value);
        Append("\r\n"u8);
    }

    public void AddIncr(int key)
    {
        Append("*2\r\n$4\r\nINCR\r\n"u8);
        AppendKey("ctr:"u8, key); // separate keys: INCR on a "xxxx" value would be an error
    }

    /// <summary>Sends everything added since <see cref="BeginRequest"/> and waits for that many replies.</summary>
    public async ValueTask SendAndReceiveAsync(int expectedReplies)
    {
        int sent = 0;
        while (sent < _requestLength)
        {
            sent += await _socket.SendAsync(_request.AsMemory(sent, _requestLength - sent));
        }

        int received = 0;
        while (received < expectedReplies)
        {
            int count = await _socket.ReceiveAsync(_receive.AsMemory());
            if (count == 0)
            {
                throw new IOException("The server closed the connection.");
            }

            received += CountReplies(_receive.AsSpan(0, count));
        }
    }

    public void Dispose() => _socket.Dispose();

    /// <summary>Counts complete replies. Supports the flat types only (no arrays): all this tool needs.</summary>
    private int CountReplies(ReadOnlySpan<byte> data)
    {
        int completed = 0;
        int i = 0;
        while (i < data.Length)
        {
            if (_skip > 0)
            {
                // Inside a bulk string: jump over its bytes and the trailing \r\n.
                int step = (int)Math.Min(_skip, data.Length - i);
                _skip -= step;
                i += step;
                if (_skip == 0)
                {
                    completed++;
                }

                continue;
            }

            byte b = data[i++];
            if (!_inLine)
            {
                _inLine = true;
                _lineType = b;
                _lineNumber = 0;
                _lineNegative = false;
                if (b == '-')
                {
                    Errors++;
                }
                else if (b is not ((byte)'+' or (byte)':' or (byte)'$'))
                {
                    throw new InvalidDataException($"Unexpected reply type byte {b}.");
                }
            }
            else if (b == '\n')
            {
                _inLine = false;
                if (_lineType == '$' && !_lineNegative)
                {
                    _skip = _lineNumber + 2;
                }
                else
                {
                    completed++;
                }
            }
            else if (_lineType == '$')
            {
                if (b == '-')
                {
                    _lineNegative = true;
                }
                else if (b != '\r')
                {
                    _lineNumber = _lineNumber * 10 + (b - '0');
                }
            }
        }

        return completed;
    }

    /// <summary>Keys have a fixed width of 12 bytes (4-byte prefix + 8 digits), so every request has the same size.</summary>
    private void AppendKey(ReadOnlySpan<byte> prefix, int key)
    {
        Append("$12\r\n"u8);
        Append(prefix);
        AppendNumber(key, minimumDigits: 8);
        Append("\r\n"u8);
    }

    private void AppendNumber(int value, byte minimumDigits)
    {
        EnsureCapacity(16);
        Utf8Formatter.TryFormat(value, _request.AsSpan(_requestLength), out int written, new('D', minimumDigits));
        _requestLength += written;
    }

    private void Append(ReadOnlySpan<byte> bytes)
    {
        EnsureCapacity(bytes.Length);
        bytes.CopyTo(_request.AsSpan(_requestLength));
        _requestLength += bytes.Length;
    }

    private void EnsureCapacity(int extra)
    {
        if (_requestLength + extra > _request.Length)
        {
            Array.Resize(ref _request, Math.Max(_request.Length * 2, _requestLength + extra));
        }
    }
}
