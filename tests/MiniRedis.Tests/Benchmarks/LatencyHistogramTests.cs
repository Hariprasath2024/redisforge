using MiniRedis.LoadTest;

namespace MiniRedis.Tests.Benchmarks;

/// <summary>Every published percentile depends on this class, so it is checked against the exact answer.</summary>
public sealed class LatencyHistogramTests
{
    [Theory]
    [InlineData(50)]
    [InlineData(99)]
    [InlineData(99.9)]
    [InlineData(100)]
    public void Percentiles_are_within_one_percent_of_the_exact_value_and_never_below_it(double percentile)
    {
        var random = new Random(42);
        var histogram = new LatencyHistogram();
        // Log-uniform from 1 ns to about 10 s: every bucket size is exercised.
        long[] samples = [.. Enumerable.Range(0, 100_000).Select(_ => (long)Math.Pow(10, random.NextDouble() * 10))];
        foreach (long sample in samples)
        {
            histogram.Record(sample);
        }

        Array.Sort(samples);
        long exact = samples[(int)Math.Ceiling(percentile / 100 * samples.Length) - 1];

        Assert.InRange(histogram.Percentile(percentile), exact, (long)(exact * 1.01) + 1);
    }

    [Fact]
    public void Extreme_values_are_accepted()
    {
        var histogram = new LatencyHistogram();
        histogram.Record(0);
        histogram.Record(long.MaxValue);

        Assert.Equal(0, histogram.Percentile(50));
        Assert.Equal(long.MaxValue, histogram.Percentile(100));
    }

    [Fact]
    public void Merging_equals_recording_everything_in_one()
    {
        var all = new LatencyHistogram();
        var a = new LatencyHistogram();
        var b = new LatencyHistogram();
        for (int i = 1; i <= 10_000; i++)
        {
            all.Record(i * 997L);
            (i % 3 == 0 ? a : b).Record(i * 997L);
        }

        a.Add(b);

        Assert.Equal(all.Count, a.Count);
        Assert.Equal(all.Max, a.Max);
        Assert.Equal(all.Percentile(99), a.Percentile(99));
    }
}
