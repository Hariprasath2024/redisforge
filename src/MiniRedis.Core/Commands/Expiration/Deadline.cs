namespace MiniRedis.Core.Commands.Expiration;

/// <summary>Converts a relative TTL ("in 10 seconds") into an absolute deadline in Unix milliseconds.</summary>
internal static class Deadline
{
    /// <summary>
    /// Returns <c>false</c> if the result does not fit in a <c>long</c>, e.g. <c>EXPIRE k 9223372036854775807</c>:
    /// × 1000 overflows. Unchecked, it would silently wrap to a negative deadline and delete the key.
    /// </summary>
    /// <remarks>
    /// Overflow is detected <i>before</i> computing, with bounds checks, instead of catching an
    /// <see cref="OverflowException"/> from a <c>checked</c> block. Bad client input is an expected case,
    /// and exceptions are reserved for bugs.
    /// </remarks>
    public static bool TryCompute(long nowUnixMs, long amount, TimeUnit unit, out long deadlineUnixMs)
    {
        deadlineUnixMs = 0;

        long milliseconds = amount;
        if (unit == TimeUnit.Seconds)
        {
            if (amount > long.MaxValue / 1000 || amount < long.MinValue / 1000)
            {
                return false;
            }

            milliseconds = amount * 1000;
        }

        // now + ms overflows exactly when ms > MaxValue - now (or, for negatives, ms < MinValue - now).
        bool overflows = milliseconds > 0
            ? nowUnixMs > long.MaxValue - milliseconds
            : nowUnixMs < long.MinValue - milliseconds;

        if (overflows)
        {
            return false;
        }

        deadlineUnixMs = nowUnixMs + milliseconds;
        return true;
    }
}
