using System.Text;
using MiniRedis.Protocol;
using static MiniRedis.Tests.TestHelpers;

namespace MiniRedis.Tests.Protocol;

public sealed class RequestParserTests
{
    [Fact]
    public void Chooses_the_format_by_the_first_byte()
    {
        var resp = RequestParser.Parse(Resp("PING"u8.ToArray()), ProtocolLimits.Default);
        var inline = RequestParser.Parse("PING\r\n"u8, ProtocolLimits.Default);

        Assert.Equal("PING", Encoding.UTF8.GetString(resp.Arguments[0]));
        Assert.Equal("PING", Encoding.UTF8.GetString(inline.Arguments[0]));
    }

    [Fact]
    public void Empty_buffer_is_incomplete()
    {
        Assert.Equal(ParseStatus.Incomplete, RequestParser.Parse([], ProtocolLimits.Default).Status);
    }

    [Fact]
    public void Random_chunking_never_changes_what_is_parsed()
    {
        // Model-based test: build a stream of random commands (RESP and inline mixed, binary data included),
        // deliver it in random-sized chunks exactly like TCP might, and require the parsed commands to be
        // identical to the originals. Fixed seed: a failure is reproducible.
        var random = new Random(2024);
        var expected = new List<byte[][]>();
        var stream = new List<byte>();

        for (int i = 0; i < 500; i++)
        {
            if (random.Next(4) == 0)
            {
                string[] words = ["SET", $"key{i}", $"value{i}"];
                expected.Add(Args(words));
                stream.AddRange(Encoding.UTF8.GetBytes(string.Join(' ', words) + "\r\n"));
            }
            else
            {
                var value = new byte[random.Next(0, 40)];
                random.NextBytes(value); // arbitrary bytes, including \r, \n and *
                byte[][] command = ["SET"u8.ToArray(), Encoding.UTF8.GetBytes($"key{i}"), value];
                expected.Add(command);
                stream.AddRange(Resp(command));
            }
        }

        List<byte[][]> parsed = ParseInRandomChunks(stream.ToArray(), random);

        Assert.Equal(expected.Count, parsed.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i], parsed[i]);
        }
    }

    /// <summary>Mimics ClientConnection: append each chunk to a buffer, then parse every complete command.</summary>
    private static List<byte[][]> ParseInRandomChunks(byte[] stream, Random random)
    {
        var commands = new List<byte[][]>();
        var buffer = new List<byte>();
        int offset = 0;

        while (offset < stream.Length)
        {
            int chunk = Math.Min(random.Next(1, 64), stream.Length - offset);
            buffer.AddRange(stream.AsSpan(offset, chunk).ToArray());
            offset += chunk;

            while (true)
            {
                var result = RequestParser.Parse(buffer.ToArray(), ProtocolLimits.Default);
                Assert.NotEqual(ParseStatus.Error, result.Status);

                if (result.Status == ParseStatus.Incomplete)
                {
                    break;
                }

                commands.Add(result.Arguments);
                buffer.RemoveRange(0, result.Consumed);
            }
        }

        Assert.Empty(buffer); // nothing left over
        return commands;
    }
}
