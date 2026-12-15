using BenchmarkDotNet.Running;
using MiniRedis.Benchmarks;

// dotnet run -c Release --project benchmarks/MiniRedis.Benchmarks -- --filter "*"       micro-benchmarks
// dotnet run -c Release --project benchmarks/MiniRedis.Benchmarks -- memory             bytes per key
if (args is ["memory"])
{
    MemoryPerKey.Run();
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
