using System.Numerics;

namespace MiniRedis.LoadTest;

/// <summary>
/// Records latencies in fixed memory and answers percentile questions with a bounded error (under 1%).
/// A small version of HdrHistogram.
/// </summary>
/// <remarks>
/// <para><b>Why not keep every sample?</b> Millions of samples per second would fill memory and make the load
/// generator itself garbage-collect, which would disturb the measurement.</para>
/// <para><b>Log-linear buckets.</b> Each power of two is split into 128 equal steps. So a bucket is always less than
/// 1/128 (0.8%) of the value it holds: 1 µs is recorded to within 8 ns, 1 s to within 8 ms. Equal-width buckets
/// would either waste memory on large values or lose all detail on small ones.</para>
/// </remarks>
public sealed class LatencyHistogram
{
    private const int SubBucketBits = 7;
    private const int SubBuckets = 1 << SubBucketBits; // 128

    // Values 0..127 map to themselves; each following power of two adds 128 buckets.
    private readonly long[] _counts = new long[(64 - SubBucketBits) * SubBuckets];

    public long Count { get; private set; }

    public long Max { get; private set; }

    public void Record(long nanoseconds)
    {
        if (nanoseconds < 0)
        {
            nanoseconds = 0;
        }

        _counts[IndexOf(nanoseconds)]++;
        Count++;
        Max = Math.Max(Max, nanoseconds);
    }

    /// <summary>Adds another histogram's samples. Each connection records into its own, merged at the end.</summary>
    public void Add(LatencyHistogram other)
    {
        for (int i = 0; i < _counts.Length; i++)
        {
            _counts[i] += other._counts[i];
        }

        Count += other.Count;
        Max = Math.Max(Max, other.Max);
    }

    /// <summary>
    /// The smallest recorded bucket bound such that at least <paramref name="percentile"/> percent of samples are
    /// at or below it. Rounds up, so it never under-reports a latency.
    /// </summary>
    public long Percentile(double percentile)
    {
        if (Count == 0)
        {
            return 0;
        }

        long target = Math.Max(1, (long)Math.Ceiling(percentile / 100 * Count));
        long seen = 0;
        for (int i = 0; i < _counts.Length; i++)
        {
            seen += _counts[i];
            if (seen >= target)
            {
                return Math.Min(UpperBoundOf(i), Max);
            }
        }

        return Max;
    }

    private static int IndexOf(long value)
    {
        if (value < SubBuckets)
        {
            return (int)value;
        }

        // value >> shift is in 128..255: the top 8 bits. The low 7 of those pick the step inside the power of two.
        int shift = BitOperations.Log2((ulong)value) - SubBucketBits;
        return ((shift + 1) << SubBucketBits) + (int)((value >> shift) - SubBuckets);
    }

    private static long UpperBoundOf(int index)
    {
        if (index < SubBuckets)
        {
            return index;
        }

        int shift = (index >> SubBucketBits) - 1;
        long step = (index & (SubBuckets - 1)) + SubBuckets;
        return ((step + 1) << shift) - 1;
    }
}
