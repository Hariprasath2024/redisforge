using System.Text;
using MiniRedis.Core.Matching;

namespace MiniRedis.Tests.Core;

public sealed class GlobMatcherTests
{
    [Theory]
    // '*' matches any sequence, including the empty one
    [InlineData("*", "", true)]
    [InlineData("*", "anything", true)]
    [InlineData("user:*", "user:1", true)]
    [InlineData("user:*", "user:", true)]
    [InlineData("user:*", "order:1", false)]
    [InlineData("*:1", "user:1", true)]
    [InlineData("a*b*c", "aXXbYYc", true)]
    [InlineData("a*b*c", "aXXbYY", false)]
    [InlineData("**", "", true)]
    // '?' matches exactly one byte
    [InlineData("h?llo", "hello", true)]
    [InlineData("h?llo", "hllo", false)]
    [InlineData("h?llo", "heello", false)]
    // literals are exact and case-sensitive
    [InlineData("hello", "hello", true)]
    [InlineData("hello", "Hello", false)]
    [InlineData("", "", true)]
    [InlineData("", "a", false)]
    [InlineData("a", "", false)]
    // backtracking: the first guess for '*' is wrong and must be retried
    [InlineData("a*ab", "aaab", true)]
    [InlineData("*a", "ba", true)]
    [InlineData("*ab", "aab", true)]
    // escaping
    [InlineData(@"\*", "*", true)]
    [InlineData(@"\*", "a", false)]
    [InlineData(@"a\?", "a?", true)]
    [InlineData(@"a\?", "ab", false)]
    [InlineData(@"\", @"\", true)] // trailing backslash is literal
    // character classes: a set of bytes
    [InlineData("[ab]c", "ac", true)]
    [InlineData("[ab]c", "bc", true)]
    [InlineData("[ab]c", "cc", false)]
    [InlineData("[ab]", "ab", false)] // a class matches exactly ONE byte
    // negation
    [InlineData("[^ab]c", "cc", true)]
    [InlineData("[^ab]c", "ac", false)]
    // ranges
    [InlineData("user:[0-9]", "user:7", true)]
    [InlineData("user:[0-9]", "user:x", false)]
    [InlineData("[c-a]x", "bx", true)] // reversed range is normalized
    [InlineData("[a-cx-z]", "y", true)]
    [InlineData("[a-cx-z]", "m", false)]
    // escapes inside a class
    [InlineData(@"[\]]", "]", true)]
    [InlineData(@"[\-]", "-", true)]
    [InlineData(@"[\-]", "a", false)]
    // dash before ']' is literal (deliberate difference from Redis, see GlobMatcher remarks)
    [InlineData("[a-]", "-", true)]
    [InlineData("[a-]", "a", true)]
    [InlineData("[a-]", "b", false)]
    // Redis edge cases
    [InlineData("[]", "a", false)]     // empty set matches nothing
    [InlineData("[^]", "a", true)]     // negated empty set matches anything
    [InlineData("[abc", "b", true)]    // unclosed: rest of pattern is the set
    [InlineData("[abc", "d", false)]
    [InlineData("[", "[", false)]      // lone '[' is an empty, unclosed class
    // classes combined with '*' backtracking
    [InlineData("*[0-9]", "abc5", true)]
    [InlineData("*[0-9]", "abc", false)]
    [InlineData("user:[0-9]*", "user:7abc", true)]
    [InlineData("*[^x]", "xxa", true)]
    public void Matches_like_redis_glob(string pattern, string text, bool expected)
    {
        bool actual = GlobMatcher.IsMatch(Encoding.UTF8.GetBytes(pattern), Encoding.UTF8.GetBytes(text));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Pathological_pattern_finishes_quickly()
    {
        // A naive recursive matcher explores an exponential number of paths here.
        byte[] pattern = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("*a", 30)) + "b");
        byte[] text = Encoding.UTF8.GetBytes(new string('a', 5_000));

        Assert.False(GlobMatcher.IsMatch(pattern, text));
    }
}
