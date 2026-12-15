using System.Buffers;
using System.Text;
using BenchmarkDotNet.Attributes;
using MiniRedis.Core.Replies;
using MiniRedis.Protocol;

namespace MiniRedis.Benchmarks;

/// <summary>Bytes → arguments.</summary>
[MemoryDiagnoser]
public class ParserBenchmarks
{
    private readonly byte[] _respSet = Resp("SET", "key:00000001", new string('x', 64));
    private readonly byte[] _inlineSet = Encoding.ASCII.GetBytes($"SET key:00000001 {new string('x', 64)}\r\n");
    private readonly byte[] _respSet1Mb = Resp("SET", "key:00000001", new string('x', 1024 * 1024));

    [Benchmark(Baseline = true)]
    public int Resp_set_64B() => RequestParser.Parse(_respSet, ProtocolLimits.Default).Consumed;

    [Benchmark]
    public int Inline_set_64B() => RequestParser.Parse(_inlineSet, ProtocolLimits.Default).Consumed;

    [Benchmark]
    public int Resp_set_1MB() => RequestParser.Parse(_respSet1Mb, ProtocolLimits.Default).Consumed;

    private static byte[] Resp(params string[] arguments) => Encoding.ASCII.GetBytes(
        $"*{arguments.Length}\r\n" + string.Concat(arguments.Select(a => $"${a.Length}\r\n{a}\r\n")));
}

/// <summary>Reply → bytes.</summary>
[MemoryDiagnoser]
public class WriterBenchmarks
{
    private readonly ArrayBufferWriter<byte> _output = new(64 * 1024);
    private readonly Reply _integer = new IntegerReply(1234567);
    private readonly Reply _bulk = new BulkStringReply(new byte[64]);
    private readonly Reply _array = new ArrayReply([.. Enumerable.Range(0, 100).Select(_ => new BulkStringReply(new byte[64]))]);

    [Benchmark]
    public void Simple_ok() => Write(Reply.Ok);

    [Benchmark]
    public void Integer() => Write(_integer);

    [Benchmark]
    public void Bulk_64B() => Write(_bulk);

    [Benchmark]
    public void Array_of_100_bulk() => Write(_array);

    private void Write(Reply reply)
    {
        _output.ResetWrittenCount();
        RespWriter.Write(_output, reply);
    }
}
