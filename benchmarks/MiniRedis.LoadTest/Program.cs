using MiniRedis.LoadTest;

LoadOptions options;
try
{
    options = LoadOptions.Parse(args);
}
catch (Exception ex) when (ex is ArgumentException or FormatException)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

LoadResult result = await LoadRunner.RunAsync(options);

string loop = options.Rate > 0 ? $"open loop at {options.Rate:N0} req/s" : "closed loop";
Console.WriteLine($"{options.Mix}, {options.Connections} connections, pipeline {options.Pipeline}, {options.ValueSize} B values, {loop}");
Console.WriteLine($"  {result.RequestsPerSecond,12:N0} req/s   errors: {result.Errors}");
Console.WriteLine(Line("latency", result.Latency));
if (options.Rate > 0)
{
    // What a naive tool would report for the same run: time from the ACTUAL send.
    Console.WriteLine(Line("uncorrected", result.ServiceTime));
}

return result.Errors == 0 ? 0 : 1;

static string Line(string name, LatencyHistogram h) =>
    $"  {name,-12} p50 {Ms(h.Percentile(50))}  p99 {Ms(h.Percentile(99))}  p99.9 {Ms(h.Percentile(99.9))}  max {Ms(h.Max)} ms";

static string Ms(long nanoseconds) => $"{nanoseconds / 1e6,8:F3}";
