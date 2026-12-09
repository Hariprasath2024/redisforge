namespace MiniRedis.Core.Parsing;

/// <summary>
/// Parses a signed 64-bit integer from ASCII bytes with Redis's strict rules (<c>string2ll</c> in util.c).
/// </summary>
/// <remarks>
/// Accepted: <c>0</c>, <c>123</c>, <c>-45</c>, from <see cref="long.MinValue"/> to <see cref="long.MaxValue"/>.
/// Rejected: empty, <c>+5</c>, <c> 5</c>, <c>5 </c>, <c>05</c>, <c>-0</c>, <c>1.5</c>, <c>1e3</c>, overflow.
/// <para>
/// Why not <c>long.TryParse</c>? By default it accepts leading/trailing whitespace and a leading
/// <c>+</c>. Redis is strict so that every integer has exactly one textual form.
/// </para>
/// </remarks>
public static class IntegerParser
{
    /// <summary>"-9223372036854775808" is the longest valid input: 20 bytes.</summary>
    private const int MaxDigitsWithSign = 20;

    public static bool TryParse(ReadOnlySpan<byte> text, out long value)
    {
        value = 0;

        if (text.IsEmpty || text.Length > MaxDigitsWithSign)
        {
            return false;
        }

        if (text.Length == 1 && text[0] == (byte)'0')
        {
            return true;
        }

        bool negative = text[0] == (byte)'-';
        int i = negative ? 1 : 0;

        // The first digit must be 1-9: this rejects "", "-", "05", "-0" and "+5" in one check.
        if (i >= text.Length || text[i] < (byte)'1' || text[i] > (byte)'9')
        {
            return false;
        }

        // Accumulate the magnitude as unsigned, so that 9223372036854775808 (= -long.MinValue) fits.
        ulong magnitude = 0;
        for (; i < text.Length; i++)
        {
            uint digit = (uint)(text[i] - '0'); // a non-digit wraps to a large number
            if (digit > 9)
            {
                return false;
            }

            if (magnitude > (ulong.MaxValue - digit) / 10)
            {
                return false; // would overflow ulong
            }

            magnitude = magnitude * 10 + digit;
        }

        if (negative)
        {
            if (magnitude > (ulong)long.MaxValue + 1)
            {
                return false;
            }

            // Two's complement negation; correct for long.MinValue too.
            value = unchecked((long)(0UL - magnitude));
        }
        else
        {
            if (magnitude > long.MaxValue)
            {
                return false;
            }

            value = (long)magnitude;
        }

        return true;
    }
}
