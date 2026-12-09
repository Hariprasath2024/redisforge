namespace MiniRedis.Core.Matching;

/// <summary>
/// Glob-style pattern matching for <c>KEYS</c>. Case-sensitive, byte by byte.
/// </summary>
/// <remarks>
/// Supported:
/// <list type="bullet">
/// <item><c>*</c>: any sequence of bytes, including none</item>
/// <item><c>?</c>: exactly one byte</item>
/// <item><c>\x</c>: the literal byte <c>x</c> (so <c>\*</c> matches a real asterisk)</item>
/// <item><c>[abc]</c>: one byte from the set; <c>[^abc]</c>: one byte NOT in the set</item>
/// <item><c>[a-z]</c>: one byte in the range (reversed ranges like <c>[z-a]</c> also work);
/// <c>\</c> escapes inside a class, so <c>[\]]</c> matches <c>]</c></item>
/// </list>
/// Edge cases follow Redis: <c>[]</c> matches nothing, and an unclosed <c>[abc</c> treats the
/// rest of the pattern as the set. One deliberate difference: a <c>-</c> right before <c>]</c>
/// (as in <c>[a-]</c>) is a literal dash here, while Redis reads it as a range ending in <c>]</c>.
/// <para>
/// Algorithm: two pointers with single-star backtracking. When a match fails, we go back to the
/// most recent <c>*</c> and let it swallow one more byte. Worst case O(pattern × text), no
/// recursion. (Redis's original recursive matcher could take exponential time on patterns
/// like <c>*a*a*a*a*b</c>; this was fixed as CVE-2022-36021.)
/// </para>
/// </remarks>
public static class GlobMatcher
{
    public static bool IsMatch(ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> text)
    {
        int p = 0; // position in pattern
        int t = 0; // position in text

        // Where to resume if the current attempt fails:
        int starP = -1; // index of the last '*' seen in the pattern
        int starT = -1; // text position that '*' currently matches up to

        while (t < text.Length)
        {
            if (p < pattern.Length)
            {
                byte c = pattern[p];

                if (c == (byte)'*')
                {
                    // First, assume '*' matches nothing. Remember where to backtrack.
                    starP = p++;
                    starT = t;
                    continue;
                }

                if (c == (byte)'?')
                {
                    p++;
                    t++;
                    continue;
                }

                if (c == (byte)'[')
                {
                    // A class consumes exactly one text byte, like '?', but with a filter.
                    if (MatchClass(pattern, p, text[t], out int afterClass))
                    {
                        p = afterClass;
                        t++;
                        continue;
                    }
                }
                else if (c == (byte)'\\' && p + 1 < pattern.Length)
                {
                    // Escaped byte: compare the NEXT pattern byte literally.
                    if (pattern[p + 1] == text[t])
                    {
                        p += 2;
                        t++;
                        continue;
                    }
                }
                else if (c == text[t])
                {
                    p++;
                    t++;
                    continue;
                }
            }

            // Mismatch, or pattern exhausted while text remains.
            if (starP >= 0)
            {
                // Backtrack: let the last '*' swallow one more byte and retry after it.
                p = starP + 1;
                t = ++starT;
                continue;
            }

            return false;
        }

        // Text is fully consumed. Any remaining pattern must be only '*' (matching nothing).
        while (p < pattern.Length && pattern[p] == (byte)'*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    /// <summary>
    /// Tests one text byte against the class starting at <paramref name="start"/> (which is a <c>[</c>).
    /// </summary>
    /// <param name="afterClass">Pattern index just past the closing <c>]</c> (or the pattern end if unclosed).</param>
    /// <returns><c>true</c> if <paramref name="value"/> is accepted by the class.</returns>
    private static bool MatchClass(ReadOnlySpan<byte> pattern, int start, byte value, out int afterClass)
    {
        int i = start + 1;

        bool negate = i < pattern.Length && pattern[i] == (byte)'^';
        if (negate)
        {
            i++;
        }

        bool found = false;

        // Scan the whole class even after a hit: we need to know where it ends.
        while (i < pattern.Length && pattern[i] != (byte)']')
        {
            if (pattern[i] == (byte)'\\' && i + 1 < pattern.Length)
            {
                // Escaped byte is a literal member: [\]] , [\-] , [\^]
                i++;
                found |= pattern[i] == value;
            }
            else if (i + 2 < pattern.Length && pattern[i + 1] == (byte)'-' && pattern[i + 2] != (byte)']')
            {
                // Range a-z. Normalize reversed ranges like Redis does.
                byte low = Math.Min(pattern[i], pattern[i + 2]);
                byte high = Math.Max(pattern[i], pattern[i + 2]);
                found |= value >= low && value <= high;
                i += 2;
            }
            else
            {
                found |= pattern[i] == value;
            }

            i++;
        }

        // i is at ']' (skip it) or at the end of an unclosed class.
        afterClass = i < pattern.Length ? i + 1 : i;
        return found != negate;
    }
}
