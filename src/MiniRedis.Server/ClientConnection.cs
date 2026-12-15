using System.Buffers;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using MiniRedis.Core.Replies;
using MiniRedis.Protocol;

namespace MiniRedis.Server;

/// <summary>
/// One client connection: read bytes → frame commands → execute → write replies, until the client leaves.
/// </summary>
/// <remarks>
/// <para><b>Input buffer.</b> TCP delivers a byte stream with no message boundaries. One read can hold half a
/// command, or several. Unparsed bytes stay in <c>_input</c> between reads:</para>
/// <code>
///  _input: [ consumed ... | S E T   k   v \r \n G E | free space ]
///                          ^_start              ^_end
/// </code>
/// <para>The parser consumes whole commands from <c>_start</c>. An incomplete tail (<c>GE</c>) waits for the next
/// read, which appends at <c>_end</c>. When the free space runs out, the unparsed bytes are moved to the
/// front, or the buffer grows. Growth is bounded by the protocol limits: 64 KB per inline line, and
/// <see cref="ProtocolLimits.MaxBulkLength"/> per RESP argument.</para>
/// <para><b>Output buffer.</b> Replies to everything parsed from one read are collected in <c>_output</c> and
/// sent with a single write. Fewer system calls, and pipelined clients get all their replies in one packet.</para>
/// </remarks>
internal sealed class ClientConnection(
    long id,
    TcpClient client,
    ICommandExecutor executor,
    ServerCommands serverCommands,
    ProtocolLimits limits,
    ILogger logger)
{
    private const int InitialBufferSize = 4 * 1024;

    private static readonly SimpleStringReply QuitReply = new("OK");

    private readonly CommandBatch _batch = new(); // always empty between reads
    private readonly ArrayBufferWriter<byte> _output = new(InitialBufferSize);
    private byte[] _input = new byte[InitialBufferSize];
    private int _start; // first unparsed byte
    private int _end;   // one past the last received byte

    public long Id => id;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        NetworkStream stream = client.GetStream();

        while (true)
        {
            MakeRoomForRead();

            int bytesRead = await stream.ReadAsync(_input.AsMemory(_end), cancellationToken);
            if (bytesRead == 0)
            {
                logger.LogDebug("Client {ClientId} closed the connection", id);
                return; // 0 bytes = the client closed its side (FIN). Not an error.
            }

            _end += bytesRead;

            bool keepOpen = await ProcessBufferedCommandsAsync(cancellationToken);

            if (_output.WrittenCount > 0)
            {
                // NetworkStream.WriteAsync only completes after ALL bytes are handed to the OS, looping over
                // partial socket sends internally, so we never have to track "how much was written".
                await stream.WriteAsync(_output.WrittenMemory, cancellationToken);
                _output.ResetWrittenCount();
            }

            if (!keepOpen)
            {
                return;
            }
        }
    }

    /// <summary>Executes every complete command in the input buffer. Returns <c>false</c> to close the connection.</summary>
    /// <remarks>
    /// Database commands are collected in <c>_batch</c> and executed together (ADR-016). Replies must keep the
    /// order of the commands, so anything that produces a reply another way (an error, <c>QUIT</c>, a server
    /// command) first runs what was collected before it.
    /// </remarks>
    private async Task<bool> ProcessBufferedCommandsAsync(CancellationToken cancellationToken)
    {
        while (_start < _end)
        {
            // RESP or inline, decided per request by the first byte.
            ParseResult result = RequestParser.Parse(_input.AsSpan(_start, _end - _start), limits);

            switch (result.Status)
            {
                case ParseStatus.Incomplete:
                    await ExecuteBatchAsync(cancellationToken);
                    return true; // keep the partial command and wait for more bytes

                case ParseStatus.Error:
                    await ExecuteBatchAsync(cancellationToken);

                    // After a framing error we can no longer tell where the next command starts, so we cannot
                    // safely continue. Report the error and close, like Redis does.
                    logger.LogWarning("Client {ClientId} protocol error: {Error}", id, result.ErrorMessage);
                    RespWriter.Write(_output, new ErrorReply(result.ErrorMessage!));
                    return false;
            }

            _start += result.Consumed;
            byte[][] arguments = result.Arguments;

            if (arguments.Length == 0)
            {
                continue; // blank line: ignored, like Redis
            }

            if (Ascii.EqualsIgnoreCase(arguments[0], "QUIT"u8))
            {
                // Connection-level command: Core knows nothing about connections, so it is handled here.
                await ExecuteBatchAsync(cancellationToken);
                RespWriter.Write(_output, QuitReply);
                return false;
            }

            if (ServerCommands.Handles(arguments[0]))
            {
                await ExecuteBatchAsync(cancellationToken);
                RespWriter.Write(_output, await serverCommands.ExecuteAsync(arguments, cancellationToken));
                continue;
            }

            _batch.Add(arguments);
            if (_batch.IsFull)
            {
                await ExecuteBatchAsync(cancellationToken);
            }
        }

        await ExecuteBatchAsync(cancellationToken);
        return true;
    }

    /// <summary>Runs the collected commands in one executor turn and writes their replies. No-op if there are none.</summary>
    private async ValueTask ExecuteBatchAsync(CancellationToken cancellationToken)
    {
        if (_batch.Count == 0)
        {
            return;
        }

        await executor.ExecuteBatchAsync(_batch, cancellationToken);
        for (int i = 0; i < _batch.Replies.Count; i++)
        {
            RespWriter.Write(_output, _batch.Replies[i]);
        }

        _batch.Clear();
    }

    /// <summary>Ensures there is free space after <c>_end</c> for the next read.</summary>
    private void MakeRoomForRead()
    {
        if (_start == _end)
        {
            // Everything was consumed: rewind to the beginning for free.
            _start = _end = 0;
            return;
        }

        if (_end < _input.Length)
        {
            return; // there is still free space at the end
        }

        int unparsed = _end - _start;

        if (_start > 0)
        {
            // Slide the partial command to the front: [ consumed | partial ] → [ partial | free ].
            Buffer.BlockCopy(_input, _start, _input, 0, unparsed);
        }
        else
        {
            // The buffer is full of ONE partial command: it needs a bigger buffer.
            Array.Resize(ref _input, _input.Length * 2);
        }

        _start = 0;
        _end = unparsed;
    }
}
