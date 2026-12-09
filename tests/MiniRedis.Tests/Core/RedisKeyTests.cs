using System.Text;
using MiniRedis.Core;

namespace MiniRedis.Tests.Core;

public sealed class RedisKeyTests
{
    [Fact]
    public void Keys_from_different_arrays_with_same_bytes_are_equal()
    {
        var a = RedisKey.From(Encoding.UTF8.GetBytes("user:1"));
        var b = RedisKey.From(Encoding.UTF8.GetBytes("user:1"));

        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode()); // equal objects MUST have equal hashes
    }

    [Fact]
    public void Keys_with_different_bytes_are_not_equal()
    {
        Assert.NotEqual(RedisKey.FromString("user:1"), RedisKey.FromString("user:2"));
    }

    [Fact]
    public void Mutating_the_source_array_does_not_change_the_key()
    {
        byte[] source = Encoding.UTF8.GetBytes("abc");
        var key = RedisKey.From(source);

        source[0] = (byte)'X';

        Assert.Equal("abc", key.ToString());
    }

    [Fact]
    public void Can_be_found_in_a_dictionary_using_a_different_array()
    {
        // This is the bug RedisKey exists to prevent: with raw byte[] keys this lookup fails.
        var dictionary = new Dictionary<RedisKey, int> { [RedisKey.FromString("k")] = 42 };

        Assert.Equal(42, dictionary[RedisKey.From(Encoding.UTF8.GetBytes("k"))]);
    }

    [Fact]
    public void Is_binary_safe_where_strings_are_not()
    {
        // 0xFF and 0xFE are both invalid UTF-8. As strings they decode to the same "�".
        var keyFF = RedisKey.From([0xFF]);
        var keyFE = RedisKey.From([0xFE]);

        Assert.Equal(keyFF.ToString(), keyFE.ToString()); // text view collapses them...
        Assert.NotEqual(keyFF, keyFE);                     // ...but the keys stay distinct.
    }

    [Fact]
    public void Default_key_behaves_like_the_empty_key()
    {
        Assert.Equal(RedisKey.From([]), default);
        Assert.Equal(0, default(RedisKey).Length);
    }
}
